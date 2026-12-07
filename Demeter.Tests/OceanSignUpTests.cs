using Demeter.Services.Fishing;
using Demeter.Services.Fishing.Ocean;

namespace Demeter.Tests;

public class OceanSignUpTests
{
    private const uint Ninja = 30;

    /// <summary>
    /// Dryskthota as recorded: a greeting, then "Register to board." first on her menu, then the
    /// routes, then a yes/no; the Duty Finder pops a little later, and Commence puts you aboard.
    /// She turns a non-Fisher away: a word in the Talk box, then her menu again.
    /// </summary>
    private sealed class Dock : IOceanSignUpWorld
    {
        private enum Stage { None, Greeting, Main, Routes, YesNo, Queued, Aboard }

        public DateTime UtcNow { get; set; } = new(2026, 12, 6, 20, 1, 0, DateTimeKind.Utc);
        public uint CurrentClassJob { get; set; } = Ninja;
        public Dictionary<uint, int> Bag { get; } = new() { [OceanSignUp.Krill] = 99 };
        public int ItemCount(uint itemId) => Bag.GetValueOrDefault(itemId);
        public bool HasFisherSet { get; set; } = true;
        public bool PopComes { get; set; } = true;
        public List<int> Picks { get; } = [];
        public List<string> Logged { get; } = [];
        public int? Route { get; private set; }
        public bool Aboard => _stage == Stage.Aboard;
        private Stage _stage;
        private DateTime _queuedAt;

        public bool EquipGearsetFor(uint classJobId, out string reason)
        {
            reason = HasFisherSet ? string.Empty : "no Fisher gearset";
            if (HasFisherSet)
                CurrentClassJob = classJobId;
            return HasFisherSet;
        }

        public bool Talk(uint npcId)
        {
            if (npcId == OceanSignUp.Dryskthota && _stage == Stage.None)
                _stage = Stage.Greeting;
            return true;
        }

        public bool TalkOpen => _stage == Stage.Greeting;
        public void AdvanceTalk() => _stage = Stage.Main;

        /// <summary>
        /// As live: a menu reads empty at first, and after a pick closes a moment, then reopens still reading
        /// the old entries a moment longer.
        /// </summary>
        public bool Laggy { get; set; }
        private int _emptyReads = 2;
        private int _closedReads;
        private (IReadOnlyList<string> Entries, int Reads)? _stale;

        public IReadOnlyList<string>? Menu
        {
            get
            {
                if (Laggy && _closedReads > 0)
                {
                    _closedReads--;
                    return null;
                }
                if (Laggy && _stale is { } stale && stale.Reads > 0)
                {
                    _stale = (stale.Entries, stale.Reads - 1);
                    return stale.Entries;
                }
                var menu = Live;
                if (Laggy && menu is not null && _emptyReads > 0)
                {
                    _emptyReads--;
                    return [""];
                }
                return menu;
            }
        }

        private IReadOnlyList<string>? Live => _stage switch
        {
            Stage.Main => ["Register to board.", "View sailing schedule.", "Learn more about ocean fishing.", "Cancel."],
            Stage.Routes => ["Embark to the Rhotano Sea.", "Embark to the Ruby Price.", "Cancel."],
            _ => null,
        };

        public void PickMenu(int index)
        {
            if (Live is { } was)
            {
                _closedReads = 2;
                _stale = (was, 6);
            }
            Picks.Add(index);
            if (_stage == Stage.Main)
                _stage = index == 3 ? Stage.None
                    : index == 0 && CurrentClassJob != HoleApproach.Fisher ? Stage.Greeting   // her refusal, then the menu again (recorded)
                    : index == 0 ? Stage.Routes : Stage.None;
            else if (_stage == Stage.Routes)
            {
                Route = index;
                _stage = index == 2 ? Stage.None : Stage.YesNo;
            }
        }

        public bool YesNoOpen => _stage == Stage.YesNo;

        public void Yes()
        {
            _stage = Stage.Queued;
            _queuedAt = UtcNow;
        }

        public bool DutyPopOpen => PopComes && _stage == Stage.Queued && UtcNow - _queuedAt > TimeSpan.FromSeconds(30);

