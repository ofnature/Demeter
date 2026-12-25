using System;
using System.Collections.Generic;
using System.Linq;
using Demeter.Services.Travel;
using Demeter.Services.Gathering;

namespace Demeter.Services.Gathering;

/// <summary>
/// Demeter's gatherer, one item at a time — what the gather lists run each item through, and what
/// <c>Demeter.Item.*</c> offers a plugin that would otherwise hand off.
///
/// <para>
/// The interface is the seam Odysseus keeps: its quest Gather steps and custom deliveries take an
/// <c>IOwnGatherer</c>, which is now an IPC client for this one, and behave exactly as before when
/// there is none: hand to GatherBuddy, and stop with a reason when that cannot help.
/// GatherBuddy's auto-gather lists have no notion of a collectability threshold, which is why a
/// delivery for six Glass Eye at 240 ends with it switching itself off having gathered nothing
/// useful — the failure this exists to replace.
/// </para>
/// </summary>
public interface IOwnGatherer
{
    /// <summary>
    /// Off by default. Opening a node has locked the client more than once and the cause is not
    /// understood, so nothing reaches that code without being switched on deliberately — a delivery
    /// falls back to the GatherBuddy handoff exactly as it did before.
    /// </summary>
    bool Enabled { get; set; }

    /// <summary>There is a node with coordinates for this item, so it is worth trying.</summary>
    bool CanGather(uint itemId, uint territoryHint = 0);

    /// <summary>Why <see cref="CanGather"/> said no, for the log: which link is missing.</summary>
    string WhyNot(uint itemId, uint territoryHint = 0);

    /// <summary>The zone the gatherer would go to for this item, or null when it cannot place it.</summary>
    uint? ZoneOf(uint itemId);

    /// <summary>Where the item is found, for people: "Yak T'el — Miner Lv 90". Empty when the sheets do not say.</summary>
    string Where(uint itemId);

    /// <summary>"up · 4:12 left" or "in 12:34" for an item only timed nodes yield; empty otherwise.</summary>
    string Timer(uint itemId, DateTime utc) => string.Empty;

    /// <summary>
    /// "needs Botanist 55; this character is Botanist 49 — …" when no node of the item would show
    /// to this character: all above its level, or waiting on a folklore tome or quest it has not
    /// done. Null when one is in reach, or when the item is not from a node at all.
    /// </summary>
    string? Lock(uint itemId) => null;

    /// <summary>
    /// For an item only timed nodes yield: zero when it can be gathered now, else the wait until it
    /// can. Null when the item is not timed-only — the ordinary <see cref="CanGather"/> applies.
    /// </summary>
    TimeSpan? WaitFor(uint itemId, DateTime utc) => null;

    /// <summary>At a node — opening it, working it, or closing its window. Stopping now would waste it.</summary>
    bool AtNode => false;

    /// <summary>For a timed-only item whose window is up: how long it stays up. Null otherwise.</summary>
    TimeSpan? UpFor(uint itemId, DateTime utc) => null;

    /// <summary>
    /// The timed nodes of the item that are up now and would show to this character. One node can
    /// carry several items (Mor Dhona's carries all six clusters), and once worked it is gone for
    /// the window for all of them. Empty when none is up or the item is not timed.
    /// </summary>
    IReadOnlyCollection<uint> TimedNodesUp(uint itemId, DateTime utc) => [];

    /// <summary>Go and get <paramref name="count"/> of it at <paramref name="collectability"/> or better.</summary>
    bool Start(uint itemId, int count, int collectability, uint territoryHint = 0);

    /// <summary>
    /// Gather from nodes the caller names, walking spots the caller names: a gathering leve's own
    /// nodes, which no atlas places and which only stand while the leve is under way. The nodes'
    /// targets all share the item, zone and class. False when it would not begin.
    /// </summary>
    bool StartAt(IReadOnlyList<GatheringTarget> targets, int count) => false;

    /// <summary>Drive it. Whatever started it is responsible for ticking it.</summary>
    void Tick();

    bool Busy { get; }

    /// <summary>Gave up. <see cref="Status"/> says why.</summary>
    bool Faulted { get; }

    string Status { get; }

    /// <summary>Walk it all through without touching a node. See <see cref="GatherRunner.DryRun"/>.</summary>
    bool DryRun { get; set; }

