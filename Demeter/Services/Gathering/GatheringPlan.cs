using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Demeter.Services.Gathering;

namespace Demeter.Services.Gathering;

/// <summary>Where to go, as what, to gather one item.</summary>
/// <param name="Spawns">Every spot the node appears at, in the order they should be tried.</param>
/// <param name="Timed">An unspoiled or ephemeral node: one node, up only in its window, gone once worked.</param>
/// <param name="Unlock">A folklore tome or quest the node waits on before it shows.</param>
/// <param name="Hidden">
/// A hidden item: the node only sometimes shows its row, and Luck of the Mountaineer or Pioneer
/// brings it out when it does not.
/// </param>
public sealed record GatheringTarget(
    uint ItemId, uint NodeId, uint TerritoryId, uint ClassJobId, ushort Level, IReadOnlyList<Vector3> Spawns, bool Timed = false,
    GatheringUnlock? Unlock = null, bool Hidden = false);

/// <summary>
/// Turns "I need this item" into "stand here, as this class".
///
/// <para>
/// Pure, so the choice can be pinned by tests: the sheets say which points yield the item and where
/// they are, the atlas says the spots each one spawns at, and this picks between them. Preference is
/// the node with the most spawn points among those we can actually reach — more spots means longer
/// before the run has to walk somewhere else — and a point the sheets cannot place is no use however
/// many spots it has.
/// </para>
/// </summary>
public static class GatheringPlan
{
    public static GatheringTarget? For(uint itemId, IGatheringSource source, NodeAtlas atlas, uint territoryHint = 0)
        => All(itemId, source, atlas, territoryHint).FirstOrDefault();

    /// <summary>Every workable node for the item, best first. More than one matters when the first is unreachable.</summary>
    /// <param name="territoryHint">
    /// Where the caller already knows the item is gathered — a quest step's own zone. The sheet
    /// leaves quest-hidden points unplaced (the Qitari opener's three all read territory 0), and
    /// with a hint those still become targets; without one they are dropped as before.
    /// </param>
    /// <summary>Time a timed node must have left in its window to be worth going to.</summary>
    public static readonly System.TimeSpan TimedMinLeft = System.TimeSpan.FromSeconds(60);

    /// <param name="now">
    /// When given, a timed point (unspoiled, ephemeral) is included while its window is up with
    /// <see cref="TimedMinLeft"/> to go. Without it they are left out, as they always were — a
    /// caller that cannot wait for a window must not be sent to one.
    /// </param>
    public static IReadOnlyList<GatheringTarget> All(uint itemId, IGatheringSource source, NodeAtlas atlas, uint territoryHint = 0, System.DateTime? now = null)
    {
        var targets = new List<GatheringTarget>();
        var hidden = source.IsHidden(itemId);
        foreach (var point in source.PointsFor(itemId))
        {
            var territory = point.HasZone ? point.TerritoryId : territoryHint;
            if (territory <= 1)
                continue; // the sheet leaves a placeholder behind; there is nowhere to send anyone
            if (point.Timed && (now is not { } at || EorzeaClock.UntilGatherable(point.Windows, at, TimedMinLeft) != System.TimeSpan.Zero))
                continue; // unspoiled or ephemeral: there is nothing there outside its window
            var spawns = atlas.SpawnsOf(point.NodeId);
            if (spawns.Count == 0)
                continue;
            targets.Add(new GatheringTarget(itemId, point.NodeId, territory, point.ClassJobId, point.Level, spawns, point.Timed, point.Unlock, hidden));
        }

        return targets
            .OrderByDescending(t => t.Spawns.Count)
            .ThenBy(t => t.NodeId)
            .ToList();
    }
}
