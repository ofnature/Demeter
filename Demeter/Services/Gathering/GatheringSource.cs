using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Demeter.Services.Gathering;

/// <summary>Where a gathered or fished item comes from.</summary>
/// <param name="Job">Miner, Botanist or Fisher — whichever class works this node.</param>
/// <param name="Level">The node's gathering level.</param>
/// <param name="Place">The named spot, e.g. "Yak T'el"; empty when the sheets do not say.</param>
public sealed record GatheringOrigin(string Job, int Level, string Place, string Zone)
{
    public string Describe()
    {
        var where = (Place.Length, Zone.Length) switch
        {
            (> 0, > 0) when !Place.Equals(Zone, StringComparison.OrdinalIgnoreCase) => $"{Place}, {Zone}",
            (> 0, _) => Place,
            (_, > 0) => Zone,
            _ => "an unlisted node",
        };
        return $"{where} — {Job} Lv {Level}";
    }
}

/// <summary>
/// What a node waits on before the game shows it at all: a folklore tome read (the legendary
/// nodes), or a quest done (the rarefied collectables wait on "Inscrutable Tastes", the
/// Oddly Specific and Connoisseur's items on their own quests). From <c>GatheringSubCategory</c>.
/// </summary>
/// <param name="FolkloreClass">The class whose tome it is — Miner, Botanist or Fisher. Zero for a quest.</param>
/// <param name="FolkloreIndex">
/// The tome's bit in that class's read-tomes array in <c>PlayerState</c>: the sub-category's
/// <c>Quest</c> column, which holds 0–11 for a tome rather than a quest. Not the <c>Division</c>
/// that <c>IsFolkloreBookUnlocked</c> takes: the Northern tomes share one across all three
/// classes, and the Heavensward to Shadowbringers fishing tomes have none.
/// </param>
/// <param name="QuestId">The quest's row, zero for a tome.</param>
/// <param name="Name">The tome's or the quest's name.</param>
public sealed record GatheringUnlock(uint FolkloreClass, uint FolkloreIndex, uint QuestId, string Name)
{
    public bool IsFolklore => FolkloreClass != 0;

    public string Describe() => IsFolklore ? $"the {Name} read" : $"the quest \"{Name}\" done";

    /// <summary>
    /// The tome or quest a sub-category waits on. One with a tome item is folklore; otherwise a
    /// quest row (0x10000 and up) is one to have done. Null for one that waits on nothing.
    /// </summary>
    public static GatheringUnlock? Of(GatheringSubCategory? sub)
    {
        try
        {
            if (sub is not { } s)
                return null;
            if (s.Item.RowId != 0 && s.ClassJob.RowId != 0)
                return new GatheringUnlock(s.ClassJob.RowId, s.Quest.RowId, 0, s.Item.ValueNullable?.Name.ExtractText() ?? s.FolkloreBook.ExtractText());
            if (s.Quest.RowId >= 0x10000)
                return new GatheringUnlock(0, 0, s.Quest.RowId, s.Quest.ValueNullable?.Name.ExtractText() ?? $"quest {s.Quest.RowId}");
        }
        catch
        {
            // a sheet we cannot read is not grounds for locking anything
        }
        return null;
    }
}

/// <summary>One gathering point: what to walk to, in which zone, as which class.</summary>
/// <param name="NodeId">The <c>GatheringPoint</c> row — also the object's data id.</param>
/// <param name="TerritoryId">Zero or one both mean the sheet does not say.</param>
/// <param name="GatheringType">0–1 Miner, 2–3 Botanist, 4–5 Fisher.</param>
public sealed record GatheringPointRef(uint NodeId, uint TerritoryId, uint GatheringType, ushort Level)
{
    /// <summary>
    /// The node is only there in a window — unspoiled (a rare-pop table) or ephemeral (a clock
    /// window). <c>GatheringPointTransient</c> says which, keyed by the point's own row id.
    /// Odysseus cannot wait for a window, so these are no use to it and are dropped from a plan
    /// rather than walked to and found missing.
    /// </summary>
    public bool Timed { get; init; }

    /// <summary>When a timed point is up, in Eorzea time. Empty for a point that is always there.</summary>
    public IReadOnlyList<Gathering.NodeWindow> Windows { get; init; } = [];