    /// <summary>Open one node, report what the window says, and stop. See <see cref="GatherRunner.ProbeOnly"/>.</summary>
    bool ProbeOnly { get; set; }

    void Stop();

    /// <summary>
    /// Finish the node or cast in hand, then stop: no next spot, no next cast. <see cref="Busy"/>
    /// falls once the character is free; <see cref="Start"/> clears it. Without a gentler way, stop now.
    /// </summary>
    void RequestStopAfterRun() => Stop();
}

/// <summary>
/// <see cref="GatherRunner"/> behind <see cref="IOwnGatherer"/>: resolve the item to a node, start
/// the runner on it, and report how it is doing.
/// </summary>
public sealed class OwnGatherer : IOwnGatherer
{
    private readonly GatherRunner _runner;
    private readonly IGatheringSource _source;
    private readonly NodeAtlas _atlas;
    private readonly Action<string> _log;

    public OwnGatherer(GatherRunner runner, IGatheringSource source, NodeAtlas atlas, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(atlas);

        _runner = runner;
        _source = source;
        _atlas = atlas;
        _log = log;
    }

    public bool Enabled { get; set; }

    /// <summary>
    /// Whether this character can work a node now: high enough on its class, and a way into its
    /// zone. Unset, every node is. Ice Crystal went to Yak T'el for its forty-seven spots, on a
    /// character with no aetheryte there and a level short of its nodes, past zones it could reach.
    /// </summary>
    public Func<GatheringTarget, bool>? Workable { get; init; }

    /// <summary>
    /// The character's level on a class, 0 when it is not unlocked. Unset, every level is enough.
    /// Not left to <see cref="Workable"/>'s best-there-is fallback: a node above the gatherer's
    /// level is not shown at all, so a run for one walks its spots finding nothing. Rainbow Cotton
    /// Boll did that, round Twinpools, for a Botanist 49.
    /// </summary>
    public Func<uint, int>? LevelOf { get; init; }

    /// <summary>
    /// Whether a folklore tome is read or a quest done, for the nodes that wait on one — the
    /// game does not show them before. Unset, every one is.
    /// </summary>
    public Func<GatheringUnlock, bool>? Unlocked { get; init; }

    /// <summary>
    /// Why none of these nodes would show to this character, or null when one would: too low for
    /// it (<see cref="GatherReadiness.Shows"/>, four levels short of the node at most), or a tome
    /// or quest it waits on not done.
    /// </summary>
    private string? Locked(IEnumerable<(uint ClassJobId, ushort Level, GatheringUnlock? Unlock)> nodes)
    {
        if (LevelOf is null && Unlocked is null)
            return null;
        var gathered = nodes.Where(n => n.ClassJobId is GatherReadiness.Miner or GatherReadiness.Botanist).ToList();
        if (gathered.Count == 0)
            return null;
        int Have(uint job) => LevelOf?.Invoke(job) ?? int.MaxValue;
        bool LevelOk((uint ClassJobId, ushort Level, GatheringUnlock? Unlock) n) => GatherReadiness.Shows(Have(n.ClassJobId), n.Level);
        bool Done((uint ClassJobId, ushort Level, GatheringUnlock? Unlock) n) => n.Unlock is null || (Unlocked?.Invoke(n.Unlock) ?? true);
        if (gathered.Any(n => LevelOk(n) && Done(n)))
            return null;

        // The node nearest to showing: the fewest things missing, then the lowest level.
        var nearest = gathered.OrderBy(n => (LevelOk(n) ? 0 : 1) + (Done(n) ? 0 : 1)).ThenBy(n => n.Level).First();
        var job = nearest.ClassJobId == GatherReadiness.Miner ? "Miner" : "Botanist";
        var have = Have(nearest.ClassJobId);
        if (!LevelOk(nearest) && have <= 0)
            return $"needs {job}, which is not unlocked on this character";
        var needs = new List<string>();
        if (!LevelOk(nearest))
            needs.Add($"{job} {GatherReadiness.ShowsFrom(nearest.Level)}");
        if (!Done(nearest))
            needs.Add(nearest.Unlock!.Describe());
        var text = $"needs {string.Join(" and ", needs)}";
        if (!LevelOk(nearest))
            text += $"; this character is {job} {have}";
        return text + (needs.Count > 1 ? " — its nodes do not show without both"
            : LevelOk(nearest) ? " — its nodes do not show without it"
            : $" — its level {nearest.Level} nodes do not show below that");
    }