        public bool Commence()
        {
            _stage = Stage.Aboard;
            return true;
        }

        public void Log(string message) => Logged.Add(message);
    }

    private static (OceanSignUp SignUp, Dock Dock, BaitBuyerTests.Walk Walk) Make()
    {
        var dock = new Dock();
        var walk = new BaitBuyerTests.Walk();
        return (new OceanSignUp(dock, walk, () => dock.Aboard), dock, walk);
    }

    private static OceanSignUpState Run(OceanSignUp signUp, Dock dock)
    {
        for (var i = 0; i < 2000 && signUp.Busy; i++)
        {
            signUp.Tick();
            dock.UtcNow = dock.UtcNow.AddSeconds(0.25);
        }
        return signUp.State;
    }

    [Fact]
    public void It_goes_to_Dryskthota_as_a_Fisher_signs_up_for_Indigo_and_commences_the_pop()
    {
        var (signUp, dock, walk) = Make();

        signUp.Begin(OceanRoute.Indigo);
        Assert.Equal(OceanSignUpState.Done, Run(signUp, dock));

        Assert.Equal([(OceanSignUp.LimsaLowerDecks, OceanSignUp.DryskthotaAt)], walk.Trips);
        Assert.Equal(HoleApproach.Fisher, dock.CurrentClassJob);
        Assert.Equal([0, 0], dock.Picks);     // "Register to board.", then "Embark to the Rhotano Sea."
        Assert.Equal(0, dock.Route);
        Assert.True(dock.Aboard);
    }

    [Fact]
    public void A_menu_still_loading_or_still_showing_the_last_pick_is_waited_out()
    {
        var (signUp, dock, _) = Make();
        dock.Laggy = true;
        signUp.Begin(OceanRoute.Indigo);
        Assert.Equal(OceanSignUpState.Done, Run(signUp, dock));
        Assert.Equal([0, 0], dock.Picks);
        Assert.Equal(0, dock.Route);
    }

    [Fact]
    public void The_Ruby_route_is_the_second_entry()
    {
        var (signUp, dock, _) = Make();
        signUp.Begin(OceanRoute.Ruby);
        Assert.Equal(OceanSignUpState.Done, Run(signUp, dock));
        Assert.Equal(1, dock.Route);
    }

    [Fact]
    public void Without_a_Fisher_gearset_it_does_not_talk_to_her()
    {
        var (signUp, dock, _) = Make();
        dock.HasFisherSet = false;
        signUp.Begin(OceanRoute.Indigo);
        Assert.Equal(OceanSignUpState.Faulted, Run(signUp, dock));
        Assert.Contains("no Fisher gearset", signUp.Status);
        Assert.Empty(dock.Picks);
    }

    [Fact]
    public void When_her_menu_comes_back_it_cancels_out_and_stops()
    {
        // A dock that turns the sign-up away though the class reads Fisher.
        var refusing = new Dock();
        var walk = new BaitBuyerTests.Walk();
        var stubborn = new OceanSignUp(new Refusing(refusing), walk, () => false);

        stubborn.Begin(OceanRoute.Indigo);
        Assert.Equal(OceanSignUpState.Faulted, Run(stubborn, refusing));
        Assert.Equal([0, 3], refusing.Picks);   // registered, then "Cancel." on the menu that came back
        Assert.Contains("turned the sign-up down", stubborn.Status);
    }

    private sealed record Supplied(OceanSignUp SignUp, Dock Dock, BaitBuyerTests.Merchant Merchant, SaddlebagFetchTests.Saddle Saddle);

