using System.Numerics;
using Demeter.Services.Fishing;
using Demeter.Services.Fishing.Ocean;
using Demeter.Services.Travel;
using Pond = Demeter.Tests.FishingRunTests.Pond;

namespace Demeter.Tests;

public class VoyageFisherTests
{
    private const uint Ragworm = 29714, Krill = 29715, PlumpWorm = 29716, Lure = HoleFishing.VersatileLure;
    private const uint Normal = 237, Spectral = 238;
    private const uint DayFish = 28937, KrillA = 28938, KrillB = 29723, SpectralFish = 29766, CommonFish = 29767, Starter = 29785;
    private const int Day = 1, Night = 3;

    private sealed class Boat : IOceanVoyageSource
    {
        public VoyageReading? Now { get; set; }
        public VoyageReading? Read() => Now;

        public void At(VoyageStatus status, int zone = 0, bool spectral = false, int time = Day)
            => Now = new VoyageReading(1, "Northern Strait of Merlthor", zone, $"stop {zone + 1}", status, spectral, Normal, Spectral, time);
    }

    /// <summary>Ariadne on the deck: it gets there (and the rail is then where a cast goes in), or finds no way.</summary>
    private sealed class Deck : ITravel
    {
        public bool NoWay { get; set; }
        public Action Arrived { get; set; } = () => { };

        /// <summary>Where the character stands; boarding leaves it mid-deck.</summary>
        public Vector3 Position { get; set; } = new(3.88f, 6.71f, -2.77f);
        public List<Vector3> Destinations { get; } = [];
        public TravelStatus Status { get; private set; }
        public string FailReason => NoWay ? "no path on the deck" : string.Empty;
        public TravelFailure Failure => NoWay ? TravelFailure.Point : TravelFailure.None;

        public void Begin(uint territoryId, Vector3 to, bool fly, bool land, float stopDistance = Traveller.PointStop, bool teleport = true)
        {
            Destinations.Add(to);
            Status = TravelStatus.Running;
        }

        public TravelStatus Tick()
        {
            if (Status != TravelStatus.Running)
                return Status;
            if (NoWay)
                return Status = TravelStatus.Failed;
            Position = Destinations[^1];
            Arrived();
            return Status = TravelStatus.Done;
        }

        public void Cancel() => Status = TravelStatus.Idle;
    }

    private sealed record Setup(VoyageFisher Fisher, FishSession Session, Pond Pond, Boat Boat, Func<bool> Mode);

    /// <summary>
    /// At the normal spot a 100-point fish bites on Ragworm by day, and two 30-point fish on Krill at
    /// any hour (and, with <paramref name="starter"/>, the Spectral fish on Plump Worm); in the spectral
    /// current a 200-point fish bites on Plump Worm, two to a Double Hook, and a 60-point one on Ragworm.
    /// </summary>
    private static Setup Make(bool inMode = true, bool freeTrial = false, Deck? deck = null, uint territory = 900,
        bool starter = false, IReadOnlyList<BiteTimes>? spectralBites = null, IReadOnlyList<Cordial>? cordials = null,
        Func<uint, bool>? knows = null)
    {
        var pond = new Pond();
        var catalog = new FishCatalog(
        [
            new FishInfo { Id = DayFish, Path = [Ragworm], Ocean = ["Day"], Points = 100, Bite = "Weak", MultiHook = [2, 2] },
            new FishInfo { Id = KrillA, Path = [Krill], Ocean = ["Day", "Sunset", "Night"], Points = 30, Bite = "Weak", MultiHook = [2, 2] },
            new FishInfo { Id = KrillB, Path = [Krill], Points = 30, Bite = "Weak", MultiHook = [2, 2] },
            new FishInfo { Id = Starter, Name = "Spectral Discus", Path = [PlumpWorm], Points = 50, Bite = "Legendary" },
            new FishInfo { Id = SpectralFish, Path = [PlumpWorm], Ocean = ["Always"], Points = 200, Bite = "Strong", MultiHook = [2, 2] },
            new FishInfo { Id = CommonFish, Path = [Ragworm], Ocean = ["Day", "Sunset", "Night"], Points = 60, Bite = "Strong", MultiHook = [2, 2] },
        ]);
        var session = new FishSession(pond, () => true, catalog, id => $"item {id}", knows ?? (_ => true), new FishScores(), () => 0, () => 0);
        var boat = new Boat();
        var mode = inMode;
        IReadOnlyList<uint> normal = starter ? [DayFish, KrillA, KrillB, Starter] : [DayFish, KrillA, KrillB];
        var fisher = new VoyageFisher(boat, pond, session, catalog,
            spot => spot == Normal ? normal : spot == Spectral ? [SpectralFish, CommonFish] : [],
            id => $"item {id}", () => mode, () => freeTrial,
            deck is null ? null : new FishStand(pond, deck, () => territory, () => deck.Position), () => territory,
            () => deck?.Position ?? Vector3.Zero,
            spot => spot == Spectral ? spectralBites ?? [] : [], cordials);
        foreach (var bait in new[] { Ragworm, Krill, PlumpWorm, Lure })
            pond.Script[bait] = new(Enumerable.Range(0, 200).Select(i => (bait == PlumpWorm ? SpectralFish : KrillA, 4.0 + i % 3)));
        return new Setup(fisher, session, pond, boat, () => mode);
    }

