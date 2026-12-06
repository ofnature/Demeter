using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using Demeter.Services.Fishing;
using Demeter.Services.Fishing.Ocean;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Demeter.Services.Game;

/// <summary>
/// The real <see cref="IOceanSignUpWorld"/>. Talking, the menus and the yes/no are the bait shop's
/// (<see cref="GameBaitShop"/>); the class is the fishing world's. The "Talk" box is moved on with
/// the callback the game sent when it was clicked by hand (none of values, closing; recorded
/// 2026-12-06). Commence on the Duty Finder's pop is callback 8 once its button is enabled, as
/// Charon's DutyPopInterop does it (the user's own code).
/// </summary>
public sealed unsafe class GameOceanSignUp : IOceanSignUpWorld
{
    private const int CommenceCallback = 8;

    private readonly GameBaitShop _shop;
    private readonly IHoleWorld _hole;
    private readonly IGameGui _gameGui;
    private readonly Action<string> _log;

    public GameOceanSignUp(GameBaitShop shop, IHoleWorld hole, IGameGui gameGui, Action<string> log)
    {
        _shop = shop;
        _hole = hole;
        _gameGui = gameGui;
        _log = log;
    }

    public DateTime UtcNow => DateTime.UtcNow;
    public uint CurrentClassJob => _hole.CurrentClassJob;
    public int ItemCount(uint itemId) => _shop.ItemCount(itemId);
    public bool EquipGearsetFor(uint classJobId, out string reason) => _hole.EquipGearsetFor(classJobId, out reason);
    public bool Talk(uint npcId) => _shop.Talk(npcId);

    public bool TalkOpen => Visible("Talk") != null;

    public void AdvanceTalk()
    {
        var talk = Visible("Talk");
        if (talk != null)
            talk->FireCallback(0, null, true);
    }

    public IReadOnlyList<string>? Menu => _shop.Menu;
    public void PickMenu(int index) => _shop.PickMenu(index);
    public bool YesNoOpen => _shop.YesNoOpen;
    public void Yes() => _shop.Yes();

    public bool DutyPopOpen => Visible("ContentsFinderConfirm") != null;

    public bool Commence()
    {
        try
        {
            var pop = Visible("ContentsFinderConfirm");
            if (pop == null)
                return false;
            var confirm = (AddonContentsFinderConfirm*)pop;
            if (confirm->CommenceButton != null && !confirm->CommenceButton->IsEnabled)
                return false;
            pop->FireCallbackInt(CommenceCallback);
            return true;
        }
        catch (Exception ex)
        {
            _log($"Commencing the duty failed: {ex.Message}");
            return false;
        }
    }

    public void Log(string message) => _log(message);

    private AtkUnitBase* Visible(string name)
    {
        var addon = _gameGui.GetAddonByName(name);
        return !addon.IsNull && addon.IsVisible ? (AtkUnitBase*)addon.Address : null;
    }
}