    /// <summary>Baits made up to 50 each, lures to 20; the merchant sells all four.</summary>
    private static Supplied MakeSupplied(bool freeTrial = false)
    {
        var dock = new Dock();
        dock.Bag.Clear();
        dock.Bag[1] = 100_000;   // gil
        var merchant = new BaitBuyerTests.Merchant(dock.Bag) { Clock = () => dock.UtcNow };
        merchant.Stock.Clear();
        merchant.Stock.AddRange([new(0, OceanSignUp.Ragworm, 3), new(1, OceanSignUp.Krill, 3), new(2, OceanSignUp.PlumpWorm, 3), new(3, HoleFishing.VersatileLure, 300)]);
        var saddle = new SaddlebagFetchTests.Saddle(dock.Bag) { Clock = () => dock.UtcNow };
        var buyer = new BaitBuyer(merchant, new BaitBuyerTests.Walk(), _ => "Purchase Items", id => $"item {id}",
            id => merchant.Stock.First(e => e.ItemId == id).Price);
        var signUp = new OceanSignUp(dock, new BaitBuyerTests.Walk(), () => dock.Aboard, buyer,
            new SaddlebagFetch(saddle, id => $"item {id}"), bait => bait == HoleFishing.VersatileLure ? 20 : 50, () => freeTrial);
        return new Supplied(signUp, dock, merchant, saddle);
    }

    [Fact]
    public void Before_signing_up_the_baits_come_out_of_the_saddlebag_and_the_rest_are_bought()
    {
        var s = MakeSupplied();
        s.Dock.Bag[OceanSignUp.Ragworm] = 10;
        s.Saddle.Held.Add(new(4000, 0, OceanSignUp.Krill, 60));

        s.SignUp.Begin(OceanRoute.Indigo);
        Assert.Equal(OceanSignUpState.Done, Run(s.SignUp, s.Dock));

        Assert.Equal(60, s.Dock.ItemCount(OceanSignUp.Krill));       // taken out, none bought
        Assert.Equal(50, s.Dock.ItemCount(OceanSignUp.Ragworm));
        Assert.Equal(50, s.Dock.ItemCount(OceanSignUp.PlumpWorm));
        Assert.Equal(0, s.Dock.ItemCount(HoleFishing.VersatileLure));
        Assert.Equal([40, 50], s.Merchant.Lots);
        Assert.True(s.Dock.Aboard);
    }

    [Fact]
    public void A_free_trial_carries_lures_instead()
    {
        var s = MakeSupplied(freeTrial: true);
        s.SignUp.Begin(OceanRoute.Indigo);
        Assert.Equal(OceanSignUpState.Done, Run(s.SignUp, s.Dock));
        Assert.Equal(20, s.Dock.ItemCount(HoleFishing.VersatileLure));
        Assert.Equal(0, s.Dock.ItemCount(OceanSignUp.Ragworm));
    }

    [Fact]
    public void With_no_bait_and_no_gil_it_does_not_sign_up()
    {
        var s = MakeSupplied();
        s.Dock.Bag[1] = 0;
        s.SignUp.Begin(OceanRoute.Indigo);
        Assert.Equal(OceanSignUpState.Faulted, Run(s.SignUp, s.Dock));
        Assert.Contains("No bait", s.SignUp.Status);
        Assert.Empty(s.Dock.Picks);
    }

    [Fact]
    public void Without_a_duty_pop_it_gives_up_after_a_while()
    {
        var (signUp, dock, _) = Make();
        dock.PopComes = false;
        signUp.Begin(OceanRoute.Indigo);
        Assert.Equal(OceanSignUpState.Faulted, Run(signUp, dock));
        Assert.Contains("did not take us aboard", signUp.Status);
    }

    /// <summary>The dock, with the class read as Fisher (so no change is made) though she refuses it all the same.</summary>
    private sealed class Refusing(Dock dock) : IOceanSignUpWorld
    {
        public DateTime UtcNow => dock.UtcNow;
        public uint CurrentClassJob => HoleApproach.Fisher;
        public bool EquipGearsetFor(uint classJobId, out string reason) => dock.EquipGearsetFor(classJobId, out reason);
        public bool Talk(uint npcId) => dock.Talk(npcId);
        public int ItemCount(uint itemId) => dock.ItemCount(itemId);
        public bool TalkOpen => dock.TalkOpen;
        public void AdvanceTalk() => dock.AdvanceTalk();
        public IReadOnlyList<string>? Menu => dock.Menu;
        public void PickMenu(int index) => dock.PickMenu(index);   // the dock still reads Ninja: her menu comes back
        public bool YesNoOpen => dock.YesNoOpen;
        public void Yes() => dock.Yes();
        public bool DutyPopOpen => dock.DutyPopOpen;
        public bool Commence() => dock.Commence();
        public void Log(string message) => dock.Log(message);
    }
}
