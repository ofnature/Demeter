using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Demeter.Services.Game;

/// <summary>
/// "/demeter record" — writes down what the game shows and sends while you click through something by
/// hand (a vendor, the saddlebag), so Demeter's own clicks can be checked against the real ones. Off
/// until asked; again to stop. Ported from Daedalus's Crucible recorder (the user's own code).
/// <list type="bullet">
/// <item>Every window that opens or closes, and its values whenever they change (HUD windows, named "_…", skipped).</item>
/// <item>Every click a window sends (<c>AtkUnitBase.FireCallback</c>).</item>
/// <item>What the item menu, the saddlebag and the shop agents receive (their <c>ReceiveEvent</c>).</item>
/// <item>Your target, where you walk (every 0.75y), and every change to the bags and the saddlebag, by item.</item>
/// </list>
/// One file per recording, under the plugin's config folder, <c>recordings\</c>.
/// </summary>
public sealed unsafe class MenuRecorder : IDisposable
{
    private delegate byte FireCallbackDelegate(AtkUnitBase* unit, uint valueCount, AtkValue* values, byte close);
    private delegate AtkValue* AgentReceiveEventDelegate(AgentInterface* agent, AtkValue* returnValue, AtkValue* values, uint valueCount, ulong eventKind);

    private static readonly TimeSpan PollEvery = TimeSpan.FromMilliseconds(250);

    /// <summary>Values written per window: enough for the whole shop (item ids from 441).</summary>
    private const int MaxValuesLogged = 520;

    private static readonly InventoryType[] Watched =
    [
        InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4,
        InventoryType.SaddleBag1, InventoryType.SaddleBag2, InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2,
    ];

    private static readonly (AgentId Id, string Label)[] Agents =
    [
        (AgentId.InventoryContext, "InventoryContext"),
        (AgentId.InventoryBuddy, "InventoryBuddy"),
        (AgentId.Shop, "Shop"),
    ];

    private readonly IGameInteropProvider _interop;
    private readonly IObjectTable _objects;
    private readonly ITargetManager _targets;
    private readonly Func<uint, string> _nameOf;
    private readonly string _folder;
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _openAddons = new(StringComparer.Ordinal);
    private readonly Dictionary<nint, Hook<AgentReceiveEventDelegate>> _agentHooks = new();
    private readonly Dictionary<nint, string> _agentLabels = new();
    private Hook<FireCallbackDelegate>? _callbackHook;
    private StreamWriter? _file;
    private DateTime _nextPoll;
    private System.Numerics.Vector3 _lastPos = new(float.NaN);
    private string _target = string.Empty;
    private Dictionary<(InventoryType, uint), int> _items = new();

    public MenuRecorder(IGameInteropProvider interop, IObjectTable objects, ITargetManager targets, Func<uint, string> nameOf, string configFolder)
    {
        _interop = interop;
        _objects = objects;
        _targets = targets;
        _nameOf = nameOf;
        _folder = Path.Combine(configFolder, "recordings");
    }

    public bool Recording => _file != null;

