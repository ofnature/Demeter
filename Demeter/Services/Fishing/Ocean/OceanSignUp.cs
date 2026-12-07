using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Demeter.Services.Travel;

namespace Demeter.Services.Fishing.Ocean;

/// <summary>What signing up for a boat needs of the game.</summary>
public interface IOceanSignUpWorld
{
    DateTime UtcNow { get; }
    uint CurrentClassJob { get; }
    int ItemCount(uint itemId);

    /// <summary>Equip a gearset for this class. False when the character has none, with a reason.</summary>
    bool EquipGearsetFor(uint classJobId, out string reason);

    /// <summary>Talk to the nearest NPC with this base id. False when none is in reach.</summary>
    bool Talk(uint npcId);

    /// <summary>The "Talk" box is on screen; a click moves it on.</summary>
    bool TalkOpen { get; }
    void AdvanceTalk();

    /// <summary>The entries of the menu on screen (SelectString); null when none is.</summary>
    IReadOnlyList<string>? Menu { get; }
    void PickMenu(int index);

    bool YesNoOpen { get; }
    void Yes();

    /// <summary>The Duty Finder's "ready" window (ContentsFinderConfirm) is on screen.</summary>
    bool DutyPopOpen { get; }

    /// <summary>Press Commence. False when its button is not enabled yet.</summary>
    bool Commence();

    void Log(string message);
}

public enum OceanSignUpState { Idle, Fetching, Buying, Travelling, Changing, Talking, Queued, Done, Faulted }

/// <summary>
/// Sign up for the boat at Dryskthota, on the Limsa Lominsa docks, the way it was recorded by hand
/// (2026-12-06): Fisher on (she turns anyone else away), talk, her greeting clicked on, "Register to
/// board." (her menu's first entry), the route ("Embark to the Rhotano Sea." for Indigo, then
/// "…the Ruby Price." for Ruby), the yes/no, and the Duty Finder's pop commenced. Done once the
/// character is aboard. Entries are picked by place, so in any client language; the menus' text is
/// logged. Before going, the ocean baits are made up to a stock: first from the saddlebag, then
/// bought from the merchant &amp; mender beside her (<see cref="BaitBuyer.LimsaDocks"/>). A free trial
/// carries Versatile Lures instead (lost only on a failed hook, and its gil is capped). With no bait
/// at all it does not sign up.
/// </summary>
public sealed class OceanSignUp
{
    /// <summary>Dryskthota, the ocean fishing NPC in Limsa Lominsa Lower Decks, where Grakor found her.</summary>
    public const uint Dryskthota = 1005421;
    public const uint LimsaLowerDecks = 129;
    public static readonly Vector3 DryskthotaAt = new(-409.93f, 4.00f, 76.01f);

    /// <summary>The ocean baits the merchant &amp; mender sells, for every stop between them.</summary>
    public const uint Ragworm = 29714, Krill = 29715, PlumpWorm = 29716;
    public static readonly uint[] Baits = [Ragworm, Krill, PlumpWorm];

    private const float TalkReach = 3f;
    private static readonly TimeSpan ChangeWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TalkWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan TalkRetry = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(0.8);

    /// <summary>Grakor was aboard a minute after saying yes; past this, it did not take.</summary>
    private static readonly TimeSpan QueueWait = TimeSpan.FromMinutes(5);

    private readonly IOceanSignUpWorld _world;
    private readonly ITravel _travel;
    private readonly Func<bool> _aboard;
    private readonly BaitBuyer? _buyer;
    private readonly SaddlebagFetch? _saddlebag;
    private readonly Func<uint, int> _stock;
    private readonly Func<bool> _freeTrial;
    private readonly Func<uint, string> _nameOf;
    private readonly HashSet<uint> _tried = [];

    private OceanRoute _route;
    private DateTime _phaseStart;
    private DateTime _lastPress;
    private List<string>? _firstMenu;
    private int _picks;

    /// <summary>
    /// The menu last picked from, until it is seen gone or changed: the same window shows the next
    /// menu, and for a moment after a pick it still reads the old entries (live, 2026-12-06).
    /// </summary>
    private List<string>? _picked;
    private int _pickedIndex;
    private DateTime _pickedAt;
    private bool _saidPop;

    public OceanSignUp(IOceanSignUpWorld world, ITravel travel, Func<bool> aboard, BaitBuyer? buyer = null,
        SaddlebagFetch? saddlebag = null, Func<uint, int>? stockOf = null, Func<bool>? freeTrial = null, Func<uint, string>? nameOf = null)
    {
        _world = world;
        _travel = travel;
        _aboard = aboard;
        _buyer = buyer;
        _saddlebag = saddlebag;
        _stock = stockOf ?? (_ => 0);
        _freeTrial = freeTrial ?? (() => false);
        _nameOf = nameOf ?? (id => $"item {id}");
    }

