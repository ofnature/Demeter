using System.Numerics;
using Demeter.Services.Fishing;
using Demeter.Services.Gathering;
using Demeter.Services.Travel;

namespace Demeter.Tests;

/// <summary>Bait bought before a fish is gone for, and again when it runs out: the fisher, a pond, and merchants.</summary>
public class BaitShopperTests
{
    private const uint Coral = 4776, Pill = 2587, Lure = 29717, Predator = 4869, Moth = 2586;
    private const uint Gil = 1;

    private static readonly FishingHole Hole = new(1, "Test Pool", 134, "Middle La Noscea", 0, 0, 100, 10);
    private static readonly BaitVendor Near = new(10, "Near", 129, new Vector3(1, 0, 0), 100);
    private static readonly BaitVendor Far = new(20, "Far", 131, new Vector3(2, 0, 0), 100);

    private sealed class Shelf : IBaitShelf
    {
        public bool Ready { get; set; } = true;
        public Dictionary<uint, List<BaitVendor>> Sellers { get; } = new() { [Pill] = [Far, Near], [Moth] = [Near] };
        public Dictionary<uint, uint> Prices { get; } = new() { [Pill] = 2, [Moth] = 1, [Lure] = 300 };
        public IReadOnlyList<BaitVendor> VendorsFor(uint itemId) => Ready ? Sellers.GetValueOrDefault(itemId) ?? [] : [];
        public uint PriceOf(uint itemId) => Prices.GetValueOrDefault(itemId);
    }

    private sealed class Places : IFishPlaces
    {
        public IReadOnlyList<FishingHole> HolesFor(uint fishItemId) => [Hole];
        public IReadOnlyList<(uint Weather, int Cumulative)> RatesFor(uint territoryId) => [(1u, 100)];
        public string ItemName(uint id) => id switch { Coral => "White Coral", Pill => "Pill Bug", _ => $"item {id}" };
    }

    /// <summary>A walk that cannot reach some places, or is taken over by the player.</summary>
    private sealed class Legs : ITravel
    {
        private uint _to;
        public HashSet<uint> Blocked { get; } = [];
        public TravelFailure Failure { get; set; } = TravelFailure.Point;
        public List<uint> Trips { get; } = [];
        public TravelStatus Status { get; private set; }
        public string FailReason => "no way there";
        public void Begin(uint territoryId, Vector3 to, bool fly, bool land, float stopDistance = Traveller.PointStop, bool teleport = true) => Trips.Add(_to = territoryId);
        public TravelStatus Tick() => Status = Blocked.Contains(_to) ? TravelStatus.Failed : TravelStatus.Done;
        public void Cancel() { }
    }

    private readonly FishingRunTests.Pond _pond = new() { CurrentBait = 9999 };
    private readonly BaitBuyerTests.Merchant _merchant;
    private readonly Shelf _shelf = new();
    private readonly Legs _legs = new();
    private readonly HashSet<uint> _outOfReach = [];
    private readonly FishGatherer _fisher;
    private readonly FishInfo _coral = new() { Id = Coral, Name = "White Coral", Bite = "Weak", Path = [Pill] };
    private bool _allowed = true;
    private int _keep;

    public BaitShopperTests()
    {
        _pond.Bag[Gil] = 1000;
        _merchant = new BaitBuyerTests.Merchant(_pond.Bag) { Clock = () => _pond.UtcNow };
        _merchant.Stock.Clear();
        _merchant.Stock.AddRange([new ShopEntry(0, Pill, 2), new ShopEntry(1, Moth, 1), new ShopEntry(2, Lure, 300)]);
        _pond.Tugs[Coral] = Tug.Light;
        _pond.Tugs[Predator] = Tug.Light;
        var fish = new FishCatalog([_coral, new FishInfo { Id = Predator, Name = "small", Bite = "Weak", Path = [Moth] }]);
        var holes = new FishingHoles([new HoleRecords { Id = Hole.Id, Stands = [new StandPoint { X = 1, Uses = 5 }] }]);
        var places = new Places();
        var run = new FishingRun(_pond, new HoleApproach(_pond, new BaitBuyerTests.Walk(), () => { }), fish, holes, _ => true, places.RatesFor, places.ItemName);
        var memory = new HoleMemory();
        _fisher = new FishGatherer(fish, places, holes, run, _ => memory, _ => 100, _ => true, () => _pond.UtcNow)
        {
            Shopper = new BaitShopper(_merchant, new BaitBuyer(_merchant, _legs, _ => "Purchase Items", places.ItemName, _shelf.PriceOf), _shelf,
                v => _outOfReach.Contains(v.NpcId) ? null : v == Near ? 0 : 1, _pond.ItemCount, places.ItemName)
            {
                Allowed = () => _allowed,
                KeepGil = () => _keep,
            },
        };
    }

