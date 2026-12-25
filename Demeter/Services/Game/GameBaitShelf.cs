using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Demeter.Services.Fishing;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel.Sheets;

namespace Demeter.Services.Game;

/// <summary>
/// The gil vendors of every bait: the shops from <c>GilShopItem</c>, who runs them from <c>ENpcBase</c>,
/// where they stand from the <c>Level</c> sheet and the zones' <c>planevent.lgb</c> (Odysseus's way).
/// Read once, in the background: about a second. Never <c>planner.lgb</c> or <c>bg.lgb</c> — Lumina's
/// parser runs away with memory on some of those.
/// </summary>
public sealed class GameBaitShelf : IBaitShelf
{
    /// <summary>Level.Type of an NPC's placement, and the event handler kind that is a gil shop.</summary>
    private const byte NpcLevel = 8;
    private const uint ShopHandler = 4;

    /// <summary>TerritoryIntendedUse: a city, and open country. Housing and duties are not gone shopping in.</summary>
    public const uint City = 0, OpenWorld = 1;

    private readonly IDataManager _data;
    private readonly Func<uint, bool> _questDone;
    private volatile Dictionary<uint, List<(BaitVendor Vendor, uint[] Quests)>>? _vendors;

    /// <param name="questDone">Some shops, and some items in a shop, are only sold from once a quest is done.</param>
    public GameBaitShelf(IDataManager data, IEnumerable<uint> baits, Func<uint, bool> questDone, Action<string> warn)
    {
        _data = data;
        _questDone = questDone;
        var wanted = baits.ToHashSet();
        Task.Run(() =>
        {
            var vendors = new Dictionary<uint, List<(BaitVendor, uint[])>>();
            try
            {
                Read(wanted, vendors);
            }
            catch (Exception ex)
            {
                warn($"Reading who sells bait failed: {ex.GetType().Name}: {ex.Message}");
            }
            _vendors = vendors;
        });
    }

    public bool Ready => _vendors is not null;
    public IReadOnlyList<BaitVendor> VendorsFor(uint itemId) 
        => _vendors?.GetValueOrDefault(itemId)?.Where(v => v.Quests.All(_questDone)).Select(v => v.Vendor).ToList() ?? [];
    public uint PriceOf(uint itemId) => _data.GetExcelSheet<Item>().GetRowOrDefault(itemId)?.PriceMid ?? 0;

    private void Read(HashSet<uint> baits, Dictionary<uint, List<(BaitVendor, uint[])>> vendors)
    {
        var shopQuests = _data.GetExcelSheet<GilShop>();
        var sells = new Dictionary<uint, List<(uint Bait, uint[] Quests)>>(); // by shop
        foreach (var shop in _data.GetSubrowExcelSheet<GilShopItem>())
            foreach (var entry in shop)
                if (baits.Contains(entry.Item.RowId))
                    (sells.TryGetValue(shop.RowId, out var stock) ? stock : sells[shop.RowId] = []).Add((entry.Item.RowId,
                        [.. entry.QuestRequired.Select(q => q.RowId).Append(shopQuests.GetRowOrDefault(shop.RowId)?.Quest.RowId ?? 0).Where(q => q != 0)]));

        var shopsOf = new Dictionary<uint, List<uint>>(); // by NPC
        foreach (var npc in _data.GetExcelSheet<ENpcBase>())
        {
            var shops = npc.ENpcData.Select(h => h.RowId).Where(h => h >> 16 == ShopHandler && sells.ContainsKey(h)).ToList();
            if (shops.Count > 0)
                shopsOf[npc.RowId] = shops;
        }

        var names = _data.GetExcelSheet<ENpcResident>();
        foreach (var (npc, (territory, position)) in Places(shopsOf.ContainsKey))
            foreach (var shop in shopsOf[npc])
                foreach (var (bait, quests) in sells[shop])
                    (vendors.TryGetValue(bait, out var list) ? list : vendors[bait] = [])
                        .Add((new BaitVendor(npc, names.GetRowOrDefault(npc)?.Singular.ExtractText() ?? $"NPC {npc}", territory, position, shop), quests));
    }

    private Dictionary<uint, (uint Territory, Vector3 Position)> Places(Func<uint, bool> wanted)
    {
        var found = new Dictionary<uint, (uint, Vector3)>();
        var zones = _data.GetExcelSheet<TerritoryType>().Where(t => t.TerritoryIntendedUse.RowId is City or OpenWorld).ToDictionary(t => t.RowId);
        foreach (var level in _data.GetExcelSheet<Level>())
            if (level.Type == NpcLevel && wanted(level.Object.RowId) && zones.ContainsKey(level.Territory.RowId))
                found.TryAdd(level.Object.RowId, (level.Territory.RowId, new Vector3(level.X, level.Y, level.Z)));

        foreach (var zone in zones.Values)
        {
            var bg = zone.Bg.ExtractText();
            var cut = bg.IndexOf("/level/", StringComparison.Ordinal);
            if (cut < 0 || _data.GetFile<LgbFile>($"bg/{bg[..cut]}/level/planevent.lgb") is not { } layout)
                continue;
            foreach (var layer in layout.Layers)
                foreach (var placed in layer.InstanceObjects)
                    if (placed.AssetType == LayerEntryType.EventNPC && placed.Object is LayerCommon.ENPCInstanceObject npc
                        && wanted(npc.ParentData.ParentData.BaseId))
                    {
                        var at = placed.Transform.Translation;
                        found.TryAdd(npc.ParentData.ParentData.BaseId, (zone.RowId, new Vector3(at.X, at.Y, at.Z)));
                    }
        }
        return found;
    }
}
