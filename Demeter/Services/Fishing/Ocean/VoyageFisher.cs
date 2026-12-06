using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Demeter.Services.Fishing.Ocean;

public enum VoyageFisherState { Idle, Waiting, Walking, Baiting, Fishing, Done }

/// <summary>
/// Fishes an ocean voyage with Demeter's own fisher (the user's choice: not AutoHook). It starts by
/// itself once aboard while the Ocean Fishing mode is chosen, and stops when the voyage is over.
/// <list type="bullet">
/// <item>At each stop, the held bait whose fish there are worth the most points (fish of the stop's
/// time of day only) goes on, and every bite is hooked.</item>
/// <item>When a spectral current comes or goes, the cast in hand is finished and the bait changed
/// for the other spot's fish.</item>
/// <item>GP is spent only in a spectral current: Triple Hook, else Double Hook, on every bite
/// (Thaliak's Favor is the session's own, any time).</item>
/// <item>The Versatile Lure is the fallback; a free trial character uses it first (lost only on a
/// failed hook), as in Hole Fishing.</item>
/// </list>
/// Between stops the game takes the rod away; the session in hand is let go and a new one starts at
/// the next stop. When a stop's first cast will not go in, the character is off the rail: it walks
/// to a rail point known for this boat (<see cref="RailPoints"/>) and casts again; with none known, or
/// none reached, it asks for the rail and tries again every few seconds.
/// </summary>
public sealed class VoyageFisher
{
    private static readonly TimeSpan BaitWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RetryWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ShortRetry = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Where to fish from on each boat, by territory: the deck spot at the rail, facing the sea. The
    /// Indigo route's (900) is Grakor's, recorded 2026-12-06 walking from the boarding spot down to the
    /// rail; the Ruby route's boat (1163) is not recorded yet.
    /// </summary>
    public static readonly IReadOnlyDictionary<uint, IReadOnlyList<StandPointRequest>> RailPoints =
        new Dictionary<uint, IReadOnlyList<StandPointRequest>>
        {
            [900] = [new StandPointRequest { X = 6.98f, Y = 5.24f, Z = -17.20f, Facing = 1.80f }],
        };

    private readonly IOceanVoyageSource _voyage;
    private readonly IHoleFishingWorld _world;
    private readonly FishSession _session;
    private readonly FishCatalog _fish;
    private readonly Func<uint, IReadOnlyList<uint>> _fishAt;
    private readonly Func<uint, string> _nameOf;
    private readonly Func<bool> _wanted;
    private readonly Func<bool> _freeTrial;
    private readonly FishStand? _stand;
    private readonly Func<uint> _territory;
    private readonly Dictionary<uint, int> _landed = new();
    private bool _walking;
    private int _walkedAt = -1;

    private bool _ours;
    private bool _collected;
    private bool _switching;
    private uint _spot;
    private int _zone = -1;
    private uint _baitFor;
    private DateTime _baitAsked;
    private DateTime _retryAt;
    private uint _saidNoBaitFor;
    private int _saidRailAt = -1;
    private VoyageStatus? _lastStatus;
    private bool? _lastSpectral;

    private bool _over;
    private bool _landing;

    /// <summary>A cast has gone in at this stop: the rail is reached, so a refused cast is the stop ending, not where we stand.</summary>
    private bool _castThisStop;

    /// <param name="wanted">Whether to fish a voyage now: the Ocean Fishing mode is chosen.</param>
    public VoyageFisher(IOceanVoyageSource voyage, IHoleFishingWorld world, FishSession session, FishCatalog fish,
        Func<uint, IReadOnlyList<uint>> fishAt, Func<uint, string> nameOf, Func<bool> wanted, Func<bool>? freeTrial = null,
        FishStand? stand = null, Func<uint>? territory = null)
    {
        _stand = stand;
        _territory = territory ?? (() => 0);
        _voyage = voyage;
        _world = world;
        _session = session;
        _fish = fish;
        _fishAt = fishAt;
        _nameOf = nameOf;
        _wanted = wanted;
        _freeTrial = freeTrial ?? (() => false);
    }

    public VoyageFisherState State { get; private set; } = VoyageFisherState.Idle;
    public string Status { get; private set; } = string.Empty;
    public bool Busy => State is VoyageFisherState.Waiting or VoyageFisherState.Walking or VoyageFisherState.Baiting or VoyageFisherState.Fishing;

    /// <summary>True once, when a voyage fished to its end has put the character ashore (not after Demeter's Stop).</summary>
    public bool TakeLanding()
    {
        if (!_landing)
            return false;
        _landing = false;
        return true;
    }

    /// <summary>Everything landed this voyage, by fish.</summary>
    public IReadOnlyDictionary<uint, int> Landed => _landed;