    /// <summary>Start, or stop if already recording. Returns what to tell the player.</summary>
    public string Toggle()
    {
        if (_file != null)
        {
            var path = ((FileStream)_file.BaseStream).Name;
            Stop();
            return $"Recording stopped: {path}";
        }

        try
        {
            Directory.CreateDirectory(_folder);
            var path = Path.Combine(_folder, $"record-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            _file = new StreamWriter(path, append: false, Encoding.UTF8) { AutoFlush = true };
            _openAddons.Clear();
            _lastPos = new System.Numerics.Vector3(float.NaN);
            _target = string.Empty;
            _items = ReadItems();

            _callbackHook ??= _interop.HookFromAddress<FireCallbackDelegate>(
                (nint)AtkUnitBase.Addresses.FireCallback.Value, FireCallbackDetour);
            _callbackHook.Enable();
            foreach (var (id, label) in Agents)
                HookAgent(id, label);

            Write("recording started");
            Write("ITEMS " + string.Join(", ", _items.Select(i => $"{i.Key.Item1}:{Name(i.Key.Item2)} ×{i.Value}")));
            return $"Recording to {path}. Click through it by hand, then \"/demeter record\" again to stop.";
        }
        catch (Exception ex)
        {
            Stop();
            return $"Recording failed to start: {ex.GetType().Name}: {ex.Message}";
        }
    }

    /// <summary>Framework thread, every frame. Cheap when not recording.</summary>
    public void Update()
    {
        if (_file == null || DateTime.UtcNow < _nextPoll)
            return;
        _nextPoll = DateTime.UtcNow + PollEvery;
        try
        {
            PollAddons();
            PollWorld();
            PollItems();
        }
        catch (Exception ex)
        {
            Write($"poll failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void PollWorld()
    {
        if (_objects.LocalPlayer is not { } player)
            return;
        var pos = player.Position;
        if (float.IsNaN(_lastPos.X) || System.Numerics.Vector3.Distance(pos, _lastPos) >= 0.75f)
        {
            _lastPos = pos;
            Write($"POS {pos.X:F2},{pos.Y:F2},{pos.Z:F2} rot {player.Rotation:F2}");
        }
        var target = _targets.Target is { } t
            ? $"{t.ObjectKind} base {t.BaseId} '{t.Name.TextValue}' at {t.Position.X:F2},{t.Position.Y:F2},{t.Position.Z:F2}"
            : "none";
        if (target != _target)
        {
            _target = target;
            Write($"TARGET {target}");
        }
    }

    private void PollItems()
    {
        var now = ReadItems();
        foreach (var key in now.Keys.Union(_items.Keys).ToList())
        {
            var before = _items.GetValueOrDefault(key);
            var after = now.GetValueOrDefault(key);
            if (before != after)
                Write($"ITEM {key.Item1} {Name(key.Item2)} ({key.Item2}) {before} -> {after}");
        }
        _items = now;
    }

    private static Dictionary<(InventoryType, uint), int> ReadItems()
    {
        var items = new Dictionary<(InventoryType, uint), int>();
        var manager = InventoryManager.Instance();
        if (manager == null)
            return items;
        foreach (var type in Watched)
        {
            var container = manager->GetInventoryContainer(type);
            if (container == null || !container->IsLoaded)
                continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot != null && slot->GetBaseItemId() != 0)
                    items[(type, slot->GetBaseItemId())] = items.GetValueOrDefault((type, slot->GetBaseItemId())) + (int)slot->GetQuantity();
            }
        }
        items[(InventoryType.Currency, 1)] = manager->GetInventoryItemCount(1);
        return items;
    }

    private void PollAddons()
    {
        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null)
            return;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = manager->AtkUnitManager.AllLoadedUnitsList;
        for (var i = 0; i < list.Count; i++)
        {
            var unit = list.Entries[i].Value;
            if (unit == null || !unit->IsVisible)
                continue;
            var name = unit->NameString;
            if (string.IsNullOrEmpty(name) || name.StartsWith('_'))
                continue;
            seen.Add(name);

            var values = DescribeValues(unit->AtkValues, unit->AtkValuesCount);
            var hash = values.GetHashCode(StringComparison.Ordinal);
            if (!_openAddons.TryGetValue(name, out var oldHash))
                Write($"OPEN {name} (id {unit->Id}, {unit->AtkValuesCount} values) {values}");
            else if (oldHash != hash)
                Write($"CHANGE {name} {values}");
            _openAddons[name] = hash;
        }

        foreach (var gone in _openAddons.Keys.Where(n => !seen.Contains(n)).ToList())
        {
            _openAddons.Remove(gone);
            Write($"CLOSE {gone}");
        }
    }

    private void HookAgent(AgentId id, string label)
    {
        var module = AgentModule.Instance();
        var agent = module == null ? null : module->GetAgentByInternalId(id);
        if (agent == null)
            return;

        var receive = *(nint*)*(nint*)agent; // AtkEventInterface.ReceiveEvent, vtable slot 0
        _agentLabels[(nint)agent] = label;
        if (_agentHooks.TryGetValue(receive, out var existing))
        {
            existing.Enable();
            return;
        }

        Hook<AgentReceiveEventDelegate>? hook = null;
        hook = _interop.HookFromAddress<AgentReceiveEventDelegate>(receive, (a, returnValue, values, count, kind) =>
        {
            try
            {
                if (_file != null && _agentLabels.TryGetValue((nint)a, out var name))
                    Write($"AGENT {name} received kind {kind} {DescribeValues(values, (ushort)Math.Min(count, ushort.MaxValue))}");
            }
            catch
            {
                // Recording must never get in the way of the event.
            }
            return hook!.Original(a, returnValue, values, count, kind);
        });
        hook.Enable();
        _agentHooks[receive] = hook;
    }

    private byte FireCallbackDetour(AtkUnitBase* unit, uint valueCount, AtkValue* values, byte close)
    {
        try
        {
            if (_file != null)
            {
                var name = unit == null ? "?" : unit->NameString;
                Write($"CLICK {name} sent {DescribeValues(values, (ushort)Math.Min(valueCount, ushort.MaxValue))}{(close != 0 ? " (closing)" : "")}");
            }
        }
        catch
        {
            // Recording must never get in the way of the click itself.
        }
        return _callbackHook!.Original(unit, valueCount, values, close);
    }

    private static string DescribeValues(AtkValue* values, ushort count)
    {
        if (values == null || count == 0)
            return "[]";
        var parts = new List<string>(Math.Min((int)count, MaxValuesLogged));
        for (var i = 0; i < count && i < MaxValuesLogged; i++)
            parts.Add($"{i}={DescribeSafely(values[i])}");
        return "[" + string.Join(" | ", parts) + (count > MaxValuesLogged ? $" | …{count - MaxValuesLogged} more" : "") + "]";
    }

    /// <summary>One value; a string the game left unreadable (the bait window has one) is marked, not the whole poll lost.</summary>
    private static string DescribeSafely(AtkValue value)
    {
        try
        {
            return Describe(value);
        }
        catch (Exception ex)
        {
            return $"{value.Type}(unreadable: {ex.GetType().Name})";
        }
    }

    private static string Describe(AtkValue value) => value.Type switch
    {
        AtkValueType.Int => $"i{value.Int}",
        AtkValueType.UInt => $"u{value.UInt}",
        AtkValueType.Bool => value.Byte != 0 ? "true" : "false",
        AtkValueType.Float => $"f{value.Float}",
        AtkValueType.Undefined => "-",
        _ when value.String.Value != null =>
            "\"" + Dalamud.Memory.MemoryHelper.ReadSeStringNullTerminated((nint)value.String.Value).TextValue.Replace("\n", " / ") + "\"",
        _ => $"{value.Type}(u{value.UInt})",
    };

    private string Name(uint id) => id == 1 ? "Gil" : _nameOf(id);

    private void Write(string line)
    {
        lock (_gate)
        {
            try
            {
                _file?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {line}");
            }
            catch
            {
                // A full disk must not crash the game loop.
            }
        }
    }

    private void Stop()
    {
        Write("recording stopped");
        _callbackHook?.Disable();
        foreach (var hook in _agentHooks.Values)
            hook.Disable();
        _agentLabels.Clear();
        lock (_gate)
        {
            _file?.Dispose();
            _file = null;
        }
    }

    public void Dispose()
    {
        if (_file != null)
            Stop();
        _callbackHook?.Dispose();
        foreach (var hook in _agentHooks.Values)
            hook.Dispose();
        _agentHooks.Clear();
    }
}