    private void Run(Func<bool>? until = null)
    {
        for (var i = 0; i < 4000 && _fisher.Busy && until?.Invoke() != true; i++)
        {
            _fisher.Tick();
            _pond.Advance(0.5);
        }
    }

    private void Bites(int count, uint bait = Pill, uint fish = Coral)
        => _pond.Script[bait] = new(Enumerable.Repeat((fish, 5.0), count));

    [Fact]
    public void With_no_bait_it_is_bought_from_the_easiest_merchant_put_on_and_the_fish_caught()
    {
        Bites(3);
        Assert.True(_fisher.CanGather(Coral));
        Assert.True(_fisher.Start(Coral, 2, 0));
        Assert.True(_fisher.Busy);
        Assert.False(_fisher.AtNode);
        Run();

        Assert.False(_fisher.Faulted, _fisher.Status);
        Assert.Equal([Near.TerritoryId], _legs.Trips);
        Assert.Equal([20], _merchant.Lots);
        Assert.Equal(2, _pond.Bag[Coral]);
        Assert.Equal(Pill, _pond.CurrentBait);
        Assert.DoesNotContain(_pond.Logged, m => m.Contains("reeling in to cast"));   // on before the test cast
    }

    [Fact]
    public void Enough_bait_held_is_fished_with_and_too_little_is_made_up()
    {
        Bites(3);
        _pond.Bag[Pill] = 2;
        Assert.True(_fisher.Start(Coral, 2, 0));
        Run();
        Assert.Empty(_legs.Trips);

        Bites(9);
        _pond.Bag[Pill] = 2;
        Assert.True(_fisher.Start(Coral, 9, 0));
        Run();
        Assert.Equal([25], _merchant.Lots);                      // up to three for each fish
        Assert.Equal(11, _pond.Bag[Coral]);
    }

    [Fact]
    public void A_merchant_who_cannot_be_reached_or_does_not_sell_it_gives_way_to_the_next()
    {
        _legs.Blocked.Add(Near.TerritoryId);
        Bites(1);
        Assert.True(_fisher.Start(Coral, 1, 0));
        Run();
        Assert.Equal([Near.TerritoryId, Far.TerritoryId], _legs.Trips);
        Assert.Equal(1, _pond.Bag[Coral]);
    }

    [Fact]
    public void With_every_merchant_tried_or_the_player_taking_over_it_gives_up_and_says_why()
    {
        _legs.Blocked.UnionWith([Near.TerritoryId, Far.TerritoryId]);
        Assert.True(_fisher.Start(Coral, 1, 0));
        Run();
        Assert.True(_fisher.Faulted);
        Assert.False(_fisher.Busy);
        Assert.Contains("no Pill Bug bought: could not get to Far", _fisher.Status);

        _legs.Trips.Clear();
        _legs.Failure = TravelFailure.Interrupted;
        Assert.True(_fisher.Start(Coral, 1, 0));
        Run();
        Assert.True(_fisher.Faulted);
        Assert.Equal([Near.TerritoryId], _legs.Trips);           // the next merchant is not walked to over the player
    }

    [Fact]
    public void A_fish_whose_bait_cannot_be_had_is_refused_with_the_reason()
    {
        void Refused(string why)
        {
            Assert.False(_fisher.CanGather(Coral));
            Assert.Equal($"White Coral is caught with Pill Bug: no Pill Bug in the bags{why}", _fisher.WhyNot(Coral));
            Assert.False(_fisher.Start(Coral, 1, 0));
            _pond.UtcNow = _pond.UtcNow.AddMinutes(1);           // who can be reached is looked at again
        }

        _allowed = false;
        Refused(", and buying bait is switched off");
        _allowed = true;
        _keep = 999;
        Refused(", and 2 gil for one would leave less than the 999 to keep");
        _keep = 0;
        _outOfReach.UnionWith([Near.NpcId, Far.NpcId]);
        Refused(", and no merchant who sells it can be reached");
        _shelf.Sellers.Clear();
        Refused(", and no merchant sells it for gil");

        _pond.Bag[Pill] = 1;                                     // held: nothing to buy
        Assert.True(_fisher.CanGather(Coral));
    }

