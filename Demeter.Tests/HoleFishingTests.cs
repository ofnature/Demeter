using System.Numerics;
using Demeter.Services.Fishing;
using Demeter.Services.Travel;
using Pond = Demeter.Tests.FishingRunTests.Pond;

namespace Demeter.Tests;

public class HoleFishingTests
{
    private const uint BaitA = 2585, BaitB = 2587, Lure = 29717, FishA = 4869, FishB = 4870, FishC = 4871;

    private static readonly FishingHole Hole = new(36, "Test Pool", 134, "Middle La Noscea", 0, 0, 100, 20);
    private static readonly StandPoint First = new() { X = 1 }, Second = new() { X = 50 };

    private sealed class Travel : ITravel
    {
        public TravelStatus Status { get; private set; }
        public string FailReason => string.Empty;
        public TravelFailure Failure => TravelFailure.None;
        public List<Vector3> Destinations { get; } = [];
        public void Begin(uint territoryId, Vector3 to, bool fly, bool land, float stopDistance = Traveller.PointStop, bool teleport = true)
        {
            Destinations.Add(to);
            Status = TravelStatus.Running;
        }
        public TravelStatus Tick() => Status = TravelStatus.Done;
        public void Cancel() => Status = TravelStatus.Idle;
    }

    private sealed record Setup(HoleFishing Run, FishSession Session, Pond Pond, Travel Travel, List<DateTime> BigManualUses,
        BaitBuyerTests.Merchant Merchant, BaitBuyerTests.Walk Walk, SaddlebagFetchTests.Saddle Saddle);

    /// <summary>Fish A and B bite on bait A, fish C on bait B: bait A suits the hole best.</summary>
    private static Setup Make(DateTime? bigManualUsed = null, bool freeTrial = false, bool buyer = false, bool saddlebag = false, params BiteTimes[] recorded)
    {
        var pond = new Pond();
        var catalog = new FishCatalog(
        [
            new FishInfo { Id = FishA, Bite = "Weak", Path = [BaitA] },
            new FishInfo { Id = FishB, Bite = "Weak", Path = [BaitA] },
            new FishInfo { Id = FishC, Bite = "Weak", Path = [BaitB] },
        ]);
        var travel = new Travel();
        var merchant = new BaitBuyerTests.Merchant(pond.Bag) { Clock = () => pond.UtcNow };
        var walk = new BaitBuyerTests.Walk();
        var saddle = new SaddlebagFetchTests.Saddle(pond.Bag) { Clock = () => pond.UtcNow };
        var approach = new HoleApproach(pond, travel, () => { });
        var session = new FishSession(pond, () => true, catalog, id => $"item {id}", _ => true, new FishScores(), () => 0, () => 0);
        var uses = new List<DateTime>();
        var records = new FishingHoles([new HoleRecords { Id = Hole.Id, Stands = [First], Bites = [.. recorded] }]);
        var run = new HoleFishing(pond, approach, session, catalog, id => id == Hole.Id ? [FishA, FishB, FishC] : [], records,
            id => $"item {id}", () => bigManualUsed ?? (uses.Count > 0 ? uses[^1] : null), uses.Add, () => freeTrial,
            buyer ? BaitBuyerTests.Buyer(merchant, walk) : null, () => 20,
            saddlebag ? new SaddlebagFetch(saddle, id => $"item {id}") : null);
        // Plenty of bites: the approach's test cast takes one of them.
        foreach (var bait in new[] { BaitA, BaitB, Lure })
            pond.Script[bait] = new(Enumerable.Range(0, 40).Select(i => (i % 2 == 0 ? FishA : FishB, 5.0 + i % 3)));
        return new Setup(run, session, pond, travel, uses, merchant, walk, saddle);
    }

    private static void Begin(Setup s, params StandPoint[] stands)
        => s.Run.Begin(Hole, stands.Length > 0 ? stands : [First], new HoleMemory());

    /// <summary>Tick until the condition holds (or the run ends); false if it never did.</summary>
    private static bool Until(Setup s, Func<bool> done, int ticks = 3000)
    {
        for (var i = 0; i < ticks; i++)
        {
            if (done())
                return true;
            if (s.Run.State is HoleFishingState.Done or HoleFishingState.Faulted)
                return done();
            s.Run.Tick();
            s.Pond.Advance(0.5);
        }
        return done();
    }