    /// <summary>
    /// The baits for an ocean spot, best first: each bait scored by the points of the fish there that
    /// bite on it straight from the tackle box (mooched fish left out) and swim at this time of day.
    /// The Versatile Lure last, or first when <paramref name="lureFirst"/>.
    /// </summary>
    public static IReadOnlyList<uint> BaitsFor(uint spotId, int timeOfDay, FishCatalog fish, Func<uint, IReadOnlyList<uint>> fishAt, bool lureFirst = false)
    {
        var time = timeOfDay switch { 1 => "Day", 2 => "Sunset", 3 => "Night", _ => null };
        var baits = fishAt(spotId)
            .Select(fish.ById)
            .Where(f => f is { Path.Count: 1 } && SwimsAt(f, time))
            .GroupBy(f => f!.Path![0])
            .Where(g => g.Key != HoleFishing.VersatileLure)
            .OrderByDescending(g => g.Sum(f => f!.Points ?? 1))
            .ThenBy(g => g.Key)
            .Select(g => g.Key)
            .ToList();
        if (lureFirst)
            baits.Insert(0, HoleFishing.VersatileLure);
        else
            baits.Add(HoleFishing.VersatileLure);
        return baits;
    }

    private static bool SwimsAt(FishInfo? fish, string? time)
        => time is null || fish?.Ocean is not { Count: > 0 } times || times.Contains("Always") || times.Contains(time);

    /// <summary>Demeter's Stop: the line in, and this voyage left alone until the next one.</summary>
    public void Cancel()
    {
        if (!Busy)
            return;
        EndSession();
        State = VoyageFisherState.Done;
        Status = "Stopped";
        _world.Log("Ocean fishing: stopped for this voyage.");
    }

    public VoyageFisherState Tick()
    {
        var reading = _voyage.Read();
        if (reading is null)
        {
            if (State != VoyageFisherState.Idle)
            {
                EndSession();
                _landing = State == VoyageFisherState.Done && _over;
                State = VoyageFisherState.Idle;
                Status = string.Empty;
            }
            return State;
        }
        if (State == VoyageFisherState.Done)
            return State;
        if (!_wanted())
        {
            if (Busy)
            {
                EndSession();
                State = VoyageFisherState.Idle;
                Status = string.Empty;
            }
            return State;
        }
        if (State == VoyageFisherState.Idle)
            Board(reading);
        if (reading.Status != _lastStatus || reading.Spectral != _lastSpectral)
        {
            // What the boat does, as the game says it: how a stop ends is still being learned.
            _world.Log($"Ocean fishing: the voyage reads {reading.Status}{(reading.Spectral ? ", spectral current" : string.Empty)}"
                       + $" (stop {reading.Zone + 1}{(_lastStatus is { } was ? $", was {was}" : string.Empty)}).");
            _lastStatus = reading.Status;
            _lastSpectral = reading.Spectral;
        }

        var now = _world.UtcNow;
        switch (reading.Status)
        {
            case VoyageStatus.Finished:
                EndSession();
                _over = true;
                State = VoyageFisherState.Done;
                Status = $"Voyage over — {_landed.Values.Sum()} landed";
                _world.Log($"Ocean fishing: the voyage is over — {Summary()}.");
                return State;
            case not VoyageStatus.Fishing:
                // Between stops the game puts the rod away.
                EndSession();
                _spot = 0;
                State = VoyageFisherState.Waiting;
                Status = reading.Status == VoyageStatus.SwitchingZone ? "Sailing to the next stop" : "Waiting for the stop to open";
                return State;
        }

        if (reading.Zone != _zone)
        {
            _zone = reading.Zone;
            _castThisStop = false;
            _world.Log($"Ocean fishing: stop {reading.Zone + 1} of 3, {reading.ZoneName}{TimeName(reading.TimeOfDay)}.");
        }

        if (_walking && _stand is { } stand)
        {
            if (stand.Busy)
            {
                stand.Tick();
                return State;
            }
            _walking = false;
            if (stand.State == FishStandState.Stood)
                _retryAt = default;   // at the rail: cast again now
            else
            {
                _saidRailAt = reading.Zone;
                _world.Log($"Ocean fishing: could not walk to the rail ({stand.Reason}) — stand at the ship's rail, facing the sea; trying again every few seconds.");
                Status = "Stand at the rail, facing the sea";
            }
        }

        var spot = reading.Spectral ? reading.SpectralSpot : reading.NormalSpot;
        if (_session.Busy)
        {
            if (!_ours)
            {
                Status = "Fishing by hand (\"Fish here\") — left alone";
                return State;
            }
            if (spot != _spot && !_switching)
            {
                _switching = true;
                _session.Stop();
                _world.Log(reading.Spectral
                    ? "Spectral current! Changing bait after this cast."
                    : "The spectral current is over: changing bait back after this cast.");
            }
            return State;
        }
        if (_ours)
            SessionEnded(now, reading);
        if (_walking)
            return State;

        if (now < _retryAt || _world.IsOccupied)
            return State;

        var bait = BaitsFor(spot, reading.TimeOfDay, _fish, _fishAt, _freeTrial()).FirstOrDefault(b => _world.ItemCount(b) > 0);
        if (bait == 0)
        {
            if (_saidNoBaitFor != spot)
            {
                _saidNoBaitFor = spot;
                var wanted = string.Join(", ", BaitsFor(spot, reading.TimeOfDay, _fish, _fishAt).Select(_nameOf));
                _world.Log($"Ocean fishing: no bait held for {(reading.Spectral ? "the spectral current" : reading.ZoneName)} (it takes {wanted}).");
            }
            State = VoyageFisherState.Waiting;
            Status = "No bait for this stop";
            _retryAt = now + RetryWait;
            return State;
        }

        if (_world.CurrentBait != bait)
        {
            if (State != VoyageFisherState.Baiting || _baitFor != bait)
            {
                State = VoyageFisherState.Baiting;
                _baitFor = bait;
                _baitAsked = now;
                Status = $"Putting on {_nameOf(bait)}";
                _world.ChangeBait(bait);
            }
            else if (now - _baitAsked > BaitWait)
            {
                _world.Log($"Ocean fishing: {_nameOf(bait)} would not go on; trying again.");
                State = VoyageFisherState.Waiting;
                _retryAt = now + RetryWait;
            }
            return State;
        }

        _spot = spot;
        _switching = false;
        if (_session.Begin(new FishSessionRequest { RequestedBy = "Ocean fishing", Bait = bait, MultiHook = reading.Spectral, ForSale = true }))
        {
            _ours = true;
            _collected = false;
            State = VoyageFisherState.Fishing;
            Status = $"Fishing {(reading.Spectral ? "the spectral current" : reading.ZoneName)} with {_nameOf(bait)}"
                     + (reading.Spectral ? " — Double/Triple Hook" : string.Empty);
        }
        else
        {
            State = VoyageFisherState.Waiting;
            Status = $"Cannot fish: {_session.Reason}";
            _retryAt = now + RetryWait;
        }
        return State;
    }

