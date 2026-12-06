using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using Demeter.Services.Fishing;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Demeter.Services.Game;

/// <summary>
/// The real <see cref="IDesynthWorld"/>, as recorded doing it by hand (2026-12-06): the item menu's
/// "Desynthesis" (<see cref="ItemMenu"/>); "SalvageDialog", confirmed with callback (0, blank) and
/// closing; "SalvageResult", closed with callback (1). What came out is read from the salvage agent's
/// results (as SealBreaker reads them, the user's own code).
/// </summary>
public sealed unsafe class GameDesynth : IDesynthWorld
{
    /// <summary>Addon sheet rows whose text is "Desynthesis"; the item menu shows one of them.</summary>
    private static readonly uint[] DesynthTextRows = [1815, 1816, 1821];

    private readonly GameBasics _basics;
    private readonly IGameGui _gameGui;
    private readonly IDataManager _data;
    private readonly Action<string> _log;

    public GameDesynth(GameBasics basics, IGameGui gameGui, IDataManager data, Action<string> log)
    {
        _basics = basics;
        _gameGui = gameGui;
        _data = data;
        _log = log;
    }

    public DateTime UtcNow => DateTime.UtcNow;
    public int ItemCount(uint itemId) => _basics.ItemCount(itemId);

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

    public SaddleClick ClickDesynth()
    {
        try
        {
            return ItemMenu.Click(_data, DesynthTextRows, _log);
        }
        catch (Exception ex)
        {
            _log($"Clicking Desynthesis failed: {ex.Message}");
            return SaddleClick.Missing;
        }
    }

    public bool DialogOpen => Visible("SalvageDialog") != null;

    public void Confirm()
    {
        var dialog = Visible("SalvageDialog");
        if (dialog == null)
            return;
        var values = stackalloc AtkValue[2];
        values[0].SetInt(0);
        values[1].Type = AtkValueType.Undefined;
        dialog->FireCallback(2, values, true);
    }

    public bool ResultOpen => Visible("SalvageResult") != null;

    public IReadOnlyList<(uint ItemId, int Quantity)> Results
    {
        get
        {
            var results = new List<(uint, int)>();
            try
            {
                var agent = AgentSalvage.Instance();
                if (agent == null)
                    return results;
                foreach (var r in agent->DesynthResults)
                    if (r.ItemId != 0 && r.Quantity > 0)
                        results.Add((r.ItemId % 1_000_000, (int)r.Quantity));
            }
            catch
            {
                // what was read stands
            }
            return results;
        }
    }

    public void CloseResult()
    {
        var result = Visible("SalvageResult");
        if (result != null)
            result->FireCallbackInt(1);
    }

    public void Log(string message) => _log(message);

    private AtkUnitBase* Visible(string name)
    {
        var addon = _gameGui.GetAddonByName(name);
        return !addon.IsNull && addon.IsVisible ? (AtkUnitBase*)addon.Address : null;
    }
}
