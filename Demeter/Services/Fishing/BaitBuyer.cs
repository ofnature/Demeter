using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Demeter.Services.Travel;

namespace Demeter.Services.Fishing;

/// <summary>One line of an open shop: its place in the list, the item, and its price in gil.</summary>
public readonly record struct ShopEntry(int Index, uint ItemId, uint Price);

/// <summary>What buying from an NPC needs of the game.</summary>
public interface IBaitShopWorld
{
    DateTime UtcNow { get; }
    int ItemCount(uint itemId);
    int Gil { get; }

    /// <summary>Talk to the nearest NPC with this base id (<c>InteractWithObject</c>). False when none is in reach.</summary>
    bool Talk(uint npcId);

    /// <summary>The entries of the menu on screen (SelectIconString or SelectString); null when none is.</summary>
    IReadOnlyList<string>? Menu { get; }
    void PickMenu(int index);

    /// <summary>What the open shop (the "Shop" window, Purchase tab) sells; null when it is not open.</summary>
    IReadOnlyList<ShopEntry>? Shop { get; }
    void Buy(int index, int quantity);
    void CloseShop();

    /// <summary>A yes/no confirmation is on screen.</summary>
    bool YesNoOpen { get; }
    void Yes();
    void Log(string message);
}

/// <summary>An NPC that sells bait: who, where, and the menu entry that opens the shop.</summary>
public sealed record BaitVendor(uint NpcId, string Name, uint TerritoryId, Vector3 Position, uint ShopId);

public enum BaitBuyerState { Idle, Travelling, Talking, Buying, Closing, Done, Faulted }

/// <summary>
/// Buy an item from a vendor until the bag holds a number of it: walk there, talk, pick the shop
/// from the NPC's menu (by the shop's own name, so in any client language), buy in lots of at most
/// <see cref="MaxLot"/>, confirm when the game asks, close the shop. Gil decides how many: never
/// more than it pays for.
/// </summary>
public sealed class BaitBuyer
{
    /// <summary>
    /// The merchant &amp; mender beside the ocean fishing NPC in Limsa Lominsa Lower Decks: GilShop
    /// 263015 "Purchase Items" (Ragworm, Krill, Plump Worm, the Versatile Lure). The position is the
    /// zone layout's (<c>planevent.lgb</c>); the Level sheet does not place this NPC.
    /// </summary>
    public static readonly BaitVendor LimsaDocks = new(1005422, "the merchant & mender at the Limsa Lominsa docks", 129,
        new Vector3(-397.63f, 3.10f, 81.01f), 263015);

    /// <summary>The most the Shop window takes in one purchase.</summary>
    public const int MaxLot = 99;

    private const float TalkReach = 3f;
    private static readonly TimeSpan TalkWait = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan TalkRetry = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LotWait = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(0.8);

    private readonly IBaitShopWorld _world;
    private readonly ITravel _travel;
    private readonly Func<uint, string> _shopName;
    private readonly Func<uint, string> _nameOf;
    private readonly Func<uint, uint> _priceOf;

    private BaitVendor _vendor = LimsaDocks;
    private uint _item;
    private int _want;
    private int _keep;
    private DateTime _phaseStart;
    private DateTime _lastPress;
    private (int Held, DateTime At)? _lot;

    /// <param name="shopName">A GilShop's name as the client shows it — the menu entry to pick.</param>
    /// <param name="priceOf">An item's price at a vendor (<c>Item.PriceMid</c>), to know before going how many the gil pays for.</param>
    public BaitBuyer(IBaitShopWorld world, ITravel travel, Func<uint, string> shopName, Func<uint, string> nameOf, Func<uint, uint> priceOf)
    {
        _priceOf = priceOf;
        _world = world;
        _travel = travel;
        _shopName = shopName;
        _nameOf = nameOf;
    }

    public BaitBuyerState State { get; private set; } = BaitBuyerState.Idle;
    public string Status { get; private set; } = string.Empty;
    public bool Busy => State is BaitBuyerState.Travelling or BaitBuyerState.Talking or BaitBuyerState.Buying or BaitBuyerState.Closing;

    /// <summary>It stopped because the player took over (or a plugin went missing): not the vendor's fault.</summary>
    public bool Interrupted { get; private set; }

    /// <summary>Buy until the bag holds <paramref name="want"/> of the item, or as many as the gil over <paramref name="keepGil"/> pays for.</summary>
    public void Begin(uint itemId, int want, BaitVendor? vendor = null, int keepGil = 0)
    {
        _keep = keepGil;
        Interrupted = false;
        var price = _priceOf(itemId);
        _vendor = vendor ?? LimsaDocks;
        _item = itemId;
        _lot = null;
        var held = _world.ItemCount(itemId);
        var need = want - held;
        if (need <= 0)
        {
            Finish($"{held} {Name(itemId)} already held");
            return;
        }
        var affordable = price == 0 ? need : Math.Min(need, (_world.Gil - _keep) / (int)price);
        if (affordable <= 0)
        {
            Fault($"{Name(itemId)} costs {price} gil, and {_world.Gil} gil is held{(_keep > 0 ? $", {_keep} of it to keep" : string.Empty)}");
            return;
        }
        _want = held + affordable;
        _world.Log($"Buying {affordable} {Name(itemId)} from {_vendor.Name}" + (affordable < need ? $" — all the gil {(_keep > 0 ? $"over the {_keep} to keep " : string.Empty)}pays for, of {need} wanted." : "."));
        Status = $"Going to {_vendor.Name}";
        _travel.Begin(_vendor.TerritoryId, _vendor.Position, fly: false, land: true, stopDistance: TalkReach);
        Enter(BaitBuyerState.Travelling);
    }

