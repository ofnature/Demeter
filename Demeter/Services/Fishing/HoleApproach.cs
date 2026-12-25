using System;
using System.Collections.Generic;
using Demeter.Services.Travel;

namespace Demeter.Services.Fishing;

/// <summary>What getting to a fishing hole needs of the game, beyond travel.</summary>
public interface IHoleWorld
{
    DateTime UtcNow { get; }
    bool IsOccupied { get; }
    bool IsMounted { get; }
    uint CurrentClassJob { get; }

    /// <summary>Equip a gearset for this class. False when the character has none, with a reason.</summary>
    bool EquipGearsetFor(uint classJobId, out string reason);

    /// <summary>
    /// With no gearset for the class, one is being made: the game's Recommended Gear put on and
    /// saved. The switch is not over until it is, though the class may already read right. Reading
    /// it drives it.
    /// </summary>
    bool GearingUp => false;

    /// <summary>Why making that gearset stopped short; empty when it did not.</summary>
    string GearUpFailure => string.Empty;

    /// <summary>Turn to face this way (the game's yaw: zero is south, anticlockwise).</summary>
    void Face(float rotation);

    /// <summary>
    /// The game's own verdict on Cast from where the character stands: 0 means it can be cast. The
    /// codes for "no water here" are not verified, so anything non-zero is only logged and the test
    /// cast is what decides.
    /// </summary>
    uint CastStatus { get; }
    bool Cast();
    bool Quit();

    /// <summary>The line is in the water (ConditionFlag.Fishing).</summary>
    bool IsFishing { get; }

    void Log(string message);
}

public enum HoleApproachState { Idle, SwitchingJob, Travelling, Facing, TestCasting, Reeling, Ready, Faulted }

/// <summary>
/// Get to a fishing hole and prove it can be fished from: Fisher on, travel to a stand point (Lifestream
/// into the zone, Ariadne to the spot, feet on the ground), face the water, and make a test cast.
/// The line in the water is the proof; it is reeled in again unless the caller wants to keep fishing.
///
/// <para>
/// Stand points come from <see cref="HoleMemory.Order"/>: what worked here before, then the community
/// records most used first. One that cannot be reached, or where the cast does not take, is
/// remembered as bad and the next is tried — a ledge or a wall at one recorded spot is not the hole
/// being unfishable.
/// </para>
/// </summary>
public sealed class HoleApproach
{
    public const uint Fisher = 18;

    private static readonly TimeSpan JobWait = TimeSpan.FromSeconds(15);

    /// <summary>A gearset change asked for while the game is busy (a repair just ended) is dropped, so it is asked for again.</summary>
    private static readonly TimeSpan JobRetry = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan FaceSettle = TimeSpan.FromMilliseconds(400);

    /// <summary>How long to ask for a bait to go on before casting with whatever is.</summary>
    private static readonly TimeSpan BaitWait = TimeSpan.FromSeconds(6);

    /// <summary>A cast that took shows the line in the water within a couple of seconds.</summary>
    private static readonly TimeSpan CastWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ReelWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(1.5);

    /// <summary>Stand points tried before the hole itself is given up on.</summary>
    private const int MaxStands = 4;

    private readonly IHoleWorld _world;
    private readonly ITravel _travel;
    private readonly Action _saveMemory;

    private FishingHole? _hole;
    private HoleMemory? _memory;
    private IReadOnlyList<StandPoint> _stands = [];
    private int _index;
    private int _tried;
    private DateTime _phaseStart;
    private DateTime _lastTry;

    public HoleApproach(IHoleWorld world, ITravel travel, Action saveMemory)
    {
        _world = world;
        _travel = travel;
        _saveMemory = saveMemory;
    }

    public HoleApproachState State { get; private set; } = HoleApproachState.Idle;
    public string Status { get; private set; } = string.Empty;
    public string FailReason { get; private set; } = string.Empty;

    /// <summary>Leave the line in the water once it is proven — the fisher's start. False reels it in.</summary>
    public bool KeepFishing { get; set; }

    /// <summary>The stand point in use, once one has been reached.</summary>
    public StandPoint? Stand => _index < _stands.Count ? _stands[_index] : null;

