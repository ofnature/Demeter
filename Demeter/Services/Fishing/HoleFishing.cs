using System;
using System.Collections.Generic;
using System.Linq;

namespace Demeter.Services.Fishing;

/// <summary>What fishing a hole dry needs of the game, beyond the approach and the fisher.</summary>
public interface IHoleFishingWorld
{
    DateTime UtcNow { get; }
    bool IsOccupied { get; }
    uint CurrentBait { get; }
    int ItemCount(uint itemId);
    bool ChangeBait(uint baitId);
    bool HasStatus(uint statusId);

    /// <summary>The game would let the item be used now (<c>ActionManager.GetActionStatus</c> is 0).</summary>
    bool CanUseItem(uint itemId);
    bool UseItem(uint itemId);
    void Log(string message);
}

/// <summary>
/// A gathering EXP manual. <paramref name="Status"/> is the status it shows while up; the +150% ones
/// show none, so they are kept by when Demeter last used one and how long it lasts.
/// </summary>
public sealed record SurvivalManual(uint ItemId, string Name, uint? Status, TimeSpan Lasts);

public enum HoleFishingState { Idle, Saddlebag, BuyingLures, Approaching, Preparing, Fishing, Done, Faulted }

/// <summary>
/// Fish a hole dry, for EXP: go there, put on the bait most of its fish bite on, keep the gathering
/// EXP manuals up, and hook every bite (<see cref="FishSession"/>) until the fish "sense something
/// amiss" — then on to the hole's next stand point (<see cref="HoleApproach.MoveOn"/>), until every
/// one is fished out.
///
/// <para>
/// Manuals: the Squadron Survival Manual (+20%, 2 h) whenever its status is down; a Revised or
/// Commercial Survival Manual (+150%, 18 h) when the game would take one and Demeter has not used one
/// in the last 18 hours. Those two show no status, so the time of the last one is all there is to go
/// on — never a second over one still running. Each is pressed at most once a stop; one the game does
/// not take is left for the rest of the run.
/// </para>
/// </summary>
public sealed class HoleFishing
{
    public static readonly SurvivalManual Squadron = new(14949, "Squadron Survival Manual", 1081, TimeSpan.FromHours(2));
    public static readonly SurvivalManual Revised = new(26553, "Revised Survival Manual", null, TimeSpan.FromHours(18));
    public static readonly SurvivalManual Commercial = new(12668, "Commercial Survival Manual", null, TimeSpan.FromHours(18));

    /// <summary>Best first: of the +150% two, the Revised one has the higher cap.</summary>
    public static readonly IReadOnlyList<SurvivalManual> Manuals = [Squadron, Revised, Commercial];

    /// <summary>The Fishermen's Guild's lure for novices: bites at most holes, used only when no other bait for the hole is held.</summary>
    public const uint VersatileLure = 29717;

    /// <summary>A free trial fishes on the lure: under this many, more are bought before going.</summary>
    public const int LowLures = 5;

    private static readonly TimeSpan BaitWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan BaitRetry = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ManualWait = TimeSpan.FromSeconds(5);

    /// <summary>After one manual, before the next: using an item locks the next for a moment.</summary>
    private static readonly TimeSpan ManualGap = TimeSpan.FromSeconds(2);

    private readonly IHoleFishingWorld _world;
    private readonly HoleApproach _approach;
    private readonly FishSession _session;
    private readonly FishCatalog _fish;
    private readonly Func<uint, IReadOnlyList<uint>> _fishAt;
    private readonly FishingHoles _records;
    private readonly Func<bool> _freeTrial;
    private readonly Func<uint, string> _nameOf;
    private readonly Func<DateTime?> _bigManualUsed;
    private readonly Action<DateTime> _bigManualUsedNow;
    private readonly BaitBuyer? _buyer;
    private readonly SaddlebagFetch? _saddlebag;
    private readonly Func<int> _lureStock;

