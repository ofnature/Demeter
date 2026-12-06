using System;
using System.Collections.Generic;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using Demeter.Services.Fishing;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Demeter.Services.Game;

/// <summary>
/// The real <see cref="ISaddlebagWorld"/>. The item menu is driven the way Charon's
/// <c>InventoryContextMenu</c> drives it (the user's own code, proven live there):
/// <c>AgentInventoryContext.OpenForItemSlot</c>, the entries in the context addon's own values
/// (count at [0], entry i's text at [i + 8]), and a click of callback (0, i, 0). The entry is found
/// by the Addon sheet's text, so in any client language.
/// </summary>
public sealed unsafe class GameSaddlebag : ISaddlebagWorld
{
    /// <summary>Addon sheet: "Remove All from Saddlebag" (888 is the single one, which asks how many).</summary>
    private const uint RemoveAllTextRow = 887;

    /// <summary>The saddlebag window by itself, and beside a retainer's (Charon found both).</summary>
    private static readonly string[] Windows = ["InventoryBuddy", "InventoryBuddy2"];

    private static readonly InventoryType[] Containers =
    [
        InventoryType.SaddleBag1, InventoryType.SaddleBag2, InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2,
    ];

    private readonly GameBasics _basics;
    private readonly IGameGui _gameGui;
    private readonly IDataManager _data;
    private readonly Action<string> _log;
    private string? _removeAll;

    public GameSaddlebag(GameBasics basics, IGameGui gameGui, IDataManager data, Action<string> log)
    {
        _basics = basics;
        _gameGui = gameGui;
        _data = data;
        _log = log;
    }

    public DateTime UtcNow => DateTime.UtcNow;

    public int? Remembered(uint itemId)
    {
        try
        {
            var finder = UIModule.Instance()->GetItemFinderModule();
            if (finder == null)
                return null;
            var known = false;
            var count = 0;
            Add(finder->SaddleBagItemIds, finder->SaddleBagItemCount);
            Add(finder->PremiumSaddleBagItemIds, finder->PremiumSaddleBagItemCount);
            return known ? count : null;

            void Add(Span<uint> ids, Span<ushort> counts)
            {
                for (var i = 0; i < ids.Length; i++)
                {
                    if (ids[i] == 0)
                        continue;
                    known = true;
                    if (ids[i] % 1_000_000 == itemId && i < counts.Length)
                        count += counts[i];
                }
            }
        }
        catch
        {
            return null;
        }
    }

    public bool IsOpen => Window() != null;

    public void Open() => _basics.SendChatCommand("/saddlebag");

    public void Close()
    {
        var window = Window();
        if (window != null)
            window->Close(true);
    }

    public IReadOnlyList<SaddleStack> Stacks
    {
        get
        {
            var stacks = new List<SaddleStack>();
            try
            {
                var manager = InventoryManager.Instance();
                if (manager == null)
                    return stacks;
                foreach (var type in Containers)
                {
                    var container = manager->GetInventoryContainer(type);
                    if (container == null || !container->IsLoaded)
                        continue;
                    for (var i = 0; i < container->Size; i++)
                    {
                        var slot = container->GetInventorySlot(i);
                        if (slot != null && slot->GetBaseItemId() != 0 && slot->GetQuantity() > 0)
                            stacks.Add(new SaddleStack((int)type, i, slot->GetBaseItemId(), (int)slot->GetQuantity()));
                    }
                }
            }
            catch
            {
                // what was read stands
            }
            return stacks;
        }
    }

    public bool OpenMenu(SaddleStack stack)
    {
        try
        {
            // Owned by the inventory window, as Charon does it (proven live): opening the saddlebag
            // opens the inventory beside it.
            var agent = AgentInventoryContext.Instance();
            var inventory = AgentModule.Instance()->GetAgentByInternalId(AgentId.Inventory);
            var window = Window();
            if (agent == null || inventory == null || window == null)
                return false;
            var owner = inventory->GetAddonId();
            agent->OpenForItemSlot((InventoryType)stack.Container, stack.Slot, 0, owner != 0 ? owner : window->Id);
            return true;
        }
        catch (Exception ex)
        {
            _log($"Opening a saddlebag item's menu failed: {ex.Message}");
            return false;
        }
    }

    public SaddleClick ClickRemoveAll()
    {
        _removeAll ??= _data.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRowOrDefault(RemoveAllTextRow)?.Text.ExtractText() ?? string.Empty;
        if (_removeAll.Length == 0)
            return SaddleClick.Missing;
        try
        {
            var agent = AgentInventoryContext.Instance();
            if (agent == null || !agent->AgentInterface.IsAgentActive())
                return SaddleClick.NotReady;
            var id = agent->AgentInterface.GetAddonId();
            var menu = id == 0 ? null : RaptureAtkUnitManager.Instance()->GetAddonById((ushort)id);
            if (menu == null || !menu->IsVisible)
                return SaddleClick.NotReady;

            var count = menu->AtkValuesCount > 0 ? (int)menu->AtkValues[0].UInt : 0;
            var seen = new List<string>();
            var clicked = false;
            var values = stackalloc AtkValue[3];
            for (var i = 0; i < count && i + 8 < menu->AtkValuesCount && !clicked; i++)
            {
                var value = menu->AtkValues[i + 8];
                if (value.Type is not (AtkValueType.String or AtkValueType.ManagedString))
                    continue;
                var text = MemoryHelper.ReadSeStringNullTerminated((nint)value.String.Value).TextValue;
                seen.Add(text);
                if (!string.Equals(text, _removeAll, StringComparison.Ordinal))
                    continue;
                values[0].SetInt(0);
                values[1].SetInt(i);
                values[2].SetUInt(0);
                menu->FireCallback(3, values, true);
                clicked = true;
            }
            if (!clicked)
                _log($"The saddlebag item's menu has no \"{_removeAll}\": {string.Join(" / ", seen)}");
            agent->AgentInterface.Hide();
            menu->Close(false);
            return clicked ? SaddleClick.Clicked : SaddleClick.Missing;
        }
        catch (Exception ex)
        {
            _log($"Clicking Remove All from Saddlebag failed: {ex.Message}");
            return SaddleClick.Missing;
        }
    }

    public int BagCount(uint itemId) => _basics.ItemCount(itemId);
    public void Log(string message) => _log(message);

    private AtkUnitBase* Window()
    {
        foreach (var name in Windows)
        {
            var addon = _gameGui.GetAddonByName(name);
            if (!addon.IsNull && addon.IsVisible)
                return (AtkUnitBase*)addon.Address;
        }
        return null;
    }
}
