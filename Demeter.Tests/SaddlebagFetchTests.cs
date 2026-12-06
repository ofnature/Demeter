using Demeter.Services.Fishing;

namespace Demeter.Tests;

public class SaddlebagFetchTests
{
    private const uint Lure = HoleFishing.VersatileLure, Ragworm = 29714, Shard = 2;

    /// <summary>
    /// A chocobo saddlebag as the game keeps it: /saddlebag opens the window (its stacks load a moment
    /// later), an item's menu opens a tick after it is asked for, and Remove All moves the whole stack
    /// into the bag. The item search remembers what is in it, window shut or not.
    /// </summary>
    internal sealed class Saddle(Dictionary<uint, int> bag) : ISaddlebagWorld
    {
        private DateTime _now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        public Func<DateTime>? Clock { get; set; }
        public DateTime UtcNow { get => Clock?.Invoke() ?? _now; set => _now = value; }
        public Dictionary<uint, int> Bag { get; } = bag;
        public List<SaddleStack> Held { get; } = [];
        public bool Unlocked { get; set; } = true;

        /// <summary>The item search has never seen the saddlebag: it remembers nothing.</summary>
        public bool Forgotten { get; set; }
        public HashSet<uint> Stuck { get; } = [];
        public int Opens { get; private set; }
        public List<string> Logged { get; } = [];
        private int _loadIn;
        private SaddleStack? _menu;
        private bool _menuUp;

        public int? Remembered(uint itemId) => Forgotten ? null : Held.Where(s => s.ItemId == itemId).Sum(s => s.Quantity);
        public bool IsOpen { get; private set; }

        public void Open()
        {
            Opens++;
            if (!Unlocked)
                return;
            IsOpen = true;
            _loadIn = 2;
        }

        public void Close() => IsOpen = false;
        public IReadOnlyList<SaddleStack> Stacks => IsOpen && _loadIn-- <= 0 ? Held : [];

        public bool OpenMenu(SaddleStack stack)
        {
            _menu = stack;
            _menuUp = false;
            return true;
        }

        public SaddleClick ClickRemoveAll()
        {
            if (_menu is not { } stack)
                return SaddleClick.Missing;
            if (!_menuUp)
            {
                _menuUp = true;   // it takes a frame to build
                return SaddleClick.NotReady;
            }
            _menu = null;
            if (Stuck.Contains(stack.ItemId))
                return SaddleClick.Clicked;   // clicked, and the game does nothing
            Held.Remove(stack);
            Bag[stack.ItemId] = Bag.GetValueOrDefault(stack.ItemId) + stack.Quantity;
            return SaddleClick.Clicked;
        }

        public int BagCount(uint itemId) => Bag.GetValueOrDefault(itemId);
        public void Log(string message) => Logged.Add(message);
    }

    private static SaddlebagFetchState Run(SaddlebagFetch fetch, Saddle saddle)
    {
        for (var i = 0; i < 400 && fetch.Busy; i++)
        {
            fetch.Tick();
            saddle.UtcNow = saddle.UtcNow.AddSeconds(0.25);
        }
        return fetch.State;
    }

    [Fact]
    public void Every_stack_of_the_items_comes_out_and_the_rest_stays()
    {
        var saddle = new Saddle(new() { [Lure] = 1 });
        saddle.Held.AddRange([new(4000, 0, Lure, 40), new(4000, 1, Shard, 500), new(4001, 3, Lure, 12), new(4001, 4, Ragworm, 99)]);
        var fetch = new SaddlebagFetch(saddle, id => $"item {id}");

        fetch.Begin([Lure, Ragworm]);
        Assert.Equal(SaddlebagFetchState.Done, Run(fetch, saddle));

        Assert.Equal(53, saddle.Bag[Lure]);
        Assert.Equal(99, saddle.Bag[Ragworm]);
        Assert.Equal([new SaddleStack(4000, 1, Shard, 500)], saddle.Held);
        Assert.False(saddle.IsOpen);   // shut behind it
        Assert.Equal(52, fetch.Taken[Lure]);
    }

    [Fact]
    public void When_the_item_search_remembers_none_of_it_the_saddlebag_is_not_opened()
    {
        var saddle = new Saddle([]);
        saddle.Held.Add(new(4000, 0, Shard, 500));
        var fetch = new SaddlebagFetch(saddle, id => $"item {id}");

        fetch.Begin([Lure]);
        Assert.Equal(SaddlebagFetchState.Done, fetch.State);
        Assert.Equal(0, saddle.Opens);
    }

    [Fact]
    public void When_the_item_search_remembers_nothing_the_saddlebag_is_looked_in()
    {
        var saddle = new Saddle([]) { Forgotten = true };
        saddle.Held.Add(new(4000, 0, Lure, 30));
        var fetch = new SaddlebagFetch(saddle, id => $"item {id}");

        fetch.Begin([Lure]);
        Assert.Equal(SaddlebagFetchState.Done, Run(fetch, saddle));
        Assert.Equal(30, saddle.Bag[Lure]);
    }

    [Fact]
    public void A_stack_the_game_will_not_move_is_left_and_the_rest_still_come_out()
    {
        var saddle = new Saddle([]);
        saddle.Held.AddRange([new(4000, 0, Lure, 30), new(4000, 1, Ragworm, 50)]);
        saddle.Stuck.Add(Lure);
        var fetch = new SaddlebagFetch(saddle, id => $"item {id}");

        fetch.Begin([Lure, Ragworm]);
        Assert.Equal(SaddlebagFetchState.Done, Run(fetch, saddle));
        Assert.Equal(50, saddle.Bag[Ragworm]);
        Assert.False(saddle.Bag.ContainsKey(Lure));
        Assert.Contains(saddle.Logged, m => m.Contains("left there"));
    }

    [Fact]
    public void A_saddlebag_that_never_opens_is_gone_on_without()
    {
        var saddle = new Saddle([]) { Unlocked = false, Forgotten = true };
        var fetch = new SaddlebagFetch(saddle, id => $"item {id}");

        fetch.Begin([Lure]);
        Assert.Equal(SaddlebagFetchState.Done, Run(fetch, saddle));
        Assert.Contains(saddle.Logged, m => m.Contains("did not open"));
    }
}
