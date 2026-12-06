using System;
using System.Collections.Generic;
using System.Linq;
using Demeter.Services.Travel;

namespace Demeter.Services.Fishing;

/// <summary>One stack of an item in the player's bags.</summary>
public readonly record struct BagStack(int Container, int Slot, uint ItemId, int Quantity);

/// <summary>What selling to a vendor needs of the game, beyond talking to it and opening its shop.</summary>
public interface IFishSellWorld : IBaitShopWorld
{
    /// <summary>Every stack of an item in the bags, live.</summary>
    IReadOnlyList<BagStack> Stacks(uint itemId);

    /// <summary>Split a quantity off a stack into a new one. False when it was refused.</summary>
    bool Split(BagStack stack, int quantity);

    /// <summary>Ask for a stack's item menu. False when it could not be asked for yet (the inventory is opening).</summary>
    bool OpenMenu(BagStack stack);

    /// <summary>Click "Sell" on the open item menu (by its text, any language).</summary>
    SaddleClick ClickSell();
}

public enum FishSellerState { Idle, Travelling, Talking, Selling, Closing, Done, Faulted }

/// <summary>
/// Sells the sell list to a vendor: walk there, talk, open its shop, then each fish through the item
/// menu's Sell, the way Odysseus's reward seller does it (the user's own code).
/// <list type="bullet">
/// <item>Only what is on the sell list, never more of a fish than the list holds or the bag holds;
/// a stack larger than that is split first and only the split-off part is sold.</item>
/// <item>A sale counts, and comes off the list, only when the bag count drops.</item>
/// <item>Never past the gil cap: 300,000 on a free trial (Charon's figure), else 999,999,999.</item>
/// <item>Fish set aside for desynthesis (a spectral current's) are left on the list, unsold.</item>
/// <item>A fish the vendor will not take is given up on for this visit; the rest still sell.</item>
/// </list>
/// </summary>
public sealed class FishSeller
{
    public const int FreeTrialGilCap = 300_000, GilCap = 999_999_999;

    private enum Step { Pick, Split, Open, Click, Verify }

    private const float TalkReach = 3f;
    private static readonly TimeSpan TalkWait = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan TalkRetry = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan StepWait = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(400);

    private readonly IFishSellWorld _world;
    private readonly ITravel _travel;
    private readonly Func<uint, string> _shopName;
    private readonly Func<uint, string> _nameOf;
    private readonly Func<uint, uint> _priceOf;
    private readonly Func<uint, bool> _forDesynth;
    private readonly Func<bool> _freeTrial;

    private Dictionary<uint, int> _list = new();
    private Action _save = () => { };
    private BaitVendor _vendor = BaitBuyer.LimsaDocks;
    private readonly HashSet<uint> _refused = [];
    private readonly Dictionary<uint, int> _sold = new();
    private long _gilMade;
    private Step _step;
    private DateTime _phaseStart;
    private DateTime _stepStart;
    private DateTime _lastPress;
    private uint _item;
    private int _want;
    private int _heldBefore;
    private BagStack _stack;
    private string? _closeFault;
    private string _closeNote = string.Empty;

    /// <param name="shopName">A GilShop's name as the client shows it — the menu entry that opens the shop.</param>
    /// <param name="priceOf">What a vendor pays for one (<c>Item.PriceLow</c>); 0 is not sellable.</param>
    /// <param name="forDesynth">Fish kept back for desynthesis rather than sold.</param>
    public FishSeller(IFishSellWorld world, ITravel travel, Func<uint, string> shopName, Func<uint, string> nameOf,
        Func<uint, uint> priceOf, Func<uint, bool> forDesynth, Func<bool> freeTrial)
    {
        _world = world;
        _travel = travel;
        _shopName = shopName;
        _nameOf = nameOf;
        _priceOf = priceOf;
        _forDesynth = forDesynth;
        _freeTrial = freeTrial;
    }

    public FishSellerState State { get; private set; } = FishSellerState.Idle;
    public string Status { get; private set; } = string.Empty;
    public bool Busy => State is FishSellerState.Travelling or FishSellerState.Talking or FishSellerState.Selling or FishSellerState.Closing;

