using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Demeter.Services.Gathering;

/// <summary>What <c>Demeter.Item.GetStatusJson</c> answers. camelCase, extend-only.</summary>
public sealed class ItemStatusDto
{
    public bool Busy { get; set; }
    public bool Faulted { get; set; }
    public bool AtNode { get; set; }
    public string Status { get; set; } = string.Empty;
}

/// <summary>A point in the world, as <see cref="ItemStartAtDto"/> carries it.</summary>
public sealed class SpotDto
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
}

/// <summary>
/// What <c>Demeter.Item.StartAt</c> takes: an item gathered from nodes the caller names, walking
/// spots the caller names. camelCase, extend-only.
/// </summary>
public sealed class ItemStartAtDto
{
    public uint ItemId { get; set; }
    public int Count { get; set; }
    public uint ClassJobId { get; set; }
    public uint TerritoryId { get; set; }

    /// <summary>The nodes' data ids — GatheringPoint rows — any of which may be worked.</summary>
    public List<uint> NodeIds { get; set; } = [];

    /// <summary>Where to walk when none of them is in sight. At least one.</summary>
    public List<SpotDto> Spots { get; set; } = [];
}

/// <summary>What <c>Demeter.Item.DescribeJson</c> answers: where an item is gathered and when. camelCase, extend-only.</summary>
public sealed class ItemDescriptionDto
{
    /// <summary>The zone the gatherer would go to; null when it cannot place the item.</summary>
    public uint? ZoneId { get; set; }

    /// <summary>"Yak T'el — Miner Lv 90", for people. Empty when the sheets do not say.</summary>
    public string Where { get; set; } = string.Empty;

    /// <summary>"up · 4:12 left" or "in 12:34" for a timed-only item; empty otherwise.</summary>
    public string Timer { get; set; } = string.Empty;

    /// <summary>Timed-only: seconds until it can be gathered (0 = now). Null when not timed-only.</summary>
    public double? WaitSeconds { get; set; }

    /// <summary>Timed-only and up now: seconds it stays up. Null otherwise.</summary>
    public double? UpForSeconds { get; set; }
}