    private FishingHole? _hole;
    private uint _bait;
    private readonly HashSet<uint> _baitsSpent = [];
    private readonly HashSet<uint> _manualsRefused = [];
    private readonly Dictionary<uint, int> _landed = new();
    private DateTime _phaseStart;
    private DateTime _baitAskedAt;
    private (SurvivalManual Manual, int Held, DateTime At)? _manualPressed;
    private DateTime _nextManualAt;
    private bool _stopAsked;
    private int _stands;
    private IReadOnlyList<StandPoint> _recorded = [];
    private HoleMemory _memory = new();

    /// <summary>Buying lures failed this run: not tried again until the next.</summary>
    private bool _lureBuyFailed;

    /// <param name="fishAt">The fish a hole holds (<c>FishingSpot.Item</c>).</param>
    /// <param name="bigManualUsed">When this character last used a +150% manual; null for never.</param>
    public HoleFishing(IHoleFishingWorld world, HoleApproach approach, FishSession session, FishCatalog fish,
        Func<uint, IReadOnlyList<uint>> fishAt, FishingHoles records, Func<uint, string> nameOf, Func<DateTime?> bigManualUsed, Action<DateTime> bigManualUsedNow,
        Func<bool>? freeTrial = null, BaitBuyer? buyer = null, Func<int>? lureStock = null, SaddlebagFetch? saddlebag = null)
    {
        _saddlebag = saddlebag;
        _freeTrial = freeTrial ?? (() => false);
        _buyer = buyer;
        _lureStock = lureStock ?? (() => 20);
        _world = world;
        _approach = approach;
        _session = session;
        _fish = fish;
        _fishAt = fishAt;
        _records = records;
        _nameOf = nameOf;
        _bigManualUsed = bigManualUsed;
        _bigManualUsedNow = bigManualUsedNow;
    }

    public HoleFishingState State { get; private set; } = HoleFishingState.Idle;
    public string Status { get; private set; } = string.Empty;
    public bool Busy => State is HoleFishingState.Saddlebag or HoleFishingState.BuyingLures or HoleFishingState.Approaching or HoleFishingState.Preparing
        or HoleFishingState.Fishing;
    public FishingHole? Hole => _hole;
    public uint Bait => _bait;

    /// <summary>Everything landed this run, by item, every stand point together.</summary>
    public IReadOnlyDictionary<uint, int> Landed
    {
        get
        {
            if (State != HoleFishingState.Fishing)
                return _landed;
            var all = new Dictionary<uint, int>(_landed);
            foreach (var (id, n) in _session.Landed)
                all[id] = all.GetValueOrDefault(id) + n;
            return all;
        }
    }

    /// <summary>
    /// The baits the hole's fish bite on straight from the tackle box (no mooch), most fish first: each
    /// fish's own bait from the fish data, and every bait the community's catches here were made on.
    /// The second is what finds the Versatile Lure, which the fish data names for few fish but people
    /// have caught on at most holes. Fish with no time or weather to wait for count first: they are
    /// the ones that bite all day. The lure is the fallback, always last: a hole's own bait first,
    /// whatever the counts say — except on a free trial, where it is always first: a lure is lost only
    /// on a failed hook, bait on every cast, and a trial's gil is capped (the user, 2026-12-06).
    /// </summary>
    public static IReadOnlyList<(uint Bait, int Fish)> BaitsFor(uint holeId, FishCatalog fish, Func<uint, IReadOnlyList<uint>> fishAt,
        FishingHoles records, bool lureFirst = false)
    {
        var here = fishAt(holeId).ToHashSet();
        var byBait = new Dictionary<uint, HashSet<uint>>();
        void Add(uint bait, uint fishId) => (byBait.TryGetValue(bait, out var s) ? s : byBait[bait] = []).Add(fishId);

        foreach (var id in here)
            if (fish.ById(id) is { IsSpearfish: false, IsOcean: false, Path.Count: 1 } f)
                Add(f.Path[0], id);
        // A bait that is itself a fish is a mooch, not something from the tackle box.
        foreach (var bite in records.ById(holeId)?.Bites ?? [])
            if (bite.Bait != 0 && here.Contains(bite.Fish) && fish.ById(bite.Bait) is null)
                Add(bite.Bait, bite.Fish);

        return byBait
            .Select(b => (Bait: b.Key, Fish: b.Value.Count,
                AllDay: b.Value.Count(id => fish.ById(id) is not { } f || !f.IsTimed && !f.NeedsWeather)))
            .OrderBy(b => b.Bait == VersatileLure != lureFirst)
            .ThenByDescending(b => b.AllDay)
            .ThenByDescending(b => b.Fish)
            .ThenBy(b => b.Bait)
            .Select(b => (b.Bait, b.Fish))
            .ToList();
    }