    /// <summary>Sold this visit, by fish.</summary>
    public IReadOnlyDictionary<uint, int> Sold => _sold;

    private int Cap => _freeTrial() ? FreeTrialGilCap : GilCap;

    /// <summary>Sell what the list holds. The list is the caller's, drawn down as sales land; <paramref name="save"/> keeps it.</summary>
    public void Begin(Dictionary<uint, int> list, Action save, BaitVendor? vendor = null)
    {
        _list = list;
        _save = save;
        _vendor = vendor ?? BaitBuyer.LimsaDocks;
        _refused.Clear();
        _sold.Clear();
        _gilMade = 0;
        _closeFault = null;
        _closeNote = string.Empty;

        // The list never claims more than the bag holds: fish eaten, traded or sold by hand come off it.
        var changed = false;
        foreach (var (item, count) in _list.ToList())
        {
            var held = _world.ItemCount(item);
            if (held <= 0 || count <= 0)
            {
                _list.Remove(item);
                changed = true;
            }
            else if (count > held)
            {
                _list[item] = held;
                changed = true;
            }
        }
        if (changed)
            _save();

        var toSell = _list.Keys.Where(Sellable).ToList();
        if (toSell.Count == 0)
        {
            Finish("nothing on the sell list to sell" + DesynthNote());
            return;
        }
        if (Cap - _world.Gil < toSell.Min(_priceOf))
        {
            Finish($"at the gil cap ({Cap:N0}) — nothing sold" + DesynthNote());
            return;
        }
        _world.Log($"Selling {toSell.Sum(i => _list[i])} fish from the sell list at {_vendor.Name}.");
        Status = $"Going to {_vendor.Name}";
        _travel.Begin(_vendor.TerritoryId, _vendor.Position, fly: false, land: true, stopDistance: TalkReach);
        Enter(FishSellerState.Travelling);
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

    public FishSellerState Tick()
    {
        var now = _world.UtcNow;
        switch (State)
        {
            case FishSellerState.Travelling:
                switch (_travel.Tick())
                {
                    case TravelStatus.Done:
                        Enter(FishSellerState.Talking);
                        break;
                    case TravelStatus.Failed:
                        Fault($"could not get to {_vendor.Name} — {_travel.FailReason}");
                        break;
                }
                break;
            case FishSellerState.Talking: TickTalking(now); break;
            case FishSellerState.Selling: TickSelling(now); break;
            case FishSellerState.Closing: TickClosing(now); break;
        }
        return State;
    }

    private bool Sellable(uint item) => !_forDesynth(item) && _priceOf(item) > 0;

    private void TickTalking(DateTime now)
    {
        if (_world.Shop is not null)
        {
            Enter(FishSellerState.Selling);
            _step = Step.Pick;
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

    private void TickSelling(DateTime now)
    {
        if (_world.Shop is null)
        {
            Fault("the shop closed before the selling was done");
            return;
        }
        if (now - _lastPress < Gap)
            return;
        if (_world.YesNoOpen)
        {
            _lastPress = now;
            _world.Yes();
            return;
        }
        if (_step != Step.Pick && now - _stepStart > StepWait)
        {
            GiveUp(_step == Step.Verify ? "the vendor did not take it" : $"no answer at the {_step.ToString().ToLowerInvariant()} step");
            return;
        }

        switch (_step)
        {
            case Step.Pick:
                Pick(now);
                break;
            case Step.Split:
                // A landed split shows as a stack of exactly what was asked for.
                if (_world.Stacks(_item).FirstOrDefault(s => s.Quantity == _want) is { Quantity: > 0 } split)
                {
                    _stack = split;
                    Next(Step.Open, now);
                }
                break;
            case Step.Open:
                _lastPress = now;
                if (_world.OpenMenu(_stack))
                    Next(Step.Click, now);
                break;
            case Step.Click:
                _lastPress = now;
                switch (_world.ClickSell())
                {
                    case SaddleClick.Clicked:
                        Next(Step.Verify, now);
                        break;
                    case SaddleClick.Missing:
                        GiveUp("its menu has no Sell");
                        break;
                }
                break;
            case Step.Verify:
                var held = _world.ItemCount(_item);
                if (held >= _heldBefore)
                    break;
                var sold = _heldBefore - held;
                var left = _list.GetValueOrDefault(_item) - sold;
                if (left > 0)
                    _list[_item] = left;
                else
                    _list.Remove(_item);
                _save();
                _sold[_item] = _sold.GetValueOrDefault(_item) + sold;
                _gilMade += (long)sold * _priceOf(_item);
                Next(Step.Pick, now);
                break;
        }
    }

    /// <summary>The next fish to sell, as many as are owed and the gil cap allows; split first when no stack is that small.</summary>
    private void Pick(DateTime now)
    {
        var headroom = (long)Cap - _world.Gil;
        foreach (var item in _list.Keys.Where(i => Sellable(i) && !_refused.Contains(i)).OrderBy(i => i).ToList())
        {
            var held = _world.ItemCount(item);
            var owed = Math.Min(_list[item], held);
            if (owed <= 0)
            {
                _list.Remove(item);
                _save();
                continue;
            }
            var price = _priceOf(item);
            var fits = (int)Math.Min(owed, headroom / price);
            if (fits <= 0)
            {
                Close(fault: null, note: $"; the gil cap ({Cap:N0}) is reached");
                return;
            }
            var stacks = _world.Stacks(item);
            if (stacks.Count == 0)
                continue;

            _item = item;
            _heldBefore = held;
            Status = $"Selling {_nameOf(item)}";
            if (stacks.Where(s => s.Quantity <= fits).OrderByDescending(s => s.Quantity).FirstOrDefault() is { Quantity: > 0 } whole)
            {
                _stack = whole;
                _want = whole.Quantity;
                Next(Step.Open, now);
                return;
            }
            _want = fits;
            _stack = stacks.OrderBy(s => s.Quantity).First();
            _lastPress = now;
            if (!_world.Split(_stack, _want))
            {
                GiveUp("the split was refused (bags full?)");
                return;
            }
            Next(Step.Split, now);
            return;
        }
        Close(fault: null, note: string.Empty);
    }

    private void Next(Step step, DateTime now)
    {
        _step = step;
        _stepStart = now;
    }

    /// <summary>Leave this fish for this visit; it stays on the list.</summary>
    private void GiveUp(string why)
    {
        _refused.Add(_item);
        _world.Log($"{_nameOf(_item)} left unsold — {why}.");
        Next(Step.Pick, _world.UtcNow);
    }

    private void Close(string? fault, string note)
    {
        _closeFault = fault;
        _closeNote = note;
        Enter(FishSellerState.Closing);
    }

    private void TickClosing(DateTime now)
    {
        if (_world.Shop is null && _world.Menu is null && !_world.YesNoOpen)
        {
            if (_closeFault is { } fault)
                Fault(fault);
            else
                Finish((_sold.Count == 0 ? "nothing sold" : $"sold {_sold.Values.Sum()} fish for {_gilMade:N0} gil") + _closeNote
                       + (_refused.Count > 0 ? $"; {_refused.Count} kinds the vendor would not take" : string.Empty) + DesynthNote());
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

    private string DesynthNote()
    {
        var kept = _list.Where(l => _forDesynth(l.Key)).Sum(l => l.Value);
        return kept > 0 ? $"; {kept} spectral-current fish kept for desynthesis" : string.Empty;
    }

    private void Enter(FishSellerState state)
    {
        State = state;
        _phaseStart = _world.UtcNow;
        _lastPress = default;
    }

    private void Finish(string why)
    {
        Status = char.ToUpperInvariant(why[0]) + why[1..] + ".";
        State = FishSellerState.Done;
        _world.Log($"Selling: {why}.");
    }

    private void Fault(string reason)
    {
        Status = reason;
        State = FishSellerState.Faulted;
        _world.Log($"Selling stopped: {reason}");
    }
}