    /// <summary>Every node of the item there is somewhere to send a run to, timed or not.</summary>
    private IEnumerable<(uint ClassJobId, ushort Level, GatheringUnlock? Unlock)> Placed(uint itemId)
        => _source.PointsFor(itemId)
            .Where(p => p.HasZone && _atlas.SpawnsOf(p.NodeId).Count > 0)
            .Select(p => (p.ClassJobId, p.Level, p.Unlock));

    public string? Lock(uint itemId) => Locked(Placed(itemId));

    /// <summary>The node to go for: the best one this character can work, else the best there is — and the run says why not.</summary>
    public GatheringTarget? Choose(uint itemId, uint territoryHint = 0, DateTime? now = null)
        => Choose(GatheringPlan.All(itemId, _source, _atlas, territoryHint, now));

    private GatheringTarget? Choose(IReadOnlyList<GatheringTarget> targets)
    {
        bool Ok(GatheringTarget t) => Workable?.Invoke(t) ?? true;
        return targets.FirstOrDefault(t => Ok(t) && !_noWayIn.Contains(t.TerritoryId))
               ?? targets.FirstOrDefault(Ok)
               ?? targets.FirstOrDefault();
    }

    /// <summary>Zones Ariadne found no way around this session: passed over while another will do.</summary>
    private readonly HashSet<uint> _noWayIn = [];

    /// <summary>The run under way, to start again elsewhere if its zone has no way around.</summary>
    private uint _item, _hint, _zone;
    private int _count, _collectability;

    public bool CanGather(uint itemId, uint territoryHint = 0)
        => Enabled && GatheringPlan.For(itemId, _source, _atlas, territoryHint) is not null;

    public uint? ZoneOf(uint itemId) => Choose(itemId)?.TerritoryId;

    public string Where(uint itemId) => _source.For(itemId)?.Describe() ?? string.Empty;

    public string Timer(uint itemId, DateTime utc) => EorzeaClock.Describe(WindowsShown(itemId), utc);

    public TimeSpan? WaitFor(uint itemId, DateTime utc)
    {
        if (!Enabled) return null;
        var windows = WindowsShown(itemId);
        if (windows.Count == 0) return null;
        return EorzeaClock.UntilGatherable(windows, utc, GatheringPlan.TimedMinLeft);
    }

    /// <summary>
    /// The windows of the item's timed nodes this character would see, and the atlas can place.
    /// Not every window the sheets list: Fire Cluster's level 80 window read as up, the run went for
    /// it, could not start, and dropped the item ("Done — 0 of 4") with its level 50 node up again
    /// in twenty minutes. Empty when the item is not timed-only.
    /// </summary>
    private IReadOnlyList<NodeWindow> WindowsShown(uint itemId)
    {
        if (_source.WindowsFor(itemId).Count == 0)
            return [];
        return _source.PointsFor(itemId)
            .Where(p => p.Timed && p.HasZone && _atlas.SpawnsOf(p.NodeId).Count > 0 && Shows(p.ClassJobId, p.Level, p.Unlock))
            .SelectMany(p => p.Windows)
            .Distinct()
            .ToList();
    }

    public IReadOnlyCollection<uint> TimedNodesUp(uint itemId, DateTime utc)
        => GatheringPlan.All(itemId, _source, _atlas, 0, utc)
            .Where(t => t.Timed && Shows(t.ClassJobId, t.Level, t.Unlock))
            .Select(t => t.NodeId)
            .ToHashSet();

    /// <summary>The node would show to this character: its level, and any tome or quest it waits on.</summary>
    private bool Shows(uint classJobId, ushort level, GatheringUnlock? unlock)
        => classJobId is not (GatherReadiness.Miner or GatherReadiness.Botanist)
           || (GatherReadiness.Shows(LevelOf?.Invoke(classJobId) ?? int.MaxValue, level)
               && (unlock is null || (Unlocked?.Invoke(unlock) ?? true)));

