using System.Numerics;
using Demeter.Services.Fishing;
using Demeter.Services.Travel;

namespace Demeter.Tests;

public class BaitBuyerTests
{
    private const uint Lure = HoleFishing.VersatileLure, Ragworm = 29714;
    private const uint Price = 300;

    /// <summary>
    /// The merchant &amp; mender, as the game answers: talking opens a menu, its "Purchase Items" opens
    /// the shop, a purchase asks yes/no and then fills the bag and takes the gil. Escape closes the shop
    /// back to the menu, and the menu away.
    /// </summary>
    internal sealed class Merchant(Dictionary<uint, int> bag) : IBaitShopWorld
    {
        private DateTime _now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

        /// <summary>Another fake's clock to keep, when the merchant is part of a bigger run.</summary>
        public Func<DateTime>? Clock { get; set; }
        public DateTime UtcNow { get => Clock?.Invoke() ?? _now; set => _now = value; }
        public Dictionary<uint, int> Bag { get; } = bag;
        public int ItemCount(uint itemId) => Bag.GetValueOrDefault(itemId);
        public int Gil { get => Bag.GetValueOrDefault(1u); set => Bag[1] = value; }
        public string[] Entries { get; set; } = ["Purchase Items", "Nothing"];
        public List<ShopEntry> Stock { get; } = [new(0, Ragworm, 2), new(1, Lure, Price)];
        public bool Asks { get; set; } = true;
        public List<int> Lots { get; } = [];
        public int Talks { get; private set; }
        public List<string> Logged { get; } = [];
        private bool _menu, _shop;
        private (int Index, int Quantity)? _asking;

        public bool Talk(uint npcId)
        {
            Talks++;
            _menu = true;
            return true;
        }

        public IReadOnlyList<string>? Menu => _menu && !_shop ? Entries : null;
        public void PickMenu(int index)
        {
            if (Entries[index] == "Purchase Items")
                _shop = true;
            else
                _menu = false;
        }

        public IReadOnlyList<ShopEntry>? Shop => _shop ? Stock : null;

        public void Buy(int index, int quantity)
        {
            if (Asks)
                _asking = (index, quantity);
            else
                Sell(index, quantity);
        }

        private void Sell(int index, int quantity)
        {
            var entry = Stock[index];
            if (Gil < entry.Price * quantity)
                return;
            Lots.Add(quantity);
            Gil -= (int)entry.Price * quantity;
            Bag[entry.ItemId] = ItemCount(entry.ItemId) + quantity;
        }

        public void CloseShop()
        {
            if (_shop)
                _shop = false;
            else
                _menu = false;
        }

        public bool YesNoOpen => _asking is not null;
        public void Yes()
        {
            var (index, quantity) = _asking!.Value;
            _asking = null;
            Sell(index, quantity);
        }

        public void Log(string message) => Logged.Add(message);
    }

    internal sealed class Walk : ITravel
    {
        public TravelStatus Status { get; private set; }
        public string FailReason => "no way there";
        public TravelFailure Failure => TravelFailure.None;
        public bool Fails { get; set; }
        public List<(uint Territory, Vector3 To)> Trips { get; } = [];
        public void Begin(uint territoryId, Vector3 to, bool fly, bool land, float stopDistance = Traveller.PointStop, bool teleport = true)
        {
            Trips.Add((territoryId, to));
            Status = TravelStatus.Running;
        }
        public TravelStatus Tick() => Status = Fails ? TravelStatus.Failed : TravelStatus.Done;
        public void Cancel() => Status = TravelStatus.Idle;
    }

    internal static BaitBuyer Buyer(Merchant merchant, ITravel travel)
        => new(merchant, travel, _ => "Purchase Items", id => $"item {id}", id => id == Lure ? Price : 2);

    private static BaitBuyerState Run(BaitBuyer buyer, Merchant merchant)
    {
        for (var i = 0; i < 400 && buyer.Busy; i++)
        {
            buyer.Tick();
            merchant.UtcNow = merchant.UtcNow.AddSeconds(0.5);
        }
        return buyer.State;
    }

    [Fact]
    public void It_walks_to_the_merchant_picks_the_shop_and_buys_up_to_the_stock()
    {
        var merchant = new Merchant(new() { [1] = 100_000, [Lure] = 3 });
        var walk = new Walk();
        var buyer = Buyer(merchant, walk);

        buyer.Begin(Lure, 20);
        Assert.Equal(BaitBuyerState.Done, Run(buyer, merchant));

        Assert.Equal(20, merchant.ItemCount(Lure));
        Assert.Equal(100_000 - 17 * 300, merchant.Gil);
        Assert.Equal([(129u, BaitBuyer.LimsaDocks.Position)], walk.Trips);
        Assert.Null(merchant.Menu);     // shop and menu closed behind it
        Assert.Null(merchant.Shop);
    }

    [Fact]
    public void More_than_a_lot_is_bought_in_lots_of_99()
    {
        var merchant = new Merchant(new() { [1] = 1_000_000 }) { Asks = false };
        var buyer = Buyer(merchant, new Walk());

        buyer.Begin(Lure, 150);
        Assert.Equal(BaitBuyerState.Done, Run(buyer, merchant));
        Assert.Equal([99, 51], merchant.Lots);
    }

    [Fact]
    public void It_buys_only_what_the_gil_pays_for()
    {
        var merchant = new Merchant(new() { [1] = 1_000 });
        var buyer = Buyer(merchant, new Walk());

        buyer.Begin(Lure, 20);
        Assert.Equal(BaitBuyerState.Done, Run(buyer, merchant));
        Assert.Equal(3, merchant.ItemCount(Lure));
        Assert.Equal(100, merchant.Gil);
    }

    [Fact]
    public void Without_gil_for_one_it_does_not_go()
    {
        var merchant = new Merchant(new() { [1] = 299 });
        var walk = new Walk();
        var buyer = Buyer(merchant, walk);

        buyer.Begin(Lure, 20);
        Assert.Equal(BaitBuyerState.Faulted, buyer.State);
        Assert.Contains("300 gil", buyer.Status);
        Assert.Empty(walk.Trips);
    }

    [Fact]
    public void A_menu_without_the_shop_is_said_not_guessed_at()
    {
        var merchant = new Merchant(new() { [1] = 10_000 }) { Entries = ["Repair", "Nothing"] };
        var buyer = Buyer(merchant, new Walk());

        buyer.Begin(Lure, 5);
        Assert.Equal(BaitBuyerState.Faulted, Run(buyer, merchant));
        Assert.Contains("no \"Purchase Items\"", buyer.Status);
        Assert.Equal(0, merchant.ItemCount(Lure));
    }

    [Fact]
    public void A_shop_that_does_not_sell_it_is_closed_and_said()
    {
        var merchant = new Merchant(new() { [1] = 10_000 });
        merchant.Stock.RemoveAt(1);
        var buyer = Buyer(merchant, new Walk());

        buyer.Begin(Lure, 5);
        Assert.Equal(BaitBuyerState.Faulted, Run(buyer, merchant));
        Assert.Contains("does not sell", buyer.Status);
        Assert.Null(merchant.Shop);
    }
}
