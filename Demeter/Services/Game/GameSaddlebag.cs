using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using Demeter.Services.Fishing;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Demeter.Services.Game;

/// <summary>
/// The real <see cref="ISaddlebagWorld"/>: /saddlebag opens it, and each stack comes out through its
/// item menu's "Remove All from Saddlebag" (<see cref="ItemMenu"/>).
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
            var window = Window();
            return window != null && ItemMenu.Open(stack.Container, stack.Slot, window->Id);
        }
        catch (Exception ex)
        {
            _log($"Opening a saddlebag item's menu failed: {ex.Message}");
            return false;
        }
    }

    public SaddleClick ClickRemoveAll()
    {
        try
        {
            return ItemMenu.Click(_data, RemoveAllTextRow, _log);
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
