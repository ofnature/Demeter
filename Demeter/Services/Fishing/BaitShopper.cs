using System;
using System.Collections.Generic;
using System.Linq;

namespace Demeter.Services.Fishing;

/// <summary>Who sells an item for gil, and where they stand.</summary>
public interface IBaitShelf
{
    /// <summary>The sheets have been read. Until then nobody is known to sell anything.</summary>
    bool Ready { get; }
    IReadOnlyList<BaitVendor> VendorsFor(uint itemId);
    uint PriceOf(uint itemId);
}

/// <summary>
/// Bait for a fish the bags hold none of: from the gil vendor easiest to get to, or the next one when
/// that one cannot be reached or does not sell it after all (a seasonal seller out of season stands in
/// the sheets all year). Gil under what is to be kept is never spent.
/// </summary>
public sealed class BaitShopper
{
    /// <summary>From this price it is a lure, which outlasts many casts; under it, bait used up one at a time.</summary>
    private const uint LurePrice = 100;
    private const int Lures = 5, FewestBait = 20;

    private static readonly TimeSpan ShelfWait = TimeSpan.FromSeconds(30);

    /// <summary>The gather list asks about every fish every frame; who can be reached is worked out this often.</summary>
    private static readonly TimeSpan Recheck = TimeSpan.FromSeconds(30);

    private readonly IBaitShopWorld _world;
    private readonly BaitBuyer _buyer;
    private readonly IBaitShelf _shelf;
    private readonly Func<BaitVendor, int?> _trouble;
    private readonly Func<uint, int> _held;
    private readonly Func<uint, string> _nameOf;
    private readonly Dictionary<uint, (DateTime At, List<BaitVendor> Vendors)> _reachable = new();

    private readonly Queue<uint> _wanted = new();
    private Queue<BaitVendor>? _vendors;
    private int _fish;
    private DateTime _began;

    /// <param name="trouble">How much trouble a vendor is to get to, less being better; null when out of reach.</param>
    /// <param name="held">How many of an item the fisher can use (Cosmic bait is not in the bags).</param>
    public BaitShopper(IBaitShopWorld world, BaitBuyer buyer, IBaitShelf shelf, Func<BaitVendor, int?> trouble,
        Func<uint, int> held, Func<uint, string> nameOf)
    {
        _world = world;
        _buyer = buyer;
        _shelf = shelf;
        _trouble = trouble;
        _held = held;
        _nameOf = nameOf;
    }

    /// <summary>Bait may be bought at all.</summary>
    public Func<bool> Allowed { get; init; } = () => true;

    /// <summary>Gil never spent on bait.</summary>
    public Func<int> KeepGil { get; init; } = () => 0;

    public bool Busy { get; private set; }

    /// <summary>What it is doing; once over, why it stopped short. Empty when everything was bought.</summary>
    public string Status { get; private set; } = string.Empty;

    /// <summary>Why a bait can neither be used from the bags nor bought; null when it can.</summary>
    public string? WhyNot(uint bait) => _held(bait) > 0 ? null : WhyNotBuy(bait);

    private string? WhyNotBuy(uint bait)
    {
        var none = $"no {_nameOf(bait)} in the bags";
        if (!Allowed())
            return $"{none}, and buying bait is switched off";
        if (!_shelf.Ready)
            return null; // seconds after loading: Begin waits for it
        if (_shelf.VendorsFor(bait).Count == 0)
            return $"{none}, and no merchant sells it for gil";
        if (Reachable(bait).Count == 0)
            return $"{none}, and no merchant who sells it can be reached";
        var price = _shelf.PriceOf(bait);
        return _world.Gil - KeepGil() < price
            ? $"{none}, and {price:N0} gil for one would leave less than the {KeepGil():N0} to keep"
            : null;
    }

    /// <summary>The baits to buy before catching a number of fish: too few held, and more to be had.</summary>
    public IReadOnlyList<uint> ShortOf(IEnumerable<uint> baits, int fish)
        => baits.Where(b => _held(b) < (_shelf.PriceOf(b) >= LurePrice ? 1 : Math.Min(fish, BaitBuyer.MaxLot)) && WhyNotBuy(b) is null).ToList();

    public void Begin(IEnumerable<uint> baits, int fish)
    {
        _wanted.Clear();
        foreach (var bait in baits)
            _wanted.Enqueue(bait);
        _vendors = null;
        _fish = fish;
        _began = _world.UtcNow;
        Status = "Looking for a bait merchant";
        Busy = _wanted.Count > 0;
    }

    public void Tick()
    {
        if (!Busy)
            return;
        if (!_shelf.Ready)
        {
            if (_world.UtcNow - _began > ShelfWait)
                End("the merchants' stock could not be read");
            return;
        }
        var bait = _wanted.Peek();
        if (_vendors is null)
        {
            _vendors = new Queue<BaitVendor>(Reachable(bait));
            if (WhyNotBuy(bait) is { } why)
                End(why);
            else
                Visit(bait);
            return;
        }

        var state = _buyer.Tick();
        Status = _buyer.Status;
        if (_buyer.Busy)
            return;
        if (state == BaitBuyerState.Done)
        {
            _wanted.Dequeue();
            _vendors = null;
            if (_wanted.Count == 0)
                End(string.Empty);
        }
        else if (_buyer.Interrupted || _vendors.Count == 0)
            End($"no {_nameOf(bait)} bought: {_buyer.Status}");
        else
            Visit(bait);
    }

    public void Cancel()
    {
        if (_buyer.Busy)
            _buyer.Cancel();
        Busy = false;
        Status = string.Empty;
    }

    private void Visit(uint bait)
    {
        var stock = _shelf.PriceOf(bait) >= LurePrice ? Lures : Math.Clamp(_fish * 3, FewestBait, BaitBuyer.MaxLot);
        _buyer.Begin(bait, stock, _vendors!.Dequeue(), KeepGil());
        Status = _buyer.Status;
    }

    private void End(string why)
    {
        Busy = false;
        Status = why;
    }

    /// <summary>The vendors of a bait that can be got to, the least trouble first.</summary>
    private List<BaitVendor> Reachable(uint bait)
    {
        if (_reachable.TryGetValue(bait, out var known) && _world.UtcNow - known.At < Recheck)
            return known.Vendors;
        var vendors = _shelf.VendorsFor(bait)
            .Select(v => (Vendor: v, Trouble: _trouble(v)))
            .Where(v => v.Trouble is not null)
            .OrderBy(v => v.Trouble)
            .Select(v => v.Vendor)
            .ToList();
        _reachable[bait] = (_world.UtcNow, vendors);
        return vendors;
    }
}