    [Fact]
    public void The_hole_is_fished_stand_point_after_stand_point_until_every_one_senses_something_amiss()
    {
        var s = Make();
        s.Pond.Bag[BaitA] = 50;
        Begin(s, First, Second);

        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 2));
        s.Session.Amiss();
        Assert.True(Until(s, () => s.Travel.Destinations.Count == 2 && s.Run.State == HoleFishingState.Fishing));
        var before = s.Pond.Hooked.Count;
        Assert.True(Until(s, () => s.Pond.Hooked.Count > before));
        s.Session.Amiss();
        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Done));

        Assert.Equal([First.Position, Second.Position], s.Travel.Destinations);
        Assert.Contains("every stand point (2)", s.Run.Status);
        Assert.Empty(s.Pond.LetGo);                                   // every bite hooked
        Assert.Equal(s.Pond.Hooked.Count, s.Run.Landed.Values.Sum()); // both stand points' catches kept
        Assert.Equal(FishState.None, s.Pond.State);                    // reeled in at the end
    }

    [Fact]
    public void The_bait_most_of_the_holes_fish_bite_on_is_put_on()
    {
        var s = Make();
        s.Pond.Bag[BaitA] = 5;
        s.Pond.Bag[BaitB] = 5;
        s.Pond.CurrentBait = BaitB;
        Begin(s);

        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Fishing));
        Assert.Equal(BaitA, s.Pond.CurrentBait);
    }

    /// <summary>The fish data names bait A for two fish; people caught all three on the lure, one more on a mooch.</summary>
    private static readonly BiteTimes[] OnTheLure =
    [
        new() { Fish = FishA, Bait = Lure },
        new() { Fish = FishB, Bait = Lure },
        new() { Fish = FishC, Bait = Lure },
        new() { Fish = FishC, Bait = FishA },
    ];

    [Fact]
    public void The_Versatile_Lure_is_not_used_while_a_bait_of_the_holes_own_is_held()
    {
        var s = Make(recorded: OnTheLure);
        s.Pond.Bag[BaitB] = 5;
        s.Pond.Bag[Lure] = 5;
        Begin(s);

        // Bait B catches one fish here, the lure three: B still goes on.
        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Fishing));
        Assert.Equal(BaitB, s.Pond.CurrentBait);
    }

    [Fact]
    public void The_Versatile_Lure_is_the_fallback_when_no_other_bait_for_the_hole_is_held()
    {
        var s = Make(recorded: OnTheLure);
        s.Pond.Bag[Lure] = 5;
        Begin(s);

        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Fishing));
        Assert.Equal(Lure, s.Pond.CurrentBait);
        Assert.Contains(s.Pond.Logged, m => m.Contains($"item {BaitA} would suit it better"));
    }

    [Fact]
    public void A_free_trial_fishes_on_the_Versatile_Lure_first()
    {
        // Lost only on a failed hook, where bait goes on every cast: cheaper for a capped purse.
        var s = Make(freeTrial: true, recorded: OnTheLure);
        s.Pond.Bag[BaitA] = 5;
        s.Pond.Bag[Lure] = 5;
        Begin(s);

        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Fishing));
        Assert.Equal(Lure, s.Pond.CurrentBait);
    }

    [Fact]
    public void A_free_trial_without_the_lure_fishes_on_the_holes_own_bait_and_says_the_lure_would_do()
    {
        var s = Make(freeTrial: true, recorded: OnTheLure);
        s.Pond.Bag[BaitA] = 5;
        Begin(s);

        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Fishing));
        Assert.Equal(BaitA, s.Pond.CurrentBait);
        Assert.Contains(s.Pond.Logged, m => m.Contains($"item {Lure} would suit it better"));
    }

    [Fact]
    public void A_free_trial_short_of_lures_buys_them_before_going_and_fishes_on_them()
    {
        var s = Make(freeTrial: true, buyer: true, recorded: OnTheLure);
        s.Pond.Bag[1] = 50_000;
        s.Pond.Bag[BaitA] = 30;
        s.Pond.Bag[Lure] = 2;
        Begin(s);

        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Fishing));
        Assert.Equal(20, s.Pond.Bag[Lure]);
        Assert.Equal(50_000 - 18 * 300, s.Pond.Bag[1]);
        Assert.Single(s.Walk.Trips);
        Assert.Equal(Lure, s.Pond.CurrentBait);
    }

    [Fact]
    public void A_free_trial_with_enough_lures_does_not_shop()
    {
        var s = Make(freeTrial: true, buyer: true, recorded: OnTheLure);
        s.Pond.Bag[1] = 50_000;
        s.Pond.Bag[Lure] = HoleFishing.LowLures;
        Begin(s);

        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Fishing));
        Assert.Empty(s.Walk.Trips);
    }

    [Fact]
    public void A_paid_character_buys_lures_only_with_no_bait_of_the_holes_own()
    {
        var held = Make(buyer: true, recorded: OnTheLure);
        held.Pond.Bag[1] = 50_000;
        held.Pond.Bag[BaitB] = 5;
        Begin(held);
        Assert.True(Until(held, () => held.Run.State == HoleFishingState.Fishing));
        Assert.Empty(held.Walk.Trips);
        Assert.Equal(BaitB, held.Pond.CurrentBait);

        var none = Make(buyer: true, recorded: OnTheLure);
        none.Pond.Bag[1] = 50_000;
        Begin(none);
        Assert.True(Until(none, () => none.Run.State == HoleFishingState.Fishing));
        Assert.Equal(20, none.Pond.Bag[Lure]);
        Assert.Equal(Lure, none.Pond.CurrentBait);
    }

    [Fact]
    public void Lures_that_run_out_mid_run_are_bought_again_and_the_hole_fished_on()
    {
        var s = Make(freeTrial: true, buyer: true, recorded: OnTheLure);
        s.Pond.Bag[1] = 50_000;
        s.Pond.Bag[Lure] = 20;
        Begin(s);
        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 1));

        s.Pond.Bag[Lure] = 0;   // every one lost to failed hooks
        Assert.True(Until(s, () => s.Walk.Trips.Count == 1));
        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Fishing && s.Pond.Bag[Lure] == 20));
        Assert.Equal(2, s.Travel.Destinations.Count);   // back to the hole
    }

    [Fact]
    public void A_free_trial_that_cannot_afford_lures_fishes_on_the_holes_own_bait()
    {
        var s = Make(freeTrial: true, buyer: true, recorded: OnTheLure);
        s.Pond.Bag[1] = 100;
        s.Pond.Bag[BaitA] = 30;
        Begin(s);

        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Fishing));
        Assert.Equal(BaitA, s.Pond.CurrentBait);
        Assert.Contains(s.Pond.Logged, m => m.Contains("no lures bought"));
    }

    [Fact]
    public void Lures_in_the_saddlebag_come_out_before_any_are_bought()
    {
        var s = Make(freeTrial: true, buyer: true, saddlebag: true, recorded: OnTheLure);
        s.Pond.Bag[1] = 50_000;
        s.Saddle.Held.Add(new SaddleStack(4000, 3, Lure, 30));
        Begin(s);

        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Fishing));
        Assert.Equal(30, s.Pond.Bag[Lure]);
        Assert.Empty(s.Walk.Trips);       // nothing bought
        Assert.Equal(50_000, s.Pond.Bag[1]);
        Assert.Equal(Lure, s.Pond.CurrentBait);
    }

    [Fact]
    public void The_holes_own_bait_in_the_saddlebag_comes_out_and_is_fished_with()
    {
        var s = Make(buyer: true, saddlebag: true, recorded: OnTheLure);
        s.Pond.Bag[1] = 50_000;
        s.Saddle.Held.AddRange([new SaddleStack(4000, 0, BaitA, 99), new SaddleStack(4000, 1, 5111, 7)]);
        Begin(s);

        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Fishing));
        Assert.Equal(BaitA, s.Pond.CurrentBait);
        Assert.Equal(99, s.Pond.Bag[BaitA]);
        Assert.Single(s.Saddle.Held);     // what the hole does not take stays
        Assert.Empty(s.Walk.Trips);
    }

    [Fact]
    public void Without_the_best_bait_the_next_best_held_is_used_and_said()
    {
        var s = Make();
        s.Pond.Bag[BaitB] = 5;
        Begin(s);

        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Fishing));
        Assert.Equal(BaitB, s.Pond.CurrentBait);
        Assert.Contains(s.Pond.Logged, m => m.Contains($"item {BaitA} would suit it better"));
    }

    [Fact]
    public void With_no_bait_for_the_hole_it_does_not_go()
    {
        var s = Make();
        Begin(s);

        Assert.Equal(HoleFishingState.Faulted, s.Run.State);
        Assert.Contains($"it wants item {BaitA}", s.Run.Status);
        Assert.Empty(s.Travel.Destinations);
    }

    [Fact]
    public void When_the_bait_runs_out_the_next_held_one_goes_on_and_then_it_ends()
    {
        var s = Make();
        s.Pond.Bag[BaitA] = 5;
        s.Pond.Bag[BaitB] = 5;
        Begin(s);
        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 1));

        s.Pond.Bag[BaitA] = 0;
        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Fishing && s.Pond.CurrentBait == BaitB && s.Session.Casts > 0));

        s.Pond.Bag[BaitB] = 0;
        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Done));
        Assert.Contains($"out of item {BaitB}", s.Run.Status);
    }

    [Fact]
    public void Held_manuals_are_read_before_fishing_each_once()
    {
        var s = Make();
        s.Pond.Bag[BaitA] = 50;
        s.Pond.Bag[HoleFishing.Squadron.ItemId] = 3;
        s.Pond.Bag[HoleFishing.Revised.ItemId] = 2;
        s.Pond.ItemStatus[HoleFishing.Squadron.ItemId] = HoleFishing.Squadron.Status!.Value;
        Begin(s);

        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Fishing));
        Assert.Equal([HoleFishing.Squadron.ItemId, HoleFishing.Revised.ItemId], s.Pond.ItemsUsed);
        Assert.Equal(2, s.Pond.Bag[HoleFishing.Squadron.ItemId]);
        Assert.Equal(1, s.Pond.Bag[HoleFishing.Revised.ItemId]);
        Assert.Single(s.BigManualUses);
    }

    [Fact]
    public void A_manual_already_running_is_not_read_again()
    {
        // The Squadron one shows its status; the +150% one was used two hours ago, for 18.
        var s = Make(bigManualUsed: new DateTime(2026, 10, 22, 10, 0, 0, DateTimeKind.Utc));
        s.Pond.Bag[BaitA] = 50;
        s.Pond.Bag[HoleFishing.Squadron.ItemId] = 3;
        s.Pond.Bag[HoleFishing.Revised.ItemId] = 2;
        s.Pond.Statuses.Add(HoleFishing.Squadron.Status!.Value);
        Begin(s);

        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Fishing));
        Assert.Empty(s.Pond.ItemsUsed);
    }

    [Fact]
    public void A_manual_the_game_does_not_take_is_left_and_fishing_goes_on()
    {
        var s = Make();
        s.Pond.Bag[BaitA] = 50;
        s.Pond.Bag[HoleFishing.Squadron.ItemId] = 3;
        s.Pond.ItemStatus[HoleFishing.Squadron.ItemId] = HoleFishing.Squadron.Status!.Value;
        s.Pond.IgnoredItems.Add(HoleFishing.Squadron.ItemId);
        Begin(s, First, Second);

        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 1));
        s.Session.Amiss();
        Assert.True(Until(s, () => s.Travel.Destinations.Count == 2 && s.Run.State == HoleFishingState.Fishing));

        Assert.Equal([HoleFishing.Squadron.ItemId], s.Pond.ItemsUsed);   // not again at the second stand point
        Assert.Contains(s.Pond.Logged, m => m.Contains("did not take it"));
    }

    [Fact]
    public void Stop_after_cast_ends_without_moving_on()
    {
        var s = Make();
        s.Pond.Bag[BaitA] = 50;
        Begin(s, First, Second);
        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 1));

        s.Run.StopAfterCast();
        Assert.True(Until(s, () => s.Run.State == HoleFishingState.Done));
        Assert.Single(s.Travel.Destinations);
        Assert.Contains("stopped, as asked", s.Run.Status);
    }
}
