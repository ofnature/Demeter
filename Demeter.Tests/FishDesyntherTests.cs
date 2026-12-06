using Demeter.Services.Fishing;

namespace Demeter.Tests;

public class FishDesyntherTests
{
    private const uint Goby = 28937, Mane = 29766, Heavenskey = 29749, SilverSack = 23223, Sand = 5267;

    /// <summary>
    /// Desynthesis as recorded: the item menu's Desynthesis opens the confirm dialog a moment later;
    /// confirming takes one of the stack and shows the result window; it stays until closed.
    /// </summary>
    private sealed class Bench : IDesynthWorld
    {
        public DateTime UtcNow { get; set; } = new(2026, 12, 6, 15, 0, 0, DateTimeKind.Utc);
        public Dictionary<uint, int> Bag { get; } = new();
        public bool Unlocked { get; set; } = true;
        public List<uint> Desynthesized { get; } = [];
        public List<string> Logged { get; } = [];
        private BagStack? _menu;
        private bool _menuUp;
        private uint? _dialogFor;
        private List<(uint, int)> _results = [];

        public int ItemCount(uint itemId) => Bag.GetValueOrDefault(itemId);
        public IReadOnlyList<BagStack> Stacks(uint itemId) => Bag.GetValueOrDefault(itemId) > 0 ? [new BagStack(0, 0, itemId, Bag[itemId])] : [];

        public bool OpenMenu(BagStack stack)
        {
            _menu = stack;
            _menuUp = false;
            return true;
        }

        public SaddleClick ClickDesynth()
        {
            if (_menu is not { } stack)
                return SaddleClick.Missing;
            if (!_menuUp)
            {
                _menuUp = true;
                return SaddleClick.NotReady;
            }
            _menu = null;
            if (!Unlocked)
                return SaddleClick.Missing;
            _dialogFor = stack.ItemId;
            return SaddleClick.Clicked;
        }

        public bool DialogOpen => _dialogFor is not null;

        public void Confirm()
        {
            var item = _dialogFor!.Value;
            _dialogFor = null;
            Bag[item]--;
            var got = item == Mane ? SilverSack : Sand;
            Bag[got] = Bag.GetValueOrDefault(got) + 1;
            _results = [(got, 1)];
            Desynthesized.Add(item);
        }

        public bool ResultOpen => _results.Count > 0;
        public IReadOnlyList<(uint ItemId, int Quantity)> Results => _results;
        public void CloseResult() => _results = [];
        public void Log(string message) => Logged.Add(message);
    }

    private static FishDesynther Make(Bench bench) => new(bench, id => $"item {id}", id => id is Mane or Heavenskey);

    private static FishDesyntherState Run(FishDesynther desynther, Bench bench)
    {
        for (var i = 0; i < 1000 && desynther.Busy; i++)
        {
            desynther.Tick();
            bench.UtcNow = bench.UtcNow.AddSeconds(0.25);
        }
        return desynther.State;
    }

    [Fact]
    public void Each_spectral_fish_on_the_list_is_desynthesized_one_at_a_time_and_the_rest_are_left()
    {
        var bench = new Bench();
        bench.Bag[Mane] = 5;      // 2 of them caught by Demeter
        bench.Bag[Heavenskey] = 1;
        bench.Bag[Goby] = 4;
        var list = new Dictionary<uint, int> { [Mane] = 2, [Heavenskey] = 1, [Goby] = 4 };
        var desynther = Make(bench);

        desynther.Begin(list, () => { });
        Assert.Equal(FishDesyntherState.Done, Run(desynther, bench));

        Assert.Equal(3, bench.Bag[Mane]);            // the three already held stay
        Assert.Equal(0, bench.Bag[Heavenskey]);
        Assert.Equal(4, bench.Bag[Goby]);            // ordinary fish are the vendor's
        Assert.Equal(new Dictionary<uint, int> { [Goby] = 4 }, list);
        Assert.Equal(2, desynther.Gotten[SilverSack]);
        Assert.False(bench.ResultOpen);              // the last result window closed too
        Assert.Contains("Desynthesized 3 fish", desynther.Status);
    }

    [Fact]
    public void Without_desynthesis_unlocked_it_stops_and_says_so_leaving_the_list()
    {
        var bench = new Bench { Unlocked = false };
        bench.Bag[Mane] = 2;
        var list = new Dictionary<uint, int> { [Mane] = 2 };
        var desynther = Make(bench);

        desynther.Begin(list, () => { });
        Assert.Equal(FishDesyntherState.Faulted, Run(desynther, bench));
        Assert.Contains("Gone to Pieces", desynther.Status);
        Assert.Equal(2, list[Mane]);
    }

    [Fact]
    public void With_nothing_waiting_it_does_nothing()
    {
        var bench = new Bench();
        bench.Bag[Goby] = 4;
        var desynther = Make(bench);

        desynther.Begin(new Dictionary<uint, int> { [Goby] = 4, [Mane] = 3 }, () => { });   // the manes are gone
        Assert.Equal(FishDesyntherState.Done, desynther.State);
        Assert.Empty(bench.Desynthesized);
    }
}