    /// <summary>What is carried aboard: the three baits, or lures on a free trial.</summary>
    public IReadOnlyList<uint> Carried => _freeTrial() ? [HoleFishing.VersatileLure] : Baits;

    public OceanSignUpState State { get; private set; } = OceanSignUpState.Idle;
    public string Status { get; private set; } = string.Empty;
    public bool Busy => State is OceanSignUpState.Fetching or OceanSignUpState.Buying or OceanSignUpState.Travelling or OceanSignUpState.Changing or OceanSignUpState.Talking or OceanSignUpState.Queued;

    public void Begin(OceanRoute route)
    {
        _route = route;
        _firstMenu = null;
        _picks = 0;
        _picked = null;
        _saidPop = false;
        _lastPress = default;
        _tried.Clear();
        _world.Log($"Ocean fishing: sign-up is open — the {route} route.");
        var shortOf = Short().ToList();
        if (shortOf.Count > 0 && _saddlebag is not null)
        {
            Status = "Taking bait from the saddlebag";
            _saddlebag.Begin(shortOf);
            Enter(OceanSignUpState.Fetching);
            if (!_saddlebag.Busy)
                NextBuy();
            return;
        }
        NextBuy();
    }

    private IEnumerable<uint> Short() => Carried.Where(b => _world.ItemCount(b) < _stock(b));

    /// <summary>Buy the next bait short of the stock, or, all bought or tried, go to Dryskthota.</summary>
    private void NextBuy()
    {
        foreach (var bait in Short().Where(b => !_tried.Contains(b)).ToList())
        {
            _tried.Add(bait);
            if (_buyer is null)
                break;
            _buyer.Begin(bait, _stock(bait));
            if (_buyer.Busy)
            {
                Status = $"Buying {_nameOf(bait)}";
                Enter(OceanSignUpState.Buying);
                return;
            }
            if (_buyer.State == BaitBuyerState.Faulted)
                _world.Log($"Ocean fishing: {_nameOf(bait)} not bought ({_buyer.Status}).");
        }
        if (!Baits.Append(HoleFishing.VersatileLure).Any(b => _world.ItemCount(b) > 0))
        {
            Fault("no bait to fish the voyage with, and none could be bought");
            return;
        }
        Status = "Going to Dryskthota";
        _travel.Begin(LimsaLowerDecks, DryskthotaAt, fly: false, land: true, stopDistance: TalkReach);
        Enter(OceanSignUpState.Travelling);
    }

    public void Cancel()
    {
        if (!Busy)
            return;
        _travel.Cancel();
        _saddlebag?.Cancel();
        _buyer?.Cancel();
        Fault(State == OceanSignUpState.Queued ? "stopped (still in the queue: withdraw in the Duty Finder if the boat is not wanted)" : "stopped");
    }

    public OceanSignUpState Tick()
    {
        var now = _world.UtcNow;
        if (Busy && _aboard())
        {
            State = OceanSignUpState.Done;
            Status = "Aboard";
            _world.Log("Ocean fishing: aboard.");
            return State;
        }
        switch (State)
        {
            case OceanSignUpState.Fetching:
                if (_saddlebag!.Tick() is not (SaddlebagFetchState.Opening or SaddlebagFetchState.Taking or SaddlebagFetchState.Closing))
                    NextBuy();
                break;
            case OceanSignUpState.Buying:
                var bought = _buyer!.Tick();
                if (_buyer.Busy)
                    break;
                if (bought == BaitBuyerState.Faulted)
                    _world.Log($"Ocean fishing: bait not bought ({_buyer.Status}) — going on with what the bag holds.");
                NextBuy();
                break;
            case OceanSignUpState.Travelling:
                switch (_travel.Tick())
                {
                    case TravelStatus.Done:
                        Enter(OceanSignUpState.Changing);
                        break;
                    case TravelStatus.Failed:
                        Fault($"could not get to Dryskthota — {_travel.FailReason}");
                        break;
                }
                break;
            case OceanSignUpState.Changing: TickChanging(now); break;
            case OceanSignUpState.Talking: TickTalking(now); break;
            case OceanSignUpState.Queued: TickQueued(now); break;
        }
        return State;
    }