    public void Cancel()
    {
        if (!Busy)
            return;
        _travel.Cancel();
        if (_world.Shop is not null)
            _world.CloseShop();
        Fault("stopped");
    }

    public BaitBuyerState Tick()
    {
        var now = _world.UtcNow;
        switch (State)
        {
            case BaitBuyerState.Travelling:
                switch (_travel.Tick())
                {
                    case TravelStatus.Done:
                        Enter(BaitBuyerState.Talking);
                        break;
                    case TravelStatus.Failed:
                        Interrupted = _travel.Failure == TravelFailure.Interrupted;
                        Fault($"could not get to {_vendor.Name} — {_travel.FailReason}");
                        break;
                }
                break;
            case BaitBuyerState.Talking: TickTalking(now); break;
            case BaitBuyerState.Buying: TickBuying(now); break;
            case BaitBuyerState.Closing: TickClosing(now); break;
        }
        return State;
    }

    private void TickTalking(DateTime now)
    {
        if (_world.Shop is not null)
        {
            Enter(BaitBuyerState.Buying);
            return;
        }
        if (now - _phaseStart > TalkWait)
        {
            Fault($"{_vendor.Name}'s shop did not open");
            return;
        }
        if (now - _lastPress < Gap)
            return;
        if (_world.Menu is { } menu)
        {
            var shop = _shopName(_vendor.ShopId);
            var index = menu.ToList().FindIndex(e => e.Trim().Equals(shop, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                Fault($"{_vendor.Name}'s menu has no \"{shop}\" ({string.Join(" / ", menu)})");
                return;
            }
            _lastPress = now;
            _world.PickMenu(index);
            return;
        }
        if (_lastPress == default || now - _lastPress > TalkRetry)
        {
            _lastPress = now;
            Status = $"Talking to {_vendor.Name}";
            if (!_world.Talk(_vendor.NpcId))
                _world.Log($"{_vendor.Name} is not in reach yet.");
        }
    }

    private void TickBuying(DateTime now)
    {
        if (now - _lastPress < Gap)
            return;
        if (_world.YesNoOpen)
        {
            _lastPress = now;
            _world.Yes();
            return;
        }
        var held = _world.ItemCount(_item);
        if (_lot is { } lot)
        {
            if (held > lot.Held)
                _lot = null;
            else if (now - lot.At > LotWait)
            {
                Close(fault: $"the shop did not sell {Name(_item)} (held {held})");
                return;
            }
            else
                return;
        }
        if (held >= _want)
        {
            Close(fault: null);
            return;
        }
        if (_world.Shop is not { } shop)
        {
            Fault("the shop closed before the buying was done");
            return;
        }
        if (shop.Count == 0 && now - _phaseStart < TalkRetry)
            return; // the list fills a moment after the window opens
        if (!shop.Any(e => e.ItemId == _item))
        {
            Close(fault: $"{_vendor.Name} does not sell {Name(_item)}");
            return;
        }
        var entry = shop.First(e => e.ItemId == _item);
        var quantity = Math.Min(MaxLot, _want - held);
        if (entry.Price > 0)
            quantity = Math.Min(quantity, (_world.Gil - _keep) / (int)entry.Price);
        if (quantity <= 0)
        {
            Close(fault: held > 0 ? null : $"no gil left for {Name(_item)}");
            return;
        }
        Status = $"Buying {quantity} {Name(_item)}";
        _lastPress = now;
        _lot = (held, now);
        _world.Buy(entry.Index, quantity);
    }

    private string? _closeFault;

    private void Close(string? fault)
    {
        _closeFault = fault;
        Enter(BaitBuyerState.Closing);
    }

    private void TickClosing(DateTime now)
    {
        if (_world.Shop is null && _world.Menu is null && !_world.YesNoOpen)
        {
            if (_closeFault is { } fault)
                Fault(fault);
            else
                Finish($"{_world.ItemCount(_item)} {Name(_item)} held");
            return;
        }
        if (now - _phaseStart > CloseWait)
        {
            Fault("the shop would not close");
            return;
        }
        if (now - _lastPress < Gap)
            return;
        _lastPress = now;
        _world.CloseShop();
    }

    private void Enter(BaitBuyerState state)
    {
        State = state;
        _phaseStart = _world.UtcNow;
        _lastPress = default;
    }

    private void Finish(string why)
    {
        Status = $"Bought: {why}.";
        State = BaitBuyerState.Done;
        _world.Log(Status);
    }

    private void Fault(string reason)
    {
        Status = reason;
        State = BaitBuyerState.Faulted;
        _world.Log($"Buying stopped: {reason}");
    }

    private string Name(uint id) => _nameOf(id);
}