    public string WhyNot(uint itemId, uint territoryHint = 0)
    {
        if (Locked(Placed(itemId)) is { } locked)
            return $"item {itemId} {locked}";
        var points = _source.PointsFor(itemId);
        if (points.Count == 0)
            return $"the sheets name no gathering point for item {itemId}";
        var placed = points.Count(p => p.HasZone);
        var withSpawns = points.Count(p => _atlas.SpawnsOf(p.NodeId).Count > 0);
        return $"item {itemId} has {points.Count} point(s) in the sheets, {placed} placed in a zone " +
               $"(hint {territoryHint}), {withSpawns} with atlas spawns";
    }

    public bool Start(uint itemId, int count, int collectability, uint territoryHint = 0)
    {
        // Checked here as well as in CanGather: a caller that asks directly must not get through
        // either, or "off" is only off for the callers that thought to ask first.
        if (!Enabled)
            return false;

        var targets = GatheringPlan.All(itemId, _source, _atlas, territoryHint, DateTime.UtcNow);
        if (targets.Count == 0)
        {
            _log($"Nothing in the node atlas yields item {itemId}.");
            return false;
        }
        if (Locked(targets.Select(t => (t.ClassJobId, t.Level, t.Unlock))) is { } locked)
        {
            _log($"Not gathering item {itemId}: it {locked}.");
            return false;
        }

        var first = Choose(targets)!;
        var usable = targets.Where(t => t.TerritoryId == first.TerritoryId && t.ClassJobId == first.ClassJobId).ToList();
        _log($"Gathering {count} × {itemId} at {collectability}+ in {Zones.Describe(first.TerritoryId)} — " +
             $"{usable.Count} node(s), {usable.Sum(t => t.Spawns.Count)} stop(s).");
        (_item, _count, _collectability, _hint, _zone) = (itemId, count, collectability, territoryHint, first.TerritoryId);
        _runner.Begin(usable, count, collectability);
        return true;
    }

    public bool StartAt(IReadOnlyList<GatheringTarget> targets, int count)
    {
        if (!Enabled || targets.Count == 0 || count <= 0)
            return false;
        var first = targets[0];
        _log($"Gathering {count} × {first.ItemId} at {targets.Count} named node(s) in {Zones.Describe(first.TerritoryId)}, " +
             $"walking {first.Spawns.Count} spot(s) between them.");
        // No zone to fall back from: the caller's nodes are the only ones there are.
        (_item, _count, _collectability, _hint, _zone) = (first.ItemId, count, 0, first.TerritoryId, 0);
        _runner.Begin(targets, count, 0, raiseChance: true);
        return true;
    }

    public void Tick()
    {
        _runner.Tick();

        // A zone with no way to any spot (a broken mesh) is no reason to stop while the item grows
        // somewhere else this character can go.
        if (_runner.State != GatherRunState.Faulted || !_runner.NoWayInZone || _zone == 0)
            return;
        _noWayIn.Add(_zone);
        _zone = 0;
        var left = _count - _runner.Gathered;
        if (left <= 0 || Choose(_item, _hint, DateTime.UtcNow) is not { } next || _noWayIn.Contains(next.TerritoryId))
            return;   // nowhere else: the fault stands
        _log($"{_runner.FailReason}; trying {Zones.Describe(next.TerritoryId)} instead.");
        Start(_item, left, _collectability, _hint);
    }

    /// <summary>
    /// Anything that is not finished. Written as the inverse on purpose: listing the busy states
    /// meant adding one to the enum and forgetting it here, and a runner reported idle the instant
    /// it began reads to its caller as having given up before it moved.
    /// </summary>
    public bool Busy => _runner.State is not (GatherRunState.Idle or GatherRunState.Done or GatherRunState.Faulted);

    public bool Faulted => _runner.State == GatherRunState.Faulted;

    public bool AtNode => _runner.State is GatherRunState.Opening or GatherRunState.Working or GatherRunState.Closing;

    public TimeSpan? UpFor(uint itemId, DateTime utc)
        => EorzeaClock.Next(WindowsShown(itemId), utc) is { Up: true } now ? now.Change : null;

    public string Status => _runner.State == GatherRunState.Faulted ? _runner.FailReason : _runner.Status;

    public bool DryRun { get => _runner.DryRun; set => _runner.DryRun = value; }

    public bool ProbeOnly { get => _runner.ProbeOnly; set => _runner.ProbeOnly = value; }

    public void Stop() => _runner.Cancel();

    public void RequestStopAfterRun() => _runner.StopAfterNode();
}