    /// <summary>Dryskthota signs up only a Fisher (recorded: she turned a Ninja away).</summary>
    private void TickChanging(DateTime now)
    {
        if (_world.CurrentClassJob == HoleApproach.Fisher)
        {
            Enter(OceanSignUpState.Talking);
            return;
        }
        if (_lastPress == default)
        {
            _lastPress = now;
            Status = "Changing to Fisher";
            if (!_world.EquipGearsetFor(HoleApproach.Fisher, out var reason))
                Fault($"Fisher could not be put on — {reason}");
        }
        else if (now - _phaseStart > ChangeWait)
            Fault("Fisher did not go on");
    }

    private void TickTalking(DateTime now)
    {
        if (now - _phaseStart > TalkWait)
        {
            Fault(_picks == 0 ? "Dryskthota did not answer" : "the sign-up did not go through");
            return;
        }
        if (now - _lastPress < Gap)
            return;
        if (_world.YesNoOpen)
        {
            _lastPress = now;
            _world.Yes();
            Status = "Signed up — waiting for the boat";
            _world.Log("Ocean fishing: signed up; waiting for the Duty Finder.");
            Enter(OceanSignUpState.Queued);
            return;
        }
        var shown = _world.Menu?.ToList();
        if (_world.TalkOpen)
        {
            // She has spoken (her refusal goes through a Talk box): whatever menu shows next is new. A menu
            // merely closing is not enough — the next one reopens still reading the old entries a moment
            // (live, 2026-12-06 18:00: the route menu read as her main menu again).
            _picked = null;
            _lastPress = now;
            _world.AdvanceTalk();
            return;
        }
        if (shown is { } menu)
        {
            if (menu.All(string.IsNullOrWhiteSpace))
                return;   // still loading
            if (_picked is { } old && old.SequenceEqual(menu))
            {
                // Still the menu just picked from; a pick that did not take is pressed again.
                if (now - _pickedAt > TalkRetry)
                {
                    _lastPress = _pickedAt = now;
                    _world.PickMenu(_pickedIndex);
                }
                return;
            }
            _lastPress = _pickedAt = now;
            _picked = menu;
            Pick(menu);
            return;
        }
        if (_picks == 0 && (_lastPress == default || now - _lastPress > TalkRetry))
        {
            _lastPress = now;
            Status = "Talking to Dryskthota";
            if (!_world.Talk(Dryskthota))
                _world.Log("Dryskthota is not in reach yet.");
        }
    }

    private void Pick(List<string> menu)
    {
        var entries = string.Join(" / ", menu);
        switch (_picks)
        {
            case 0:
                // "Register to board." / "View sailing schedule." / "Learn more about ocean fishing." / "Cancel."
                _firstMenu = menu;
                _world.Log($"Dryskthota: {entries} — registering.");
                Status = "Registering";
                _world.PickMenu(_pickedIndex = 0);
                break;
            case 1 when _firstMenu is { } first && first.SequenceEqual(menu):
                Close(menu, "Dryskthota turned the sign-up down (her menu came back)");
                return;
            case 1:
                // "Embark to the Rhotano Sea." (Indigo) / "Embark to the Ruby Price." (Ruby) / "Cancel."
                var index = _route == OceanRoute.Ruby && menu.Count >= 3 ? 1 : 0;
                if (_route == OceanRoute.Ruby && index == 0)
                    _world.Log("Ocean fishing: the Ruby route is not offered — boarding Indigo.");
                _world.Log($"Dryskthota: {entries} — picking \"{menu[index]}\".");
                Status = "Picking the route";
                _world.PickMenu(_pickedIndex = index);
                break;
            default:
                Close(menu, $"Dryskthota asked something unexpected ({entries})");
                return;
        }
        _picks++;
    }

    /// <summary>Leave a menu that should not be there by its last entry ("Cancel."), and stop.</summary>
    private void Close(List<string> menu, string why)
    {
        _world.PickMenu(menu.Count - 1);
        Fault(why);
    }

    private void TickQueued(DateTime now)
    {
        if (now - _phaseStart > QueueWait)
        {
            Fault("the boat did not take us aboard");
            return;
        }
        if (!_world.DutyPopOpen || now - _lastPress < Gap)
            return;
        _lastPress = now;
        if (_world.Commence() && !_saidPop)
        {
            _saidPop = true;
            Status = "Boarding";
            _world.Log("Ocean fishing: the boat is ready — commenced.");
        }
    }

    private void Enter(OceanSignUpState state)
    {
        State = state;
        _phaseStart = _world.UtcNow;
        _lastPress = default;
    }

    private void Fault(string why)
    {
        State = OceanSignUpState.Faulted;
        Status = char.ToUpperInvariant(why[0]) + why[1..];
        _world.Log($"Ocean fishing: sign-up stopped — {why}.");
    }
}