    /// <summary>The bait to fish the hole with: the best one held, or why there is none.</summary>
    public (uint Bait, string? Problem) ChooseBait(uint holeId)
    {
        var baits = BaitsFor(holeId, _fish, _fishAt, _records, _freeTrial());
        if (baits.Count == 0)
            return (0, "no fish here is known to bite on a bait from the tackle box");
        foreach (var (bait, _) in baits)
            if (!_baitsSpent.Contains(bait) && _world.ItemCount(bait) > 0)
                return (bait, null);
        return (0, $"no bait for it in the bag — it wants {Name(baits[0].Bait)}"
                   + (baits.Count > 1 ? $" (or {string.Join(", ", baits.Skip(1).Select(b => Name(b.Bait)))})" : string.Empty));
    }

    public void Begin(FishingHole hole, IReadOnlyList<StandPoint> recorded, HoleMemory memory)
    {
        _hole = hole;
        _recorded = recorded;
        _memory = memory;
        _baitsSpent.Clear();
        _manualsRefused.Clear();
        _landed.Clear();
        _manualPressed = null;
        _stopAsked = false;
        _lureBuyFailed = false;
        _stands = 1;
        // The hole's baits (the lure among them) in the saddlebag come out first: before choosing, before buying.
        if (_saddlebag is not null)
        {
            _saddlebag.Begin(BaitsFor(hole.Id, _fish, _fishAt, _records).Select(b => b.Bait));
            Enter(HoleFishingState.Saddlebag);
            Status = _saddlebag.Status;
            return;
        }
        Supplied();
    }

    /// <summary>With what the bags hold now: lures bought if the run is short of them, else to the hole.</summary>
    private void Supplied()
    {
        if (ShouldBuyLures())
            BuyLures();
        else
            GoFish();
    }

    private void TickSaddlebag()
    {
        _saddlebag!.Tick();
        Status = _saddlebag.Status;
        if (_saddlebag.Busy)
            return;
        if (_stopAsked)
            Done("stopped, as asked");
        else
            Supplied();
    }

    /// <summary>
    /// Lures are bought (from <see cref="BaitBuyer.LimsaDocks"/>) when the run would fish on them and
    /// is short: a free trial under <see cref="LowLures"/>, anyone else only with no bait of the hole's
    /// own left. Never at a hole nobody is known to have caught anything on the lure at.
    /// </summary>
    private bool ShouldBuyLures()
    {
        if (_buyer is null || _lureBuyFailed || _hole is null)
            return false;
        if (!BaitsFor(_hole.Id, _fish, _fishAt, _records).Any(b => b.Bait == VersatileLure))
            return false;
        var held = _world.ItemCount(VersatileLure);
        return _freeTrial() ? held < LowLures : held == 0 && ChooseBait(_hole.Id).Problem is not null;
    }

    private void BuyLures()
    {
        _world.Log($"Hole fishing: {_world.ItemCount(VersatileLure)} {Name(VersatileLure)} held — buying up to {_lureStock()}.");
        _buyer!.Begin(VersatileLure, _lureStock());
        Enter(HoleFishingState.BuyingLures);
        Status = _buyer.Status;
    }

