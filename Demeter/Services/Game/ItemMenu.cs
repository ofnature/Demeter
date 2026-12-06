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
/// An item's right-click menu, driven the way Charon's and Odysseus's InventoryMenu drive it (the
/// user's own code, proven live): <c>AgentInventoryContext.OpenForItemSlot</c> owned by the
/// inventory window, which must be visible; the menu a frame later. Its entries are the
/// "ContextMenu" window's own values (count at [0], entry i's text at [i + 8], as recorded
/// 2026-12-06), and a click is callback (0, i, 0) — the recording's last two values left blank.
/// Entries are found by the Addon sheet's text, so in any client language.
/// </summary>
public static unsafe class ItemMenu
{
    /// <summary>Addon sheet: "Sell" on an item's menu while a shop is open.</summary>
    public const uint SellTextRow = 93;

    public static readonly InventoryType[] PlayerBags =
        [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    public static List<BagStack> Stacks(uint itemId)
    {
        var stacks = new List<BagStack>();
        var manager = InventoryManager.Instance();
        if (manager == null)
            return stacks;
        foreach (var bag in PlayerBags)
        {
            var container = manager->GetInventoryContainer(bag);
            if (container == null || !container->IsLoaded)
                continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot != null && slot->GetBaseItemId() == itemId && slot->GetQuantity() > 0)
                    stacks.Add(new BagStack((int)bag, i, itemId, (int)slot->GetQuantity()));
            }
        }
        return stacks;
    }

    /// <summary>The inventory window must be visible for item menus and splits to land. False: it has been asked for.</summary>
    public static bool EnsureInventoryOpen()
    {
        var inventory = AgentModule.Instance()->GetAgentByInternalId(AgentId.Inventory);
        if (inventory == null)
            return false;
        var id = inventory->GetAddonId();
        var addon = id == 0 ? null : RaptureAtkUnitManager.Instance()->GetAddonById((ushort)id);
        if (addon == null)
        {
            inventory->Show();
            return false;
        }
        if (!addon->IsVisible)
        {
            addon->Open(1);
            return false;
        }
        return true;
    }

    /// <summary>Open a stack's menu. False when the inventory window was not up yet (asked for; call again).</summary>
    public static bool Open(int container, int slot, ushort fallbackOwner = 0)
    {
        var agent = AgentInventoryContext.Instance();
        var inventory = AgentModule.Instance()->GetAgentByInternalId(AgentId.Inventory);
        if (agent == null || inventory == null || !EnsureInventoryOpen())
            return false;
        var owner = inventory->GetAddonId();
        agent->OpenForItemSlot((InventoryType)container, slot, 0, owner != 0 ? owner : fallbackOwner);
        return true;
    }

    /// <summary>A silent split in the player's own bags (no quantity prompt).</summary>
    public static bool Split(BagStack stack, int quantity)
    {
        if (!EnsureInventoryOpen())
            return true;   // asked for the window; the caller waits for the split and asks again
        return InventoryManager.Instance()->SplitItem((InventoryType)stack.Container, (ushort)stack.Slot, quantity) >= 0;
    }

    /// <summary>Click the open menu's entry with this Addon-sheet text. The menu is closed whatever the outcome.</summary>
    public static SaddleClick Click(IDataManager data, uint textRow, Action<string> log) => Click(data, [textRow], log);

    /// <summary>As <see cref="Click(IDataManager, uint, Action{string})"/>, the entry being any of these Addon-sheet texts.</summary>
    public static SaddleClick Click(IDataManager data, uint[] textRows, Action<string> log)
    {
        var sheet = data.GetExcelSheet<Lumina.Excel.Sheets.Addon>();
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in textRows)
            if (sheet.GetRowOrDefault(row)?.Text.ExtractText() is { Length: > 0 } text)
                wanted.Add(text);
        if (wanted.Count == 0)
            return SaddleClick.Missing;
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
        var values = stackalloc AtkValue[5];
        for (var i = 0; i < count && i + 8 < menu->AtkValuesCount && !clicked; i++)
        {
            var value = menu->AtkValues[i + 8];
            if (value.Type is not (AtkValueType.String or AtkValueType.ManagedString))
                continue;
            var text = MemoryHelper.ReadSeStringNullTerminated((nint)value.String.Value).TextValue;
            seen.Add(text);
            if (!wanted.Contains(text.Trim()))
                continue;
            values[0].SetInt(0);
            values[1].SetInt(i);
            values[2].SetUInt(0);
            values[3].Type = AtkValueType.Undefined;
            values[4].Type = AtkValueType.Undefined;
            menu->FireCallback(5, values, true);
            clicked = true;
        }
        if (!clicked)
            log($"The item's menu has no \"{string.Join("\" or \"", wanted)}\": {string.Join(" / ", seen)}");
        agent->AgentInterface.Hide();
        menu->Close(false);
        return clicked ? SaddleClick.Clicked : SaddleClick.Missing;
    }
}