    /// <summary>The sheet leaves a placeholder row behind for points it does not place.</summary>
    public bool HasZone => TerritoryId > 1;

    /// <summary>A folklore tome or quest the node waits on, or null for one anyone can see.</summary>
    public GatheringUnlock? Unlock { get; init; }

    public uint ClassJobId => GatheringType switch { 0 or 1 => 16u, 2 or 3 => 17u, _ => 18u };
}

/// <summary>Looks up where a gathered item is found.</summary>
public interface IGatheringSource
{
    /// <summary>Null when nothing in the sheets gathers this item.</summary>
    GatheringOrigin? For(uint itemId);

    /// <summary>
    /// Every <c>GatheringPointBase</c> that yields this item — usually two, a Miner's and a
    /// Botanist's. Empty when nothing gathers it. This is the key the imported node paths are
    /// stored under, so it is what turns "where is it" into "where do I stand".
    /// </summary>
    IReadOnlyList<uint> BasesFor(uint itemId);

    /// <summary>
    /// Every gathering point that yields this item, with the zone and class each needs. The node id
    /// doubles as the object's data id, which is how the atlas is keyed and how a node is
    /// interacted with.
    /// </summary>
    IReadOnlyList<GatheringPointRef> PointsFor(uint itemId);

    /// <summary>
    /// A hidden item (<c>GatheringItem.IsHidden</c>): its node shows the row only some of the time,
    /// and Luck of the Mountaineer or Pioneer reveals it. Mythrite Ore at Gorgagne Holding is one.
    /// </summary>
    bool IsHidden(uint itemId) => false;

    /// <summary>
    /// When an item that only grows on timed nodes can be gathered, in Eorzea time. Empty when an
    /// always-there node yields it too — then there is nothing to wait for.
    ///
    /// <para>
    /// Only points the sheet places count. A placeholder row keeps windows of its own, and a list
    /// that took those for the node being up went for it, found nowhere to go and skipped the item.
    /// </para>
    /// </summary>
    IReadOnlyList<Gathering.NodeWindow> WindowsFor(uint itemId)
    {
        var points = PointsFor(itemId).Where(p => p.HasZone).ToList();
        if (points.Any(p => !p.Timed))
            return [];
        return points.SelectMany(p => p.Windows).Distinct().ToList();
    }
}

/// <summary>
/// Gathering nodes, read from <c>GatheringItem</c> → <c>GatheringPointBase</c> → <c>GatheringPoint</c>.
///
/// <para>
/// This tells you where to go; it does not go there — <see cref="GatheringPlan"/> joins it to the node
/// atlas and <see cref="GatherRunner"/> goes. (Copied from Odysseus, which still describes deliveries
/// with it.)
/// </para>
///
/// <para>
/// Node coordinates are deliberately not used. <c>ExportedGatheringPoint</c> gives an X and a Z but
/// no height, and walking to a guessed height is how you end up swimming under a cliff. The node
/// atlas (GatherBuddy's recorded spawns, with heights) is where positions come from.
/// </para>
/// </summary>
public sealed class GatheringSource : IGatheringSource
{
    /// <summary>
    /// Whether a gathering point only exists in a window. Two kinds, both in
    /// <c>GatheringPointTransient</c> and both keyed by the point's own row: a rare-pop time table
    /// (unspoiled and legendary nodes, 195 of them) or an ephemeral clock window (177). Odysseus
    /// has no way to wait for either, so a plan that included one would send a run to an empty
    /// patch of ground and blame the navigation.
    /// </summary>
    private bool IsTimed(uint pointRowId)
    {
        try
        {
            if (_data.GetExcelSheet<GatheringPointTransient>().GetRowOrDefault(pointRowId) is not { } transient)
                return false;
            return transient.GatheringRarePopTimeTable.RowId != 0 || transient.EphemeralStartTime != NoWindow;
        }
        catch
        {
            return false; // a sheet we cannot read is not grounds for calling a node timed
        }
    }