    private void Board(VoyageReading reading)
    {
        _landed.Clear();
        _over = false;
        _landing = false;
        _ours = false;
        _spot = 0;
        _zone = -1;
        _saidNoBaitFor = 0;
        _saidRailAt = -1;
        _lastStatus = null;
        _lastSpectral = null;
        _walking = false;
        _walkedAt = -1;
        _castThisStop = false;
        _retryAt = default;
        State = VoyageFisherState.Waiting;
        Status = "Aboard";
        _world.Log($"Ocean fishing: aboard {reading.RouteName} — fishing the voyage.");
    }

    /// <summary>Our session has ended by itself: what landed is kept, and a refused cast tried again.</summary>
    private void SessionEnded(DateTime now, VoyageReading reading)
    {
        Collect();
        _ours = false;
        State = VoyageFisherState.Waiting;
        if (_session.Casts > 0)
            _castThisStop = true;
        if (_session.Code == FishSessionCode.CannotFishHere && _castThisStop)
        {
            // Casts went in here a moment ago: the stop is ending, not the character off the rail.
            Status = "The stop is ending";
            _retryAt = now + RetryWait;
        }
        else if (_session.Code == FishSessionCode.CannotFishHere && _walkedAt != reading.Zone && _stand is { } stand
                 && RailPoints.TryGetValue(_territory(), out var rail))
        {
            // Off the rail: walk there (once a stop) and cast again.
            _walkedAt = reading.Zone;
            if (stand.Begin(new FishStandRequest { RequestedBy = "Ocean fishing", Points = [.. rail] }))
            {
                _walking = true;
                State = VoyageFisherState.Walking;
                Status = "Walking to the rail";
                _world.Log("Ocean fishing: the cast did not go in — walking to the rail.");
            }
            else
                _retryAt = now + ShortRetry;
        }
        else if (_session.Code == FishSessionCode.CannotFishHere)
        {
            if (_saidRailAt != reading.Zone)
            {
                _saidRailAt = reading.Zone;
                _world.Log("Ocean fishing: the cast did not go in — stand at the ship's rail, facing the sea; trying again every few seconds.");
            }
            Status = "Stand at the rail, facing the sea";
            _retryAt = now + RetryWait;
        }
        else if (_session.Code is not (FishSessionCode.None or FishSessionCode.NoBait))
            _retryAt = now + ShortRetry;
    }

    /// <summary>Let go of our session (the game has taken the rod, or we were stopped), keeping what landed.</summary>
    private void EndSession()
    {
        if (_walking)
        {
            _stand?.Cancel();
            _walking = false;
        }
        if (!_ours)
            return;
        if (_session.Busy)
            _session.Cancel();
        if (_session.Casts > 0)
            _castThisStop = true;
        Collect();
        _ours = false;
        _switching = false;
    }

    private void Collect()
    {
        if (_collected)
            return;
        _collected = true;
        foreach (var (fish, amount) in _session.Landed)
            _landed[fish] = _landed.GetValueOrDefault(fish) + amount;
    }

    private string Summary()
        => _landed.Count == 0
            ? "nothing landed"
            : $"{_landed.Values.Sum()} landed: " + string.Join(", ", _landed.OrderByDescending(l => l.Value).Select(l => $"{_nameOf(l.Key)} ×{l.Value}"));

    private static string TimeName(int timeOfDay) => timeOfDay switch
    {
        1 => " (day)",
        2 => " (sunset)",
        3 => " (night)",
        _ => string.Empty,
    };
}
