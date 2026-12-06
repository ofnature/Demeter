using Demeter.Services.Fishing;

namespace Demeter.Tests;

public class FishSellerTests
{
    private const uint Goby = 28937, Shark = 28942, SpectralFish = 29766, Ore = 5114;

    /// <summary>
    /// The merchant &amp; mender, selling side: talking opens its menu, "Purchase Items" the shop, and
    /// while the shop is open an item's menu has Sell, which takes the whole stack for its price.
    /// A split makes a new stack. The menu takes a moment to build after it is asked for.
    /// </summary>
    private sealed class Fishmonger : IFishSellWorld
    {
        public DateTime UtcNow { get; set; } = new(2026, 12, 6, 15, 0, 0, DateTimeKind.Utc);
        public List<BagStack> Bag { get; } = [];
        public int Gil { get; set; } = 1_000;
        public Dictionary<uint, uint> Prices { get; } = new() { [Goby] = 2, [Shark] = 2, [SpectralFish] = 16, [Ore] = 5 };
        public HashSet<uint> Refuses { get; } = [];
        public List<(uint Item, int Quantity)> Sales { get; } = [];
        public List<string> Logged { get; } = [];
        private bool _menu, _shop, _itemMenuUp;
        private BagStack? _itemMenu;

        public int ItemCount(uint itemId) => Bag.Where(s => s.ItemId == itemId).Sum(s => s.Quantity);
        public bool Talk(uint npcId) => _menu = true;
        public IReadOnlyList<string>? Menu => _menu && !_shop ? ["Purchase Items", "Repair Gear", "Nothing"] : null;
        public void PickMenu(int index) => _shop = index == 0;
        public IReadOnlyList<ShopEntry>? Shop => _shop ? [] : null;
        public void Buy(int index, int quantity) { }

        public void CloseShop()
        {
            if (_shop)
                _shop = false;
            _menu = false;   // the shop's Escape takes the menu with it (recorded)
        }

        public bool YesNoOpen => false;
        public void Yes() { }
        public IReadOnlyList<BagStack> Stacks(uint itemId) => Bag.Where(s => s.ItemId == itemId).ToList();

        public bool Split(BagStack stack, int quantity)
        {
            var i = Bag.IndexOf(stack);
            Bag[i] = stack with { Quantity = stack.Quantity - quantity };
            Bag.Add(new BagStack(stack.Container, 30 + Bag.Count, stack.ItemId, quantity));
            return true;
        }

        public bool OpenMenu(BagStack stack)
        {
            _itemMenu = stack;
            _itemMenuUp = false;
            return true;
        }

        public SaddleClick ClickSell()
        {
            if (_itemMenu is not { } stack || !_shop)
                return SaddleClick.Missing;
            if (!_itemMenuUp)
            {
                _itemMenuUp = true;
                return SaddleClick.NotReady;
            }
            _itemMenu = null;
            if (Refuses.Contains(stack.ItemId))
                return SaddleClick.Clicked;
            Bag.Remove(stack);
            Gil += (int)Prices[stack.ItemId] * stack.Quantity;
            Sales.Add((stack.ItemId, stack.Quantity));
            return SaddleClick.Clicked;
        }

        public void Log(string message) => Logged.Add(message);
    }

    private static (FishSeller Seller, Fishmonger Shop, BaitBuyerTests.Walk Walk) Make(bool freeTrial = false)
    {
        var shop = new Fishmonger();
        var walk = new BaitBuyerTests.Walk();
        var seller = new FishSeller(shop, walk, _ => "Purchase Items", id => $"item {id}",
            id => shop.Prices.GetValueOrDefault(id), id => id == SpectralFish, () => freeTrial);
        return (seller, shop, walk);
    }

    private static FishSellerState Run(FishSeller seller, Fishmonger shop)
    {
        for (var i = 0; i < 500 && seller.Busy; i++)
        {
            seller.Tick();
            shop.UtcNow = shop.UtcNow.AddSeconds(0.25);
        }
        return seller.State;
    }