    /// <summary>
    /// The windows of a timed point, read the way <see cref="IsTimed"/> tells them apart: a rare-pop
    /// table's start times and durations, or an ephemeral point's start and end. All HHMM.
    /// </summary>
    private IReadOnlyList<Gathering.NodeWindow> WindowsOf(uint pointRowId)
    {
        try
        {
            if (_data.GetExcelSheet<GatheringPointTransient>().GetRowOrDefault(pointRowId) is not { } transient)
                return [];
            var windows = new List<Gathering.NodeWindow>();
            if (transient.GatheringRarePopTimeTable.ValueNullable is { } table)
                for (var i = 0; i < table.StartTime.Count && i < table.Duration.Count; i++)
                    if (table.Duration[i] != 0)
                        windows.Add(new Gathering.NodeWindow(
                            Gathering.NodeWindow.FromHhmm(table.StartTime[i]), Gathering.NodeWindow.FromHhmm(table.Duration[i])));
            if (transient.EphemeralStartTime != NoWindow)
            {
                var start = Gathering.NodeWindow.FromHhmm(transient.EphemeralStartTime);
                var end = Gathering.NodeWindow.FromHhmm(transient.EphemeralEndTime);
                windows.Add(new Gathering.NodeWindow(start, (end - start + 1440) % 1440));
            }
            return windows;
        }
        catch
        {
            return [];
        }
    }

    /// <summary>The tome or quest the point waits on.</summary>
    private static GatheringUnlock? UnlockOf(GatheringPoint point)
    {
        try { return GatheringUnlock.Of(point.GatheringSubCategory.ValueNullable); }
        catch { return null; }
    }

    /// <summary>What <c>EphemeralStartTime</c> holds when there is no window at all.</summary>
    private const ushort NoWindow = 65535;

    /// <summary>GatheringType 0–1 are Miner's, 2–3 Botanist's, 4–5 Fisher's.</summary>
    private static string JobOf(uint gatheringType) => gatheringType switch
    {
        0 or 1 => "Miner",
        2 or 3 => "Botanist",
        _ => "Fisher",
    };

    private readonly IDataManager _data;
    private readonly Action<string>? _log;
    private readonly Dictionary<uint, GatheringOrigin?> _cache = new();

    public GatheringSource(IDataManager data, Action<string>? log = null)
    {
        _data = data;
        _log = log;
    }

    public GatheringOrigin? For(uint itemId)
    {
        if (_cache.TryGetValue(itemId, out var cached)) return cached;

        GatheringOrigin? origin = null;
        try
        {
            // Which GatheringItem row is this item?
            var gatheringItem = _data.GetExcelSheet<GatheringItem>()
                .FirstOrDefault(g => g.Item.RowId == itemId);
            if (gatheringItem.RowId != 0 || gatheringItem.Item.RowId == itemId)
                origin = FromGatheringItem(gatheringItem.RowId);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Gathering lookup for item {itemId} failed: {ex.Message}");
        }

        _cache[itemId] = origin;
        return origin;
    }

    private readonly Dictionary<uint, IReadOnlyList<uint>> _basesCache = new();

    public IReadOnlyList<uint> BasesFor(uint itemId)
    {
        if (_basesCache.TryGetValue(itemId, out var cached)) return cached;

        var bases = new List<uint>();
        try
        {
            var gatheringItem = _data.GetExcelSheet<GatheringItem>()
                .FirstOrDefault(g => g.Item.RowId == itemId);
            if (gatheringItem.RowId != 0 || gatheringItem.Item.RowId == itemId)
                foreach (var b in _data.GetExcelSheet<GatheringPointBase>())
                    foreach (var slot in b.Item)
                        if (slot.RowId == gatheringItem.RowId)
                        {
                            bases.Add(b.RowId);
                            break;
                        }
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Gathering points for item {itemId} could not be read: {ex.Message}");
        }

        _basesCache[itemId] = bases;
        return bases;
    }

    private readonly Dictionary<uint, IReadOnlyList<GatheringPointRef>> _pointsCache = new();