    public bool Busy => State is not (HoleApproachState.Idle or HoleApproachState.Ready or HoleApproachState.Faulted);

    /// <summary>Stand points the fish sensed something amiss at, this run: not gone back to.</summary>
    private readonly List<StandPoint> _amiss = [];

    private Func<bool>? _baitOn;

    /// <param name="baitOn">
    /// Asked before each test cast: whether the bait to fish with is on, putting it on when it is not. With
    /// no bait on the game refuses the cast, which would be held against the stand point.
    /// </param>
    public void Begin(FishingHole hole, IReadOnlyList<StandPoint> recorded, HoleMemory memory, Func<bool>? baitOn = null)
    {
        _baitOn = baitOn;
        _hole = hole;
        _memory = memory;
        _stands = memory.Order(recorded);
        _index = 0;
        _tried = 0;
        _amiss.Clear();
        FailReason = string.Empty;
        _stopWhenFree = false;
        if (_stands.Count == 0)
        {
            Fault($"{hole.Name}: no stand point is known for this hole (none recorded, or every one failed before)");
            return;
        }
        Enter(HoleApproachState.SwitchingJob);
    }

    /// <summary>
    /// "The fish sense something amiss. Perhaps it is time to try another location": this stand
    /// point is fished out for now, the hole is not. Go to another of the hole's stand points and
    /// prove it as at the start, the line left in if <see cref="KeepFishing"/>. Nothing is held
    /// against the spot. False, with nothing done, when every stand point has been fished out.
    /// </summary>
    public bool MoveOn()
    {
        if (_hole is null || Stand is not { } here)
            return false;
        _amiss.Add(here);
        for (var step = 1; step < _stands.Count; step++)
        {
            var next = (_index + step) % _stands.Count;
            if (_amiss.Exists(a => a.SameAs(_stands[next])))
                continue;
            _world.Log($"{_hole.Name}: the fish sense something amiss at stand point {_index + 1} — moving to stand point {next + 1} of {_stands.Count}.");
            _index = next;
            _tried = 0;
            FailReason = string.Empty;
            _stopWhenFree = false;
            Enter(HoleApproachState.SwitchingJob);
            return true;
        }
        return false;
    }

    public void Cancel()
    {
        _travel.Cancel();
        if (_world.IsFishing)
            _world.Quit();
        State = HoleApproachState.Idle;
        Status = string.Empty;
    }

    /// <summary>Set by <see cref="StopWhenFree"/>: no next stand point, no line left in. Begin clears it.</summary>
    private bool _stopWhenFree;

    /// <summary>
    /// Stop as soon as no line is in the water: now when switching class, on the way or facing the
    /// water; otherwise once the test cast is reeled in, with no next stand point tried.
    /// </summary>
    public void StopWhenFree()
    {
        if (State is HoleApproachState.SwitchingJob or HoleApproachState.Travelling or HoleApproachState.Facing)
            StopAsAsked();
        else if (Busy)
            _stopWhenFree = true;
    }

    private void StopAsAsked()
    {
        Cancel();
        Status = "Stopped, as asked.";
    }

    public HoleApproachState Tick()
    {
        var now = _world.UtcNow;
        switch (State)
        {
            case HoleApproachState.SwitchingJob: TickJob(now); break;
            case HoleApproachState.Travelling: TickTravel(); break;
            case HoleApproachState.Facing: TickFacing(now); break;
            case HoleApproachState.TestCasting: TickCast(now); break;
            case HoleApproachState.Reeling: TickReel(now); break;
        }
        return State;
    }

    private void TickJob(DateTime now)
    {
        if (_world.GearingUp)
        {
            Status = "Saving a Fisher gearset: putting on the game's Recommended Gear";
            _phaseStart = now;
            return;
        }
        if (_lastTry != default && _world.GearUpFailure is { Length: > 0 } noGearset)
        {
            Fault(noGearset);
            return;
        }
        if (_world.CurrentClassJob == Fisher)
        {
            BeginTravel();
            return;
        }
        if (now - _phaseStart > JobWait)
        {
            Fault("could not switch to Fisher");
            return;
        }
        if (_lastTry != default && now - _lastTry < JobRetry)
            return;
        _lastTry = now;
        Status = "Switching to Fisher";
        if (!_world.EquipGearsetFor(Fisher, out var reason))
            Fault(reason.Length > 0 ? reason : "no Fisher gearset — save one, then try again");
    }

