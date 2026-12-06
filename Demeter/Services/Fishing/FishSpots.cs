using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using Demeter.Services.Gathering;
using Lumina.Excel.Sheets;

namespace Demeter.Services.Fishing;

/// <summary>A fishing hole, from the <c>FishingSpot</c> sheet.</summary>
/// <param name="X">Map position, sheet units (the sheet carries no height).</param>
public sealed record FishingHole(uint Id, string Name, uint TerritoryId, string ZoneName, int X, int Z, int Radius, int Level);

/// <summary>Where a fish is caught and what the weather does there — <see cref="FishSpots"/> in the game, a fake in tests.</summary>
public interface IFishPlaces
{
    IReadOnlyList<FishingHole> HolesFor(uint fishItemId);
    IReadOnlyList<(uint Weather, int Cumulative)> RatesFor(uint territoryId);
    string ItemName(uint id);

    /// <summary>The folklore tome the fish waits on (<c>FishParameter.GatheringSubCategory</c>), or null.</summary>
    GatheringUnlock? FolkloreOf(uint fishItemId) => null;
}

/// <summary>
/// The game's side of fishing data: which holes hold a fish (<c>FishingSpot.Item</c>), and each
/// zone's weather chances (<c>TerritoryType.WeatherRate</c> → <c>WeatherRate</c>, made cumulative).
/// Read once; ocean voyages and spearfishing have sheets of their own and are not here.
/// </summary>
public sealed class FishSpots : IFishPlaces
{
    private readonly Dictionary<uint, List<FishingHole>> _holesByFish = new();
    private readonly Dictionary<uint, List<uint>> _fishByHole = new();
    private readonly List<FishingHole> _holes = [];
    private readonly Dictionary<uint, IReadOnlyList<(uint Weather, int Cumulative)>> _ratesByTerritory = new();
    private readonly Dictionary<uint, string> _weatherNames = new();
    private readonly Dictionary<uint, string> _itemNames = new();
    private readonly Dictionary<uint, GatheringUnlock> _tomes = new();

    public FishSpots(IDataManager data, Action<string>? log = null)
    {
        try
        {
            foreach (var w in data.GetExcelSheet<Weather>())
                _weatherNames[w.RowId] = w.Name.ExtractText();

            var territories = data.GetExcelSheet<TerritoryType>();
            var rates = data.GetExcelSheet<WeatherRate>();
            foreach (var spot in data.GetExcelSheet<FishingSpot>())
            {
                var territory = spot.TerritoryType.RowId;
                if (territory == 0)
                    continue;
                var hole = new FishingHole(spot.RowId, spot.PlaceName.ValueNullable?.Name.ExtractText() ?? $"spot {spot.RowId}",
                    territory, territories.GetRowOrDefault(territory)?.PlaceName.ValueNullable?.Name.ExtractText() ?? $"territory {territory}",
                    spot.X, spot.Z, spot.Radius, spot.GatheringLevel);
                var fish = new List<uint>();
                foreach (var item in spot.Item)
                    if (item.RowId != 0)
                    {
                        (_holesByFish.TryGetValue(item.RowId, out var l) ? l : _holesByFish[item.RowId] = []).Add(hole);
                        fish.Add(item.RowId);
                    }
                if (fish.Count > 0)
                {
                    _holes.Add(hole);
                    _fishByHole[hole.Id] = fish;
                }

                if (!_ratesByTerritory.ContainsKey(territory)
                    && territories.GetRowOrDefault(territory) is { } t && rates.GetRowOrDefault(t.WeatherRate.RowId) is { } r)
                {
                    var chances = new List<(uint, int)>();
                    for (var i = 0; i < r.Weather.Count; i++)
                        chances.Add((r.Weather[i].RowId, r.Rate[i]));
                    _ratesByTerritory[territory] = WeatherForecast.Cumulative(chances);
                }
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"Reading the fishing spots failed ({ex.GetType().Name}: {ex.Message}).");
        }

        // The big fish of each region bite only once its tome is read: 296 of them.
        try
        {
            foreach (var p in data.GetExcelSheet<FishParameter>())
                if (p.Item.RowId != 0 && GatheringUnlock.Of(p.GatheringSubCategory.ValueNullable) is { IsFolklore: true } tome)
                    _tomes[p.Item.RowId] = tome;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Reading the fishing folklore failed ({ex.GetType().Name}: {ex.Message}).");
        }

        _items = data;
    }

    private readonly IDataManager _items;

    public IReadOnlyList<FishingHole> HolesFor(uint fishItemId) => _holesByFish.GetValueOrDefault(fishItemId) ?? [];

    public GatheringUnlock? FolkloreOf(uint fishItemId) => _tomes.GetValueOrDefault(fishItemId);

    /// <summary>Every hole that holds a fish.</summary>
    public IReadOnlyList<FishingHole> Holes => _holes;

    /// <summary>The fish a hole holds (<c>FishingSpot.Item</c>).</summary>
    public IReadOnlyList<uint> FishAt(uint holeId) => _fishByHole.GetValueOrDefault(holeId) ?? [];

    public IReadOnlyList<(uint Weather, int Cumulative)> RatesFor(uint territoryId)
        => _ratesByTerritory.GetValueOrDefault(territoryId) ?? [];

    public string WeatherName(uint id) => _weatherNames.GetValueOrDefault(id) is { Length: > 0 } n ? n : $"weather {id}";

    public string ItemName(uint id)
    {
        if (_itemNames.TryGetValue(id, out var cached))
            return cached;
        var name = _items.GetExcelSheet<Item>().GetRowOrDefault(id)?.Name.ExtractText().Trim();
        return _itemNames[id] = string.IsNullOrEmpty(name) ? $"item {id}" : name;
    }
}