    public IReadOnlyList<GatheringPointRef> PointsFor(uint itemId)
    {
        if (_pointsCache.TryGetValue(itemId, out var cached)) return cached;

        var points = new List<GatheringPointRef>();
        try
        {
            var bases = BasesFor(itemId).ToHashSet();
            if (bases.Count > 0)
                foreach (var p in _data.GetExcelSheet<GatheringPoint>())
                {
                    if (!bases.Contains(p.GatheringPointBase.RowId)) continue;
                    var b = p.GatheringPointBase.ValueNullable;
                    points.Add(new GatheringPointRef(
                        p.RowId, p.TerritoryType.RowId, b?.GatheringType.RowId ?? 99, (ushort)(b?.GatheringLevel ?? 0))
                        { Timed = IsTimed(p.RowId), Windows = WindowsOf(p.RowId), Unlock = UnlockOf(p) });
                }

            // Quest-hidden items are not in the base's item slots at all — GatheringItemPoint is
            // the sheet that hangs them off their nodes. The Qitari opener's gather is one.
            var gatheringItem = _data.GetExcelSheet<GatheringItem>()
                .FirstOrDefault(g => g.Item.RowId == itemId);
            if (gatheringItem.RowId != 0 || gatheringItem.Item.RowId == itemId)
            {
                var seen = points.Select(x => x.NodeId).ToHashSet();
                var linked = new List<GatheringPoint>();
                foreach (var rows in _data.GetSubrowExcelSheet<Lumina.Excel.Sheets.GatheringItemPoint>())
                {
                    if (rows.RowId != gatheringItem.RowId) continue;
                    foreach (var sub in rows)
                        if (sub.GatheringPoint.ValueNullable is { } point)
                            linked.Add(point);
                }

                // A Luck-hidden item names one point of its node group, never all of them (77 of
                // 77 such links), and it shows at every point of the group: Mythrite Ore names
                // 31316 alone of Gorgagne Holding's six. Taking only that one point sent a run to
                // one spot that is away half the time and gave up there.
                if (gatheringItem.IsHidden && linked.Count > 0)
                {
                    var groups = linked.Select(p => p.GatheringPointBase.RowId).ToHashSet();
                    linked.AddRange(_data.GetExcelSheet<GatheringPoint>().Where(p => groups.Contains(p.GatheringPointBase.RowId)));
                }

                foreach (var point in linked)
                {
                    if (!seen.Add(point.RowId)) continue;
                    var b = point.GatheringPointBase.ValueNullable;
                    points.Add(new GatheringPointRef(
                        point.RowId, point.TerritoryType.RowId, b?.GatheringType.RowId ?? 99, (ushort)(b?.GatheringLevel ?? 0))
                        { Timed = IsTimed(point.RowId), Windows = WindowsOf(point.RowId), Unlock = UnlockOf(point) });
                }
            }
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Gathering points for item {itemId} could not be read: {ex.Message}");
        }

        _pointsCache[itemId] = points;
        return points;
    }

    private readonly Dictionary<uint, bool> _hiddenCache = new();

    public bool IsHidden(uint itemId)
    {
        if (_hiddenCache.TryGetValue(itemId, out var cached)) return cached;

        var hidden = false;
        try
        {
            hidden = _data.GetExcelSheet<GatheringItem>().Any(g => g.Item.RowId == itemId && g.IsHidden);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Whether item {itemId} is hidden could not be read: {ex.Message}");
        }

        _hiddenCache[itemId] = hidden;
        return hidden;
    }

    private GatheringOrigin? FromGatheringItem(uint gatheringItemId)
    {
        foreach (var b in _data.GetExcelSheet<GatheringPointBase>())
        {
            var found = false;
            foreach (var slot in b.Item)
            {
                if (slot.RowId != gatheringItemId) continue;
                found = true;
                break;
            }
            if (!found) continue;

            // Any point on this base will do — they are the same node in different instances.
            var point = _data.GetExcelSheet<GatheringPoint>()
                .FirstOrDefault(p => p.GatheringPointBase.RowId == b.RowId);
            if (point.RowId == 0)
                continue; // no point row for this base: nothing to place, try the next base
            var place = point.PlaceName.ValueNullable?.Name.ExtractText() ?? string.Empty;
            var zone = point.TerritoryType.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText() ?? string.Empty;

            // Whether the node is timed is not said here — that lives in GatheringPointTransient —
            // and it is not worth chasing while nothing walks to the node anyway.
            return new GatheringOrigin(JobOf(b.GatheringType.RowId), b.GatheringLevel, place, zone);
        }
        return null;
    }
}