    [Fact]
    public void Gil_to_keep_is_never_spent()
    {
        _keep = 990;
        Bites(1);
        Assert.True(_fisher.Start(Coral, 1, 0));
        Run();
        Assert.Equal([5], _merchant.Lots);
        Assert.Equal(990, _pond.Bag[Gil]);
        Assert.Equal(1, _pond.Bag[Coral]);
    }

    [Fact]
    public void Bait_that_runs_out_is_bought_again_with_the_rod_away_and_only_the_rest_caught()
    {
        Bites(12);
        _pond.Bag[Pill] = 4;
        Assert.True(_fisher.Start(Coral, 4, 0));
        Run(() => _pond.Bag.GetValueOrDefault(Coral) == 1);
        _pond.Bag[Pill] = 0;                                     // the rest got away with it
        FishState? shopping = null;
        Run(() => { if (_legs.Trips.Count == 1) shopping ??= _pond.State; return false; });

        Assert.Equal(FishState.None, shopping);
        Assert.False(_fisher.Faulted, _fisher.Status);
        Assert.Equal([20], _merchant.Lots);
        Assert.Equal(4, _pond.Bag[Coral]);
    }

    [Fact]
    public void Out_of_bait_with_none_to_be_had_stops_with_the_rod_away()
    {
        Bites(4);
        _pond.Bag[Pill] = 4;
        Assert.True(_fisher.Start(Coral, 4, 0));
        Run(() => _pond.Bag.GetValueOrDefault(Coral) == 1);
        _pond.Bag[Pill] = 0;
        _allowed = false;
        Run();
        Assert.True(_fisher.Faulted);
        Assert.Contains("no Pill Bug in the bags", _fisher.Status);
        Assert.Equal(FishState.None, _pond.State);
    }

    [Fact]
    public void Bait_for_the_fish_caught_first_for_Intuition_is_bought_too()
    {
        _coral.Predators = [[(int)Predator, 1]];
        _shelf.Sellers.Remove(Moth);
        Assert.Contains("caught with item 2586: no item 2586 in the bags, and no merchant sells it", _fisher.WhyNot(Coral));

        _shelf.Sellers[Moth] = [Near];
        _pond.UtcNow = _pond.UtcNow.AddMinutes(1);
        Bites(1, Moth, Predator);
        Bites(1);
        Assert.True(_fisher.Start(Coral, 1, 0));
        Run();
        Assert.Equal([20, 20], _merchant.Lots);
        Assert.Equal(1, _pond.Bag[Coral]);
    }

    [Fact]
    public void A_dear_lure_is_bought_a_few_at_a_time()
    {
        _pond.Bag[Gil] = 100_000;
        _coral.Path = [Lure];
        _shelf.Sellers[Lure] = [Near];
        Bites(9, Lure);
        Assert.True(_fisher.Start(Coral, 9, 0));
        Run();
        Assert.Equal([5], _merchant.Lots);
    }

    [Fact]
    public void Stopping_while_shopping_stops_and_a_stop_after_the_run_finishes_the_purchase_first()
    {
        Assert.True(_fisher.Start(Coral, 1, 0));
        Run(() => _merchant.Talks > 0);
        _fisher.Stop();
        Assert.False(_fisher.Busy);
        Assert.False(_fisher.Faulted);
        Assert.Null(_merchant.Shop);

        Assert.True(_fisher.Start(Coral, 1, 0));
        _fisher.RequestStopAfterRun();
        Run();
        Assert.False(_fisher.Faulted);
        Assert.Equal([20], _merchant.Lots);
        Assert.Equal(FishState.None, _pond.State);
        Assert.Equal(0, _pond.Bag.GetValueOrDefault(Coral));
    }

    [Fact]
    public void Asked_before_the_merchants_are_read_it_waits_for_them()
    {
        _shelf.Ready = false;
        Bites(1);
        Assert.True(_fisher.Start(Coral, 1, 0));
        for (var i = 0; i < 10; i++) { _fisher.Tick(); _pond.UtcNow = _pond.UtcNow.AddSeconds(0.5); }
        Assert.True(_fisher.Busy);
        Assert.Empty(_legs.Trips);
        _shelf.Ready = true;
        Run();
        Assert.Equal(1, _pond.Bag[Coral]);
    }
}