    /// <summary>Tick the fisher and its session as the plugin does, until the condition holds.</summary>
    private static bool Until(Setup s, Func<bool> done, int ticks = 2000)
    {
        for (var i = 0; i < ticks; i++)
        {
            if (done())
                return true;
            s.Fisher.Tick();
            if (s.Session.Busy)
                s.Session.Tick();
            s.Pond.Advance(0.5);
        }
        return done();
    }

    [Fact]
    public void Aboard_each_stop_is_fished_with_the_held_bait_worth_the_most_points_there()
    {
        var s = Make();
        s.Pond.Bag[Ragworm] = 50;
        s.Pond.Bag[Krill] = 50;
        s.Pond.CurrentBait = Krill;
        s.Boat.At(VoyageStatus.Fishing);

        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 3));
        Assert.Equal(Ragworm, s.Pond.CurrentBait);     // 100 points by day beat Krill's 60
        Assert.Equal(VoyageFisherState.Fishing, s.Fisher.State);
        Assert.DoesNotContain(FishSession.TripleHook, s.Pond.Actions);   // no GP spent outside a spectral current
        Assert.DoesNotContain(FishSession.DoubleHook, s.Pond.Actions);
    }

    [Fact]
    public void A_fish_of_another_time_of_day_does_not_count_for_its_bait()
    {
        var s = Make();
        s.Pond.Bag[Ragworm] = 50;
        s.Pond.Bag[Krill] = 50;
        s.Pond.CurrentBait = Ragworm;
        s.Boat.At(VoyageStatus.Fishing, time: Night);

        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 1));
        Assert.Equal(Krill, s.Pond.CurrentBait);
    }

    [Fact]
    public void A_spectral_current_changes_the_bait_after_the_cast_in_hand_and_spends_GP_on_every_bite()
    {
        var s = Make();
        s.Pond.Bag[Ragworm] = 50;
        s.Pond.Bag[PlumpWorm] = 50;
        s.Boat.At(VoyageStatus.Fishing);
        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 2));

        s.Boat.At(VoyageStatus.Fishing, spectral: true);
        Assert.True(Until(s, () => s.Pond.Hooked.Contains(SpectralFish)));
        Assert.Equal(PlumpWorm, s.Pond.CurrentBait);
        Assert.Contains(FishSession.TripleHook, s.Pond.Actions);   // 1,000 GP: Triple Hook first

        // GP gone: plain hooks, and the current over, back to Ragworm.
        s.Boat.At(VoyageStatus.Fishing);
        Assert.True(Until(s, () => s.Pond.CurrentBait == Ragworm && s.Fisher.State == VoyageFisherState.Fishing));
    }

    [Fact]
    public void Between_stops_the_rod_is_let_go_and_the_voyage_ends_with_everything_landed_counted()
    {
        var s = Make();
        s.Pond.Bag[Krill] = 99;
        s.Boat.At(VoyageStatus.Fishing);
        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 2));

        s.Boat.At(VoyageStatus.SwitchingZone);
        Assert.True(Until(s, () => !s.Session.Busy));
        Assert.Equal(VoyageFisherState.Waiting, s.Fisher.State);

        s.Boat.At(VoyageStatus.Fishing, zone: 1);
        var before = s.Pond.Hooked.Count;
        Assert.True(Until(s, () => s.Pond.Hooked.Count >= before + 2));

        s.Boat.At(VoyageStatus.Finished, zone: 2);
        Assert.True(Until(s, () => s.Fisher.State == VoyageFisherState.Done));
        Assert.Equal(s.Pond.Hooked.Count, s.Fisher.Landed.Values.Sum());
        Assert.Contains(s.Pond.Logged, m => m.Contains("the voyage is over"));

        // Off the boat: ready for the next voyage, and the catch can be sold.
        s.Boat.Now = null;
        s.Fisher.Tick();
        Assert.Equal(VoyageFisherState.Idle, s.Fisher.State);
        Assert.True(s.Fisher.TakeLanding());
        Assert.False(s.Fisher.TakeLanding());   // once
    }

    [Fact]
    public void Outside_the_Ocean_Fishing_mode_nothing_is_fished()
    {
        var s = Make(inMode: false);
        s.Pond.Bag[Krill] = 99;
        s.Boat.At(VoyageStatus.Fishing);

        Assert.False(Until(s, () => s.Pond.Actions.Count > 0, ticks: 100));
        Assert.Equal(VoyageFisherState.Idle, s.Fisher.State);
    }

    [Fact]
    public void The_Versatile_Lure_is_the_fallback_and_a_free_trial_fishes_it_first()
    {
        var paid = Make();
        paid.Pond.Bag[Krill] = 10;
        paid.Pond.Bag[Lure] = 10;
        paid.Boat.At(VoyageStatus.Fishing);
        Assert.True(Until(paid, () => paid.Pond.Hooked.Count >= 1));
        Assert.Equal(Krill, paid.Pond.CurrentBait);

        var trial = Make(freeTrial: true);
        trial.Pond.Bag[Krill] = 10;
        trial.Pond.Bag[Lure] = 10;
        trial.Boat.At(VoyageStatus.Fishing);
        Assert.True(Until(trial, () => trial.Pond.Hooked.Count >= 1));
        Assert.Equal(Lure, trial.Pond.CurrentBait);
    }

    [Fact]
    public void A_cast_that_does_not_go_in_asks_for_the_rail_and_is_tried_again()
    {
        var s = Make();
        s.Pond.Bag[Krill] = 99;
        s.Pond.NoWater = true;
        s.Boat.At(VoyageStatus.Fishing);

        Assert.True(Until(s, () => s.Fisher.Status.Contains("rail")));
        Assert.Contains(s.Pond.Logged, m => m.Contains("stand at the ship's rail"));

        s.Pond.NoWater = false;   // walked to the rail
        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 1));
    }

    [Fact]
    public void Off_the_rail_at_a_stops_first_cast_it_walks_to_the_rail_and_fishes()
    {
        var deck = new Deck();
        var s = Make(deck: deck);
        deck.Arrived = () => s.Pond.NoWater = false;
        s.Pond.Bag[Krill] = 99;
        s.Pond.NoWater = true;
        s.Boat.At(VoyageStatus.Fishing);

        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 1));
        Assert.Equal([new Vector3(6.98f, 5.24f, -17.20f)], deck.Destinations);
        Assert.Contains(s.Pond.Logged, m => m.Contains("walking to the rail"));
        Assert.DoesNotContain(s.Pond.Logged, m => m.Contains("stand at the ship's rail"));
    }

    [Fact]
    public void Off_the_rail_it_walks_there_before_the_first_cast_even_where_a_cast_would_go_in()
    {
        var deck = new Deck();
        var s = Make(deck: deck);
        s.Pond.Bag[Krill] = 99;
        s.Boat.At(VoyageStatus.Fishing);

        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 1));
        Assert.Single(deck.Destinations);
        Assert.Contains(s.Pond.Logged, m => m.Contains("walking to the rail before the first cast"));
    }

    [Fact]
    public void At_the_rail_a_refused_first_cast_is_the_stop_still_opening_not_the_rail()
    {
        var deck = new Deck { Position = new Vector3(6.5f, 5.24f, -16.8f) };   // stood there already
        var s = Make(deck: deck);
        s.Pond.Bag[Krill] = 99;
        s.Pond.NoWater = true;   // the stop's first seconds (live: refused six seconds in)
        s.Boat.At(VoyageStatus.Fishing);

        Assert.True(Until(s, () => s.Fisher.Status == "Waiting for the stop to take casts"));
        s.Pond.NoWater = false;
        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 1));
        Assert.Empty(deck.Destinations);
        Assert.DoesNotContain(s.Pond.Logged, m => m.Contains("stand at the ship's rail"));
    }

    [Fact]
    public void When_the_rail_cannot_be_walked_to_it_asks_for_it_once_a_stop()
    {
        var deck = new Deck { NoWay = true };
        var s = Make(deck: deck);
        s.Pond.Bag[Krill] = 99;
        s.Pond.NoWater = true;
        s.Boat.At(VoyageStatus.Fishing);

        Assert.True(Until(s, () => s.Fisher.Status == "Stand at the rail, facing the sea"));
        Until(s, () => false, 200);
        Assert.Single(deck.Destinations);   // walked for once this stop, not at every retry
        Assert.Single(s.Pond.Logged, m => m.Contains("stand at the ship's rail"));

        s.Pond.NoWater = false;   // stood there by hand
        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 1));
    }

    [Fact]
    public void On_a_boat_with_no_rail_point_known_it_only_asks_for_the_rail()
    {
        var deck = new Deck();
        var s = Make(deck: deck, territory: 1163);
        s.Pond.Bag[Krill] = 99;
        s.Pond.NoWater = true;
        s.Boat.At(VoyageStatus.Fishing);

        Assert.True(Until(s, () => s.Fisher.Status.Contains("rail")));
        Assert.Empty(deck.Destinations);
        Assert.Contains(s.Pond.Logged, m => m.Contains("stand at the ship's rail"));
    }

    [Fact]
    public void What_a_voyage_lands_goes_on_the_sell_list_as_it_lands()
    {
        var s = Make();
        var sellList = new Dictionary<uint, int>();
        s.Session.ForSaleLanded = (fish, amount) => sellList[fish] = sellList.GetValueOrDefault(fish) + amount;
        s.Pond.Bag[Krill] = 99;
        s.Boat.At(VoyageStatus.Fishing);
        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 3));

        s.Boat.At(VoyageStatus.Finished);
        Assert.True(Until(s, () => s.Fisher.State == VoyageFisherState.Done));
        Assert.Equal(s.Fisher.Landed, sellList);
    }

    [Fact]
    public void A_fish_here_session_from_the_fish_window_puts_nothing_on_the_sell_list()
    {
        var s = Make(inMode: false);
        var sold = 0;
        s.Session.ForSaleLanded = (_, amount) => sold += amount;
        s.Pond.Bag[Krill] = 99;
        s.Pond.CurrentBait = Krill;
        s.Session.Begin(new FishSessionRequest { RequestedBy = "Demeter's Fish window" });
        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 2));
        Assert.Equal(0, sold);
    }

    [Fact]
    public void A_cast_refused_after_casts_went_in_at_this_stop_is_the_stop_ending_not_the_rail()
    {
        var s = Make();
        s.Pond.Bag[Krill] = 99;
        s.Boat.At(VoyageStatus.Fishing);
        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 2));

        // The stop's time runs out: the game takes casts no more, though it still reads Fishing.
        s.Pond.NoWater = true;
        Assert.True(Until(s, () => s.Fisher.Status == "The stop is ending"));
        Assert.DoesNotContain(s.Pond.Logged, m => m.Contains("rail"));
    }

    [Fact]
    public void In_a_spectral_current_without_GP_for_Double_Hook_the_log_says_why()
    {
        var s = Make();
        s.Pond.Gp = 100;
        s.Pond.Bag[PlumpWorm] = 50;
        s.Boat.At(VoyageStatus.Fishing, spectral: true);
        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 1));
        Assert.Contains(s.Pond.Logged, m => m.Contains("plain Hook (100 GP: Double Hook needs 400)"));
    }

    /// <summary>Plump Worm at the spectral spot: the 60-point fish bites in 3–5 s, the 200-point one in 8–10 s.</summary>
    private static readonly BiteTimes[] PlumpBites =
    [
        new() { Fish = CommonFish, Bait = PlumpWorm, Count = 4, Min = 3, Max = 5 },
        new() { Fish = SpectralFish, Bait = PlumpWorm, Count = 2, Min = 8, Max = 10 },
    ];

    private static void Bites(Setup s, uint fish, double seconds)
        => s.Pond.Script[PlumpWorm] = new(Enumerable.Range(0, 200).Select(_ => (fish, seconds)));

    [Fact]
    public void In_a_spectral_current_a_bite_that_fits_only_an_everyday_fish_gets_a_plain_Hook()
    {
        var s = Make(spectralBites: PlumpBites);
        s.Pond.Bag[PlumpWorm] = 50;
        Bites(s, CommonFish, 4);
        s.Boat.At(VoyageStatus.Fishing, spectral: true);

        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 3));
        Assert.DoesNotContain(FishSession.TripleHook, s.Pond.Actions);
        Assert.DoesNotContain(FishSession.DoubleHook, s.Pond.Actions);
        Assert.Contains(s.Pond.Logged, m => m.Contains("fits item 29767: +60 points a Double Hook, under 150 — plain Hook"));
    }

    [Fact]
    public void In_a_spectral_current_a_bite_that_fits_the_fish_worth_it_gets_Triple_Hook()
    {
        var s = Make(spectralBites: PlumpBites);
        s.Pond.Bag[PlumpWorm] = 50;
        Bites(s, SpectralFish, 9);
        s.Boat.At(VoyageStatus.Fishing, spectral: true);

        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 1));
        Assert.Contains(FishSession.TripleHook, s.Pond.Actions);
    }

    [Fact]
    public void A_bite_no_record_fits_is_judged_by_what_it_could_be()
    {
        // Seconds no record fits: the 200-point fish or the 60-point one, +130 on average — plain Hook.
        var call = VoyageFisher.SpectralCall(Spectral, Day, PlumpWorm, 20, Tug.Unknown, Catalog(), FishAt, PlumpBites, id => $"item {id}");
        Assert.False(call.Worth);
        Assert.Contains("could be item 29766, item 29767: +130", call.Why);

        // Its tug tells them apart: only the 200-point fish tugs strong… both do here, so by the bait's road instead.
        var noRecords = VoyageFisher.SpectralCall(Spectral, Day, PlumpWorm, 20, Tug.Medium, Catalog(), FishAt, [], id => $"item {id}");
        Assert.True(noRecords.Worth);   // without records only the 200-point fish takes Plump Worm by its road
    }

    [Fact]
    public void A_Spectral_fish_is_never_worth_a_multi_hook()
    {
        var catalog = new FishCatalog([new FishInfo { Id = Starter, Name = "Spectral Discus", Path = [Krill], Points = 100, Bite = "Legendary" }]);
        var call = VoyageFisher.SpectralCall(Normal, Day, Krill, 5, Tug.Heavy, catalog, _ => [Starter], [], id => $"item {id}");
        Assert.False(call.Worth);
        Assert.True(VoyageFisher.IsSpectralFish(catalog.ById(Starter)));
    }

    private static FishCatalog Catalog() => new(
    [
        new FishInfo { Id = SpectralFish, Path = [PlumpWorm], Ocean = ["Always"], Points = 200, Bite = "Strong", MultiHook = [2, 2] },
        new FishInfo { Id = CommonFish, Path = [Ragworm], Ocean = ["Day", "Sunset", "Night"], Points = 60, Bite = "Strong", MultiHook = [2, 2] },
    ]);

    private static IReadOnlyList<uint> FishAt(uint spot) => spot == Spectral ? [SpectralFish, CommonFish] : [];

    [Fact]
    public void On_the_Indigo_boat_a_fish_worth_it_is_cast_for_again_with_Identical_Cast()
    {
        var s = Make(spectralBites: PlumpBites);
        s.Pond.MaxGp = s.Pond.Gp = 2000;
        s.Pond.Bag[PlumpWorm] = 50;
        Bites(s, SpectralFish, 9);
        s.Boat.At(VoyageStatus.Fishing, spectral: true);

        Assert.True(Until(s, () => s.Pond.Actions.Contains(FishSession.IdenticalCast) && s.Pond.Hooked.Count >= 2));
        var identical = s.Pond.Actions.IndexOf(FishSession.IdenticalCast);
        Assert.Contains(FishSession.TripleHook, s.Pond.Actions.Skip(identical));   // and its bite multi-hooked
    }

    [Fact]
    public void On_the_Ruby_boat_no_Identical_Cast_is_used()
    {
        var s = Make(territory: 1163, spectralBites: PlumpBites);
        s.Pond.MaxGp = s.Pond.Gp = 2000;
        s.Pond.Bag[PlumpWorm] = 50;
        Bites(s, SpectralFish, 9);
        s.Boat.At(VoyageStatus.Fishing, spectral: true);

        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 3));
        Assert.DoesNotContain(FishSession.IdenticalCast, s.Pond.Actions);
    }

    [Fact]
    public void Without_GP_enough_for_Identical_Cast_and_a_Double_Hook_after_it_none_is_used()
    {
        var s = Make(spectralBites: PlumpBites);
        s.Pond.Bag[PlumpWorm] = 50;   // 1,000 GP: Triple Hook leaves 300
        Bites(s, SpectralFish, 9);
        s.Boat.At(VoyageStatus.Fishing, spectral: true);

        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 3));
        Assert.DoesNotContain(FishSession.IdenticalCast, s.Pond.Actions);
    }

    private static readonly Cordial[] Cordials = [new(6141, "Cordial", 300), new(12669, "Hi-Cordial", 400), new(16911, "Watered Cordial", 150)];

    [Fact]
    public void In_a_spectral_current_short_of_a_Triple_Hook_a_cordial_goes_in_before_the_cast()
    {
        var s = Make(cordials: Cordials);
        s.Pond.Gp = 300;
        s.Pond.Bag[PlumpWorm] = 50;
        s.Pond.Bag[6141] = 1;
        s.Pond.Bag[12669] = 1;
        s.Boat.At(VoyageStatus.Fishing, spectral: true);

        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 1));
        Assert.Equal(12669u, s.Pond.ItemsUsed[0]);   // 300 + 400 reaches 700; a Cordial's 300 would not
        Assert.Contains(s.Pond.Logged, m => m.Contains("Hi-Cordial — 300 GP + 400 for the spectral current"));
    }

    [Fact]
    public void Before_Double_Hook_is_learned_no_cordial_is_used()
    {
        var s = Make(cordials: Cordials, knows: action => action is not (FishSession.DoubleHook or FishSession.TripleHook));
        s.Pond.Gp = 300;
        s.Pond.Bag[PlumpWorm] = 50;
        s.Pond.Bag[12669] = 1;
        s.Boat.At(VoyageStatus.Fishing, spectral: true);

        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 2));
        Assert.Empty(s.Pond.ItemsUsed);
    }

    [Fact]
    public void Outside_a_spectral_current_no_cordial_is_used()
    {
        var s = Make(cordials: Cordials);
        s.Pond.Gp = 300;
        s.Pond.Bag[Krill] = 50;
        s.Pond.Bag[12669] = 1;
        s.Boat.At(VoyageStatus.Fishing);

        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 2));
        Assert.Empty(s.Pond.ItemsUsed);
    }

    [Theory]
    [InlineData(300, 700, 12669u)]   // only the Hi-Cordial reaches it
    [InlineData(450, 700, 6141u)]    // the Cordial is enough: the Hi-Cordial kept
    [InlineData(600, 700, 16911u)]   // a Watered Cordial is enough
    [InlineData(100, 700, 12669u)]   // none reaches it: the biggest
    public void The_smallest_cordial_that_reaches_a_Triple_Hook_is_chosen(int gp, int target, uint expected)
        => Assert.Equal(expected, VoyageFisher.ChooseCordial(gp, target, Cordials)!.ItemId);

    [Fact]
    public void With_GP_enough_no_cordial_is_chosen()
        => Assert.Null(VoyageFisher.ChooseCordial(700, 700, Cordials));

    [Fact]
    public void Until_a_current_comes_the_Spectral_fishs_bait_goes_on_and_after_it_the_best_points_bait()
    {
        var s = Make(starter: true);
        s.Pond.Bag[Ragworm] = 50;
        s.Pond.Bag[Krill] = 50;
        s.Pond.Bag[PlumpWorm] = 50;
        s.Boat.At(VoyageStatus.Fishing);
        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 1));
        Assert.Equal(PlumpWorm, s.Pond.CurrentBait);   // the Spectral Discus's, over Ragworm's 100 points
        Assert.Contains(s.Pond.Logged, m => m.Contains("on for the Spectral fish"));

        s.Boat.At(VoyageStatus.Fishing, spectral: true);
        Assert.True(Until(s, () => s.Pond.Actions.Contains(FishSession.TripleHook)));

        s.Boat.At(VoyageStatus.Fishing);   // the current over: no second one comes here
        Assert.True(Until(s, () => s.Pond.CurrentBait == Ragworm && s.Fisher.State == VoyageFisherState.Fishing));
    }

    [Fact]
    public void The_Spectral_fishs_bait_is_fished_for_again_at_the_next_stop()
    {
        var s = Make(starter: true);
        s.Pond.Bag[Ragworm] = 50;
        s.Pond.Bag[Krill] = 50;
        s.Pond.Bag[PlumpWorm] = 50;
        s.Boat.At(VoyageStatus.Fishing, spectral: true);
        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 1));

        s.Boat.At(VoyageStatus.SwitchingZone);
        Assert.True(Until(s, () => !s.Session.Busy));
        s.Boat.At(VoyageStatus.Fishing, zone: 1);
        Assert.True(Until(s, () => s.Pond.CurrentBait == PlumpWorm && s.Fisher.State == VoyageFisherState.Fishing));
    }

    [Fact]
    public void Demeters_stop_leaves_the_rest_of_the_voyage_alone()
    {
        var s = Make();
        s.Pond.Bag[Krill] = 99;
        s.Boat.At(VoyageStatus.Fishing);
        Assert.True(Until(s, () => s.Pond.Hooked.Count >= 1));

        s.Fisher.Cancel();
        Assert.False(s.Session.Busy);
        var casts = s.Pond.Actions.Count(a => a == FishingRun.Cast);
        Assert.False(Until(s, () => s.Pond.Actions.Count(a => a == FishingRun.Cast) > casts, ticks: 100));
        Assert.Equal(VoyageFisherState.Done, s.Fisher.State);

        s.Boat.Now = null;
        s.Fisher.Tick();
        Assert.False(s.Fisher.TakeLanding());   // stopped: nothing is sold by itself
    }
}