    private void BeginTravel()
    {
        var stand = _stands[_index];
        Status = $"{_hole!.Name}: going to stand point {_index + 1} of {_stands.Count}";
        _travel.Begin(_hole.TerritoryId, stand.Position, fly: true, land: true);
        Enter(HoleApproachState.Travelling);
    }

    private void TickTravel()
    {
        switch (_travel.Tick())
        {
            case TravelStatus.Done:
                _world.Face(_stands[_index].Rotation);
                Enter(HoleApproachState.Facing);
                break;
            case TravelStatus.Failed when _travel.Failure == TravelFailure.Point:
                NextStand($"could not be reached ({_travel.FailReason})");
                break;
            case TravelStatus.Failed:
                // No way into the zone, a refused teleport, the keys taken: nothing to do with this
                // stand point, so nothing is held against it — and the next point would fail the same.
                Fault($"{_hole!.Name}: could not get there — {_travel.FailReason}");
                break;
        }
    }

    private void TickFacing(DateTime now)
    {
        if (_world.IsMounted || _world.IsOccupied || now - _phaseStart < FaceSettle)
            return;
        if (_baitOn is not null && now - _phaseStart < BaitWait)
        {
            if (now - _lastTry < Retry)
                return;
            _lastTry = now;
            if (!_baitOn())
                return;
        }
        var status = _world.CastStatus;
        if (status != 0)
            _world.Log($"{_hole!.Name}: Cast reports status {status} from stand point {_index + 1} — trying it anyway.");
        Enter(HoleApproachState.TestCasting);
    }

    private void TickCast(DateTime now)
    {
        if (_world.IsFishing)
        {
            var stand = _stands[_index];
            _memory!.Worked(stand);
            _saveMemory();
            _world.Log($"{_hole!.Name}: fishing works from ({stand.X:F1}, {stand.Y:F1}, {stand.Z:F1}).");
            if (KeepFishing && !_stopWhenFree)
            {
                Status = $"{_hole.Name}: line in the water.";
                State = HoleApproachState.Ready;
                return;
            }
            Enter(HoleApproachState.Reeling);
            return;
        }
        if (now - _phaseStart > CastWait)
        {
            NextStand("the test cast did not take (no water in reach, or facing the wrong way)");
            return;
        }
        if (now - _lastTry < Retry || _world.IsOccupied)
            return;
        _lastTry = now;
        Status = $"{_hole!.Name}: test cast";
        _world.Cast();
    }

    private void TickReel(DateTime now)
    {
        if (!_world.IsFishing && !_world.IsOccupied)
        {
            Status = $"{_hole!.Name}: proven — the line came in.";
            State = HoleApproachState.Ready;
            return;
        }
        if (now - _phaseStart > ReelWait)
        {
            Fault("the line would not come in — reel it in by hand");
            return;
        }
        if (now - _lastTry < Retry)
            return;
        _lastTry = now;
        _world.Quit();
    }

    private void NextStand(string why)
    {
        var stand = _stands[_index];
        _memory!.Failed(stand);
        _saveMemory();
        _world.Log($"{_hole!.Name}, stand point {_index + 1}: {why}.");
        if (_stopWhenFree)
        {
            StopAsAsked();
            return;
        }
        _index++;
        _tried++;
        if (_index >= _stands.Count || _tried >= MaxStands)
        {
            Fault($"{_hole.Name}: none of {_tried} stand point(s) worked — {why}");
            return;
        }
        BeginTravel();
    }

    private void Enter(HoleApproachState state)
    {
        State = state;
        _phaseStart = _world.UtcNow;
        _lastTry = default;
    }

    private void Fault(string reason)
    {
        _travel.Cancel();
        FailReason = reason;
        Status = reason;
        State = HoleApproachState.Faulted;
    }
}