    /// <summary>The bait chosen and put on, then to the hole.</summary>
    private void GoFish()
    {
        var hole = _hole!;
        var (bait, problem) = ChooseBait(hole.Id);
        if (problem is not null)
        {
            Fault($"{hole.Name}: {problem}");
            return;
        }
        _bait = bait;
        var best = BaitsFor(hole.Id, _fish, _fishAt, _records, _freeTrial())[0].Bait;
        _world.Log($"Fishing {hole.Name} ({hole.ZoneName}, Lv {hole.Level}) dry with {Name(bait)}"
                   + (best != bait ? $" — {Name(best)} would suit it better, and none is in the bag." : "."));
        // On now, so the approach's test cast goes in with it (no bait on, and the cast is refused).
        if (_world.CurrentBait != bait)
            _world.ChangeBait(bait);
        _approach.KeepFishing = false;
        _approach.Begin(hole, _recorded, _memory);
        if (_approach.State == HoleApproachState.Faulted)
        {
            Fault(_approach.FailReason);
            return;
        }
        Enter(HoleFishingState.Approaching);
        Status = _approach.Status;
    }

    private void TickBuying()
    {
        var state = _buyer!.Tick();
        Status = _buyer.Status;
        if (_buyer.Busy)
            return;
        if (state == BaitBuyerState.Faulted)
        {
            _lureBuyFailed = true;
            _world.Log($"Hole fishing: no lures bought ({_buyer.Status}) — going on with what the bag holds.");
        }
        _baitsSpent.Remove(VersatileLure);
        if (_stopAsked)
            Done("stopped, as asked");
        else
            GoFish();
    }

    /// <summary>Let the cast in hand finish, then stop — no next stand point, no next cast.</summary>
    public void StopAfterCast()
    {
        if (!Busy || _stopAsked)
            return;
        _stopAsked = true;
        _world.Log("Hole fishing: stopping after this cast, as asked.");
        switch (State)
        {
            case HoleFishingState.Approaching:
                _approach.StopWhenFree();
                break;
            case HoleFishingState.Preparing:
                Done("stopped, as asked");
                break;
            case HoleFishingState.BuyingLures:
            case HoleFishingState.Saddlebag:
                break; // the purchase or move in hand is finished, then it stops
            case HoleFishingState.Fishing:
                _session.Stop();
                break;
        }
    }

    /// <summary>Stop now: travel stopped, the line reeled in.</summary>
    public void Cancel()
    {
        if (!Busy)
            return;
        if (_session.Busy)
            _session.Cancel();
        if (_approach.Busy)
            _approach.Cancel();
        if (_buyer is { Busy: true })
            _buyer.Cancel();
        if (_saddlebag is { Busy: true })
        {
            _saddlebag.Cancel();
            _saddlebag.Tick(); // asks the window shut
        }
        Done("stopped");
    }

    public HoleFishingState Tick()
    {
        switch (State)
        {
            case HoleFishingState.Saddlebag: TickSaddlebag(); break;
            case HoleFishingState.BuyingLures: TickBuying(); break;
            case HoleFishingState.Approaching: TickApproach(); break;
            case HoleFishingState.Preparing: TickPreparing(); break;
            case HoleFishingState.Fishing: TickFishing(); break;
        }
        return State;
    }

    private void TickApproach()
    {
        var state = _approach.Tick();
        Status = _approach.Status;
        switch (state)
        {
            case HoleApproachState.Ready:
                if (_stopAsked)
                    Done("stopped, as asked");
                else
                    Enter(HoleFishingState.Preparing);
                break;
            case HoleApproachState.Faulted:
                Fault(_approach.FailReason);
                break;
            case HoleApproachState.Idle:
                Done("stopped, as asked");
                break;
        }
    }

    /// <summary>On the ground at a stand point, the line out: the bait on, then the manuals, then fish.</summary>
    private void TickPreparing()
    {
        var now = _world.UtcNow;
        if (_world.IsOccupied)
            return;

        if (_world.CurrentBait != _bait)
        {
            Status = $"Putting on {Name(_bait)}";
            if (now - _phaseStart > BaitWait)
            {
                Fault($"{Name(_bait)} would not go on the line");
                return;
            }
            if (_baitAskedAt == default || now - _baitAskedAt > BaitRetry)
            {
                _baitAskedAt = now;
                _world.ChangeBait(_bait);
            }
            return;
        }

        if (TickManuals(now))
            return;

        if (!_session.Begin(new FishSessionRequest { RequestedBy = "Hole fishing", Bait = _bait, ForSale = true }))
        {
            Fault(_session.Reason);
            return;
        }
        Status = $"{_hole!.Name}: fishing every bite, stand point {_stands}";
        State = HoleFishingState.Fishing;
    }

