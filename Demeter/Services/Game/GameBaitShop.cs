using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using Demeter.Services.Fishing;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Demeter.Services.Game;

/// <summary>
/// The real <see cref="IFishSellWorld"/>: talking to an NPC, its SelectIconString/SelectString
/// menu, the "Shop" window, and selling through an item's menu (<see cref="ItemMenu"/>) while it is open.
///
/// <para>
/// The Shop window's values, as the game lays them out: [0] the tab (0 is Purchase), [2] how many
/// items are listed, prices from [75], item ids from [441], one per line. A purchase is callback
/// (0, line, quantity, 0); -1 closes it. Read here from the game; no other plugin's code is in this file.
/// </para>
/// </summary>
public sealed unsafe class GameBaitShop : IFishSellWorld
{
    private const int ShopCount = 2, ShopPrices = 75, ShopItemIds = 441;

    private readonly GameBasics _basics;
    private readonly IGameGui _gameGui;
    private readonly IObjectTable _objects;
    private readonly Action<string> _log;
    private readonly IDataManager _data;

    public GameBaitShop(GameBasics basics, IGameGui gameGui, IObjectTable objects, IDataManager data, Action<string> log)
    {
        _data = data;
        _basics = basics;
        _gameGui = gameGui;
        _objects = objects;
        _log = log;
    }

    public DateTime UtcNow => DateTime.UtcNow;
    public int ItemCount(uint itemId) => _basics.ItemCount(itemId);
    public int Gil => _basics.ItemCount(1);

    public bool Talk(uint npcId)
    {
        try
        {
            if (_objects.LocalPlayer is not { } player)
                return false;
            var npc = _objects
                .Where(o => o.ObjectKind == ObjectKind.EventNpc && o.BaseId == npcId && o.IsTargetable)
                .OrderBy(o => System.Numerics.Vector3.Distance(o.Position, player.Position))
                .FirstOrDefault();
            if (npc is null || System.Numerics.Vector3.Distance(npc.Position, player.Position) > 6f)
                return false;
            var system = TargetSystem.Instance();
            if (system == null)
                return false;
            system->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)npc.Address, false);
            return true;
        }
        catch (Exception ex)
        {
            _log($"Talking to NPC {npcId} failed: {ex.Message}");
            return false;
        }
    }

    public IReadOnlyList<string>? Menu
    {
        get
        {
            try
            {
                if (Visible("SelectIconString") is { } icon)
                    return Entries(&((AddonSelectIconString*)icon)->PopupMenu.PopupMenu);
                if (Visible("SelectString") is { } plain)
                    return Entries(&((AddonSelectString*)plain)->PopupMenu.PopupMenu);
            }
            catch
            {
                // no menu read
            }
            return null;
        }
    }

    private static List<string> Entries(PopupMenu* menu)
    {
        var entries = new List<string>();
        for (var i = 0; i < menu->EntryCount; i++)
        {
            var ptr = (nint)menu->EntryNames[i].Value;
            entries.Add(ptr == 0 ? string.Empty : MemoryHelper.ReadSeStringNullTerminated(ptr).TextValue);
        }
        return entries;
    }

    public void PickMenu(int index)
    {
        var menu = Visible("SelectIconString") ?? Visible("SelectString");
        if (menu is { } addon)
            ((AtkUnitBase*)addon)->FireCallbackInt(index);
    }

    public IReadOnlyList<ShopEntry>? Shop
    {
        get
        {
            try
            {
                if (Visible("Shop") is not { } address)
                    return null;
                var shop = (AtkUnitBase*)address;
                var values = shop->AtkValues;
                if (shop->AtkValuesCount <= ShopItemIds || values == null || values[0].UInt != 0)
                    return [];
                var count = (int)Math.Min(values[ShopCount].UInt, (uint)(ShopItemIds - ShopPrices));
                var entries = new List<ShopEntry>();
                for (var i = 0; i < count && ShopItemIds + i < shop->AtkValuesCount; i++)
                    entries.Add(new ShopEntry(i, values[ShopItemIds + i].UInt, values[ShopPrices + i].UInt));
                return entries;
            }
            catch
            {
                return null;
            }
        }
    }

    public void Buy(int index, int quantity)
    {
        try
        {
            if (Visible("Shop") is not { } address)
                return;
            var values = stackalloc AtkValue[4];
            values[0].Type = AtkValueType.Int;
            values[0].Int = 0;
            values[1].Type = AtkValueType.Int;
            values[1].Int = index;
            values[2].Type = AtkValueType.Int;
            values[2].Int = quantity;
            values[3].Type = AtkValueType.Undefined;   // as the game's own click sends it (recorded 2026-12-06)
            ((AtkUnitBase*)address)->FireCallback(4, values);
        }
        catch (Exception ex)
        {
            _log($"Buying from the shop failed: {ex.Message}");
        }
    }

    /// <summary>The shop, then the NPC's menu it came back to: each closed the way Escape does.</summary>
    public void CloseShop()
    {
        var open = Visible("Shop") ?? Visible("SelectIconString") ?? Visible("SelectString");
        if (open is { } addon)
            ((AtkUnitBase*)addon)->FireCallbackInt(-1);
    }

    public IReadOnlyList<BagStack> Stacks(uint itemId)
    {
        try
        {
            return ItemMenu.Stacks(itemId);
        }
        catch
        {
            return [];
        }
    }

    public bool Split(BagStack stack, int quantity)
    {
        try
        {
            return ItemMenu.Split(stack, quantity);
        }
        catch (Exception ex)
        {
            _log($"Splitting {quantity} off a stack failed: {ex.Message}");
            return false;
        }
    }

    public bool OpenMenu(BagStack stack)
    {
        try
        {
            return ItemMenu.Open(stack.Container, stack.Slot);
        }
        catch (Exception ex)
        {
            _log($"Opening an item's menu failed: {ex.Message}");
            return false;
        }
    }

    public SaddleClick ClickSell()
    {
        try
        {
            return ItemMenu.Click(_data, ItemMenu.SellTextRow, _log);
        }
        catch (Exception ex)
        {
            _log($"Clicking Sell failed: {ex.Message}");
            return SaddleClick.Missing;
        }
    }

    public bool YesNoOpen => Visible("SelectYesno") is not null;
    public void Yes() => _basics.SelectYesNo(true);
    public void Log(string message) => _log(message);

    private nint? Visible(string name)
    {
        var addon = _gameGui.GetAddonByName(name);
        return !addon.IsNull && addon.IsVisible ? addon.Address : null;
    }
}