/// <summary>
/// One item gathered for another plugin — the gate Odysseus's quest Gather steps and custom
/// deliveries use, where the gather lists' gate is Hephaestus's.
///
/// <para>
/// The caller drives nothing: Demeter ticks the gatherer itself while a request of this kind is
/// in hand, and the caller polls <see cref="StatusJson"/>. The request is refused while a gather
/// list runs, and the list gates refuse while one of these is in hand — two masters for one
/// character is the one thing this must never allow.
/// </para>
/// </summary>
public sealed class ItemGateway
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private readonly IOwnGatherer _gatherer;
    private readonly Func<bool> _enabled;
    private readonly Func<bool> _listsRunning;
    private readonly Action<string> _log;

    public ItemGateway(IOwnGatherer gatherer, Func<bool> enabled, Func<bool> listsRunning, Action<string> log)
    {
        _gatherer = gatherer;
        _enabled = enabled;
        _listsRunning = listsRunning;
        _log = log;
    }

    /// <summary>A request of ours is in hand: Demeter ticks the gatherer for it.</summary>
    public bool IsRunning { get; private set; }

    public bool CanGather(uint itemId, uint territoryHint)
        => _enabled() && _gatherer.CanGather(itemId, territoryHint);

    public string WhyNot(uint itemId, uint territoryHint)
        => !_enabled() ? "Demeter is switched off" : _gatherer.WhyNot(itemId, territoryHint);

    public string DescribeJson(uint itemId, DateTime utc)
    {
        try
        {
            return JsonSerializer.Serialize(new ItemDescriptionDto
            {
                ZoneId = _gatherer.ZoneOf(itemId),
                Where = _gatherer.Where(itemId),
                Timer = _gatherer.Timer(itemId, utc),
                WaitSeconds = _gatherer.WaitFor(itemId, utc)?.TotalSeconds,
                UpForSeconds = _gatherer.UpFor(itemId, utc)?.TotalSeconds,
            }, Json);
        }
        catch
        {
            return "{}";
        }
    }

    /// <summary>True means the gatherer began, and <c>Demeter.IsBusy</c> already reads true.</summary>
    public bool Start(uint itemId, int count, int collectability, uint territoryHint)
    {
        if (!_enabled())
        {
            _log($"Asked to gather item {itemId}, but Demeter is switched off — refused.");
            return false;
        }
        if (_listsRunning() || (_gatherer.Busy && !IsRunning))
        {
            _log($"Asked to gather item {itemId} while a gather list is running — refused.");
            return false;
        }
        if (count <= 0)
        {
            _log($"Asked to gather {count} of item {itemId} — nothing to do.");
            return false;
        }
        if (IsRunning)
            _gatherer.Stop();   // a new ask from the same caller replaces the old one
        IsRunning = _gatherer.Start(itemId, count, collectability, territoryHint);
        return IsRunning;
    }

    /// <summary>
    /// <see cref="ItemStartAtDto"/> as JSON. For a caller that knows the nodes better than the atlas
    /// does — Odysseus's gathering leves, whose nodes only stand while the leve is under way.
    /// </summary>
    public bool StartAt(string json)
    {
        ItemStartAtDto? ask;
        try
        {
            ask = JsonSerializer.Deserialize<ItemStartAtDto>(json, Json);
        }
        catch (JsonException ex)
        {
            _log($"Asked to gather at named nodes with a request that does not read: {ex.Message}");
            return false;
        }
        if (ask is null || ask.ItemId == 0 || ask.NodeIds.Count == 0 || ask.Spots.Count == 0 || ask.ClassJobId == 0 || ask.TerritoryId == 0)
        {
            _log("Asked to gather at named nodes without an item, a node, a spot, a class or a zone — refused.");
            return false;
        }
        if (!_enabled())
        {
            _log($"Asked to gather item {ask.ItemId} at named nodes, but Demeter is switched off — refused.");
            return false;
        }
        if (_listsRunning() || (_gatherer.Busy && !IsRunning))
        {
            _log($"Asked to gather item {ask.ItemId} at named nodes while a gather list is running — refused.");
            return false;
        }
        if (ask.Count <= 0)
        {
            _log($"Asked to gather {ask.Count} of item {ask.ItemId} — nothing to do.");
            return false;
        }

        var spots = ask.Spots.Select(s => new Vector3(s.X, s.Y, s.Z)).ToList();
        // The spots are the walk between the nodes, not each node's own: given once, the circuit
        // visits each spot once rather than once a node.
        var targets = ask.NodeIds.Distinct()
            .Select((node, i) => new GatheringTarget(ask.ItemId, node, ask.TerritoryId, ask.ClassJobId, 0, i == 0 ? spots : []))
            .ToList();
        if (IsRunning)
            _gatherer.Stop();
        IsRunning = _gatherer.StartAt(targets, ask.Count);
        return IsRunning;
    }

    public void Stop()
    {
        if (!IsRunning)
            return;
        _gatherer.Stop();
    }

    /// <summary>
    /// Finish the node or cast in hand, then stop; <see cref="IsRunning"/> falls once the character
    /// is free. False when no request is in hand. A new <see cref="Start"/> clears it.
    /// </summary>
    public bool RequestStopAfterRun()
    {
        if (!IsRunning)
            return false;
        _gatherer.RequestStopAfterRun();
        return true;
    }

    /// <summary>Every frame. Drives the gatherer while ours, and lets go once it has finished (closing included).</summary>
    public void Tick()
    {
        if (!IsRunning)
            return;
        _gatherer.Tick();
        if (!_gatherer.Busy)
            IsRunning = false;
    }

    public string StatusJson()
    {
        try
        {
            return JsonSerializer.Serialize(new ItemStatusDto
            {
                Busy = IsRunning && _gatherer.Busy,
                Faulted = _gatherer.Faulted,
                AtNode = _gatherer.AtNode,
                Status = _gatherer.Status,
            }, Json);
        }
        catch
        {
            return "{}";
        }
    }
}