    /// <summary>One manual at a time: pressed, then waited on to take. True while one is in hand.</summary>
    private bool TickManuals(DateTime now)
    {
        if (_manualPressed is { } pressed)
        {
            var took = pressed.Manual.Status is { } status
                ? _world.HasStatus(status)
                : _world.ItemCount(pressed.Manual.ItemId) < pressed.Held;
            if (took)
            {
                _manualPressed = null;
                if (pressed.Manual.Status is null)
                    _bigManualUsedNow(now);
                _world.Log($"{pressed.Manual.Name} is up.");
                _nextManualAt = now + ManualGap;
                return true;
            }
            if (now - pressed.At <= ManualWait)
                return true;
            _manualPressed = null;
            _manualsRefused.Add(pressed.Manual.ItemId);
            _world.Log($"{pressed.Manual.Name}: the game did not take it — not tried again this run.");
            _nextManualAt = now + ManualGap;
            return true;
        }
        if (now < _nextManualAt)
            return true;

        foreach (var manual in Manuals)
        {
            if (!Wanted(manual, now))
                continue;
            var held = _world.ItemCount(manual.ItemId);
            Status = $"Reading a {manual.Name}";
            _world.Log($"Using a {manual.Name} ({held} held).");
            _manualPressed = (manual, held, now);
            _world.UseItem(manual.ItemId);
            return true;
        }
        return false;
    }

    /// <summary>Held, usable, not refused this run, and its effect is not running.</summary>
    private bool Wanted(SurvivalManual manual, DateTime now)
    {
        if (_manualsRefused.Contains(manual.ItemId) || _world.ItemCount(manual.ItemId) <= 0)
            return false;
        if (manual.Status is { } status)
        {
            if (_world.HasStatus(status))
                return false;
        }
        else if (_bigManualUsed() is { } last && now - last < manual.Lasts)
            return false;
        return _world.CanUseItem(manual.ItemId);
    }

    private void TickFishing()
    {
        var state = _session.Tick();
        if (_session.Busy)
            return;
        foreach (var (id, n) in _session.Landed)
            _landed[id] = _landed.GetValueOrDefault(id) + n;

        if (state == FishSessionState.Faulted)
        {
            Fault(_session.Reason);
            return;
        }
        if (state == FishSessionState.StoppedAsAsked || _stopAsked)
        {
            Done("stopped, as asked");
            return;
        }
        switch (_session.Code)
        {
            case FishSessionCode.Amiss:
                if (_approach.MoveOn())
                {
                    _stands++;
                    Enter(HoleFishingState.Approaching);
                    Status = _approach.Status;
                }
                else
                    Done($"fished dry — the fish sense something amiss at every stand point ({_stands})");
                return;
            case FishSessionCode.NoBait:
                _baitsSpent.Add(_bait);
                if (ShouldBuyLures())
                {
                    _world.Log($"Out of {Name(_bait)} — off to buy lures, then back to {_hole!.Name}.");
                    BuyLures();
                    return;
                }
                var (next, problem) = ChooseBait(_hole!.Id);
                if (problem is not null)
                {
                    Done($"out of {Name(_bait)}, and {problem}");
                    return;
                }
                _world.Log($"Out of {Name(_bait)} — going on with {Name(next)}.");
                _bait = next;
                Enter(HoleFishingState.Preparing);
                return;
            default:
                Done(_session.Reason);
                return;
        }
    }

    private void Enter(HoleFishingState state)
    {
        State = state;
        _phaseStart = _world.UtcNow;
        _baitAskedAt = default;
    }

    private void Done(string why)
    {
        Status = $"{_hole?.Name}: {why} — {_landed.Values.Sum()} landed.";
        State = HoleFishingState.Done;
        _world.Log($"Hole fishing: {Status}");
    }

    private void Fault(string reason)
    {
        Status = reason;
        State = HoleFishingState.Faulted;
        _world.Log($"Hole fishing stopped: {reason}");
    }

    private string Name(uint id) => _nameOf(id);
}