    [Fact]
    public void Only_what_the_sell_list_holds_is_sold_and_it_comes_off_the_list()
    {
        var (seller, shop, walk) = Make();
        // 30 gobies in the bag, 10 of them caught by Demeter; 5 sharks, all Demeter's; ore never on the list.
        shop.Bag.AddRange([new(0, 0, Goby, 30), new(0, 1, Shark, 5), new(0, 2, Ore, 99)]);
        var list = new Dictionary<uint, int> { [Goby] = 10, [Shark] = 5 };
        var saves = 0;

        seller.Begin(list, () => saves++);
        Assert.Equal(FishSellerState.Done, Run(seller, shop));

        Assert.Equal(20, shop.ItemCount(Goby));     // the 20 that were already there stay
        Assert.Equal(0, shop.ItemCount(Shark));
        Assert.Equal(99, shop.ItemCount(Ore));
        Assert.Contains((Goby, 10), shop.Sales);      // split off, then sold
        Assert.Empty(list);
        Assert.True(saves > 0);
        Assert.Equal(1_000 + 15 * 2, shop.Gil);
        Assert.Single(walk.Trips);
        Assert.Null(shop.Shop);                       // closed behind it
        Assert.Contains("Sold 15 fish for 30 gil", seller.Status);
    }

    [Fact]
    public void A_spectral_currents_fish_are_kept_for_desynthesis()
    {
        var (seller, shop, _) = Make();
        shop.Bag.AddRange([new(0, 0, Goby, 4), new(0, 1, SpectralFish, 3)]);
        var list = new Dictionary<uint, int> { [Goby] = 4, [SpectralFish] = 3 };

        seller.Begin(list, () => { });
        Assert.Equal(FishSellerState.Done, Run(seller, shop));
        Assert.Equal(3, shop.ItemCount(SpectralFish));
        Assert.Equal(new Dictionary<uint, int> { [SpectralFish] = 3 }, list);
        Assert.Contains("3 spectral-current fish kept for desynthesis", seller.Status);
    }

    [Fact]
    public void The_list_never_claims_more_than_the_bag_holds_and_with_nothing_to_sell_it_does_not_go()
    {
        var (seller, shop, walk) = Make();
        shop.Bag.Add(new(0, 0, SpectralFish, 2));
        var list = new Dictionary<uint, int> { [Goby] = 6, [SpectralFish] = 5 };   // the gobies were sold by hand

        seller.Begin(list, () => { });
        Assert.Equal(FishSellerState.Done, seller.State);
        Assert.Empty(walk.Trips);
        Assert.Equal(new Dictionary<uint, int> { [SpectralFish] = 2 }, list);
    }

    [Fact]
    public void A_free_trial_sells_only_up_to_the_gil_cap()
    {
        var (seller, shop, _) = Make(freeTrial: true);
        shop.Gil = FishSeller.FreeTrialGilCap - 10;   // room for five gobies at 2 gil
        shop.Bag.Add(new(0, 0, Goby, 20));
        var list = new Dictionary<uint, int> { [Goby] = 20 };

        seller.Begin(list, () => { });
        Assert.Equal(FishSellerState.Done, Run(seller, shop));
        Assert.Equal(FishSeller.FreeTrialGilCap, shop.Gil);
        Assert.Equal(15, list[Goby]);
        Assert.Contains("gil cap", seller.Status);
    }

    [Fact]
    public void A_fish_the_vendor_will_not_take_is_left_and_the_rest_still_sell()
    {
        var (seller, shop, _) = Make();
        shop.Bag.AddRange([new(0, 0, Goby, 4), new(0, 1, Shark, 2)]);
        shop.Refuses.Add(Goby);
        var list = new Dictionary<uint, int> { [Goby] = 4, [Shark] = 2 };

        seller.Begin(list, () => { });
        Assert.Equal(FishSellerState.Done, Run(seller, shop));
        Assert.Equal(0, shop.ItemCount(Shark));
        Assert.Equal(4, list[Goby]);
        Assert.Contains(shop.Logged, m => m.Contains($"item {Goby} left unsold"));
    }
}
