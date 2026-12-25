using System.Numerics;
using Demeter.Services.Gathering;
using Demeter.Services.Travel;

namespace Demeter.Tests;

public class GatherRunnerTests
{
    /// <summary>A node that yields one collectable per pass and then moves on.</summary>
    private sealed class World : IGatherWorld
    {
        public DateTime UtcNow { get; set; } = new(2026, 8, 21, 12, 0, 0, DateTimeKind.Utc);
        public uint TerritoryId { get; set; } = 1187;
        public Vector3 PlayerPosition { get; set; }
        public bool IsOccupied { get; set; }
        public bool IsJumping { get; set; }
        public List<string> Log { get; } = [];
        public uint CurrentClassJob { get; set; } = 16;
        public HashSet<uint> HasGearsetFor { get; } = [16, 17];
        public int Switches { get; private set; }

        /// <summary>So many changes of class the game takes and never carries out, as it does while busy.</summary>
        public int SwitchesDropped { get; set; }
        public bool IsMounted { get; set; }
        public int Dismounts { get; private set; }

        /// <summary>A gearset being made over this many ticks, then the class it was for; or a failure.</summary>
        public int GearUpTicks { get; set; } = -1;
        public string GearUpFails { get; set; } = string.Empty;
        private uint _gearingFor;
        public bool GearingUp
        {
            get
            {
                if (_gearingFor == 0 || GearUpTicks <= 0) return false;
                if (--GearUpTicks > 0) return true;
                if (GearUpFails.Length == 0) { CurrentClassJob = _gearingFor; HasGearsetFor.Add(_gearingFor); }
                return false;
            }
        }
        public string GearUpFailure => _gearingFor != 0 && GearUpTicks == 0 ? GearUpFails : string.Empty;

        public bool EquipGearsetFor(uint classJobId, out string reason)
        {
            if (!HasGearsetFor.Contains(classJobId))
            {
                if (GearUpTicks > 0)
                {
                    _gearingFor = classJobId;
                    reason = string.Empty;
                    return true;
                }
                reason = $"no gearset for class {classJobId}";
                return false;
            }
            Switches++;
            if (Switches > SwitchesDropped) CurrentClassJob = classJobId;
            reason = string.Empty;
            return true;
        }

        public void Dismount() { Dismounts++; IsMounted = false; }
        public bool IsInFlight { get; set; }

        public HashSet<uint> Spawned { get; } = [];
        public int Held { get; set; }
        public bool NodeOpen { get; private set; }

        /// <summary>The list takes a moment to appear after gathering begins, as it does in game.</summary>
        public TimeSpan WindowDelay { get; set; } = TimeSpan.Zero;
        private DateTime _openedAt;
        // A plain node's list hides while each gather plays, as the real one does.
        public bool ItemListOpen => NodeOpen && !ShutsAtOnce && UtcNow - _openedAt >= WindowDelay && !(PlainNode && ExecutingAction);

        /// <summary>The game begins gathering, then shuts it before any list shows, and the node stays up.</summary>
        public bool ShutsAtOnce { get; set; }

        /// <summary>And plays a gather action for a moment first, as the real refusal does.</summary>
        public bool ActsBeforeShutting { get; set; }
        private int _shutIn;
        // A plain gather's action outlasts the press by a tick, as the real one outlasts it by frames.
        private int _actionLeft;
        private bool _actionForced;
        public bool ExecutingAction { get => _actionForced || _actionLeft > 0; set => _actionForced = value; }
        public CollectableState? Collectable { get; private set; }
        public List<uint> Actions { get; } = [];

        /// <summary>Attempts left before this node is worked out.</summary>
        public int Integrity { get; set; } = 4;

        /// <summary>What the window prints under the action buttons.</summary>
        public int ScourYield { get; set; } = 450;
        public int MeticulousYield { get; set; } = 400;

        public int CollectableCount(uint itemId, int minimumCollectability) => Held;
        public bool IsDataIdSpawned(uint dataId) => Spawned.Contains(dataId);

        /// <summary>Where the node really is. Unset means it sits on the recorded spot.</summary>
        public Dictionary<uint, Vector3> NodeAt { get; } = new();
        public Vector3? PositionOfDataId(uint dataId)
            => Spawned.Contains(dataId) ? NodeAt.GetValueOrDefault(dataId, PlayerPosition) : null;

        /// <summary>Nodes that are up. Spawned but not here means loaded and spent.</summary>
        public HashSet<uint> Up { get; } = [];

        public (uint NodeId, Vector3 Position, float Distance)? NearestLiveNode(IReadOnlyCollection<uint> nodeIds)
        {
            (uint Id, Vector3 Pos, float D)? best = null;
            foreach (var id in nodeIds)
            {
                if (!Up.Contains(id) || PositionOfDataId(id) is not { } at) continue;
                var d = Vector3.Distance(at, PlayerPosition);
                if (best is null || d < best.Value.D) best = (id, at, d);
            }
            return best is { } b ? (b.Id, b.Pos, b.D) : null;
        }
        public float? DistanceToDataId(uint dataId)
            => PositionOfDataId(dataId) is { } where ? Vector3.Distance(where, PlayerPosition) : null;
        public void FaceDataId(uint dataId) => Log.Add($"face {dataId}");

        /// <summary>Where the node genuinely is; a leftover elsewhere will not open.</summary>
        public Vector3? OpensAt { get; set; }

        /// <summary>How near <see cref="OpensAt"/> the game wants you before it opens.</summary>
        public float OpensWithin { get; set; } = 5f;

        /// <summary>The window stays up after the last collect, as a real node's does.</summary>
        public bool HoldWindowOpen { get; set; }

        /// <summary>A regular node: rows gather directly and no collectable window ever opens.</summary>
        public bool PlainNode { get; set; }

        public int Interacts { get; private set; }

        /// <summary>Clicks the game takes and does nothing with, as one right after landing can be.</summary>
        public int LostClicks { get; set; }

        public bool TryInteractWithDataId(uint dataId)
        {
            Interacts++;
            if (LostClicks > 0) { LostClicks--; return true; }
            if (!Spawned.Contains(dataId)) return false;
            if (OpensAt is { } real && Vector3.Distance(real, PlayerPosition) > OpensWithin) return false;
            NodeOpen = true;
            _openedAt = UtcNow;
            if (ShutsAtOnce && ActsBeforeShutting) { _shutIn = 3; _actionLeft = 3; return true; }
            if (ShutsAtOnce) { _shutIn = 2; return true; }
            // Only once the list has had time to appear, as the real one does.
            if (!PlainNode && WindowDelay == TimeSpan.Zero)
                Collectable = new CollectableState(0, 600, Integrity, 800, false, 0, ScourYield, MeticulousYield);
            return true;
        }

        public int SlotPicks { get; private set; }

        private readonly HashSet<uint> _fired = [];
        public int Forgets { get; private set; }

        /// <summary>What the node offers; null means whatever is asked for.</summary>
        public HashSet<uint>? Offers { get; set; }
        /// <summary>A hidden item's row, which Luck adds to <see cref="Offers"/>.</summary>
        public uint? HiddenRow { get; set; }
        public IReadOnlyList<uint> NodeItems => ItemListOpen && Offers is { } o ? o.ToList() : [];
        public List<uint> Pressed { get; } = [];

        /// <summary>Presses the game lets drop without a word.</summary>
        public int LostPresses { get; set; }

        public bool SelectSlotFor(uint itemId)
        {
            if (!ItemListOpen) return false;
            if (Offers is { } offers && !offers.Contains(itemId)) return false;
            // The real window's guard: one press per item until the runner forgets it.
            if (!_fired.Add(itemId)) return false;
            SlotPicks++;
            Pressed.Add(itemId);
            if (LostPresses > 0) { LostPresses--; return true; }
            if (PlainNode)
            {
                if (Offers is null || itemId == 44850) Held += 1 + _yieldBonus + _nextBonus;
                _nextBonus = 0;
                Statuses.Remove(825);
                Statuses.Remove(1802);
                Integrity--;
                _actionLeft = 2;   // the gathering action plays through the next tick
                if (Integrity <= 0) { NodeOpen = false; Spawned.Clear(); _yieldBonus = 0; Statuses.Remove(219); }
                return true;
            }
            Collectable = new CollectableState(0, 600, Integrity, 800, false, 0, ScourYield, MeticulousYield);
            return true;
        }

        /// <summary>The buffs on the character. Truth is on unless a test takes it off.</summary>
        public HashSet<uint> Statuses { get; } = [221, 222];
        public bool HasStatus(uint statusId) => Statuses.Contains(statusId);

        /// <summary>The game refuses Truth, whatever is pressed.</summary>
        public bool TruthRefused { get; set; }

        public int Gp { get; set; }

        /// <summary>Extra items each gather gives while a yield buff is on.</summary>
        private int _yieldBonus;

        /// <summary>Extra items the next gather gives: The Twelve's Bounty and The Giving Land.</summary>
        private int _nextBonus;
        public HashSet<uint> OnCooldown { get; } = [];
        public bool OffCooldown(uint actionId) => !OnCooldown.Contains(actionId);

        public bool UseAction(uint actionId)
        {
            Actions.Add(actionId);
            if (actionId is 221 or 238) // Truth of Forests, Truth of Mountains: a toggle
            {
                if (IsMounted || TruthRefused) return false;
                var status = actionId == 221 ? 221u : 222u;
                if (!Statuses.Remove(status)) Statuses.Add(status);
                return true;
            }
            if (actionId is 280 or 282) // The Twelve's Bounty
            {
                Gp -= 150;
                _nextBonus += 3;
                Statuses.Add(825);
                return true;
            }
            if (actionId is 4589 or 4590) // The Giving Land
            {
                if (!OnCooldown.Add(actionId)) return false;
                Gp -= 200;
                _nextBonus += 5;
                Statuses.Add(1802);
                return true;
            }
            if (actionId is 4081 or 4095) // Luck of the Mountaineer, Luck of the Pioneer
            {
                Gp -= 200;
                if (HiddenRow is { } row) Offers?.Add(row);
                _actionLeft = 1;
                return true;
            }
            if (actionId is 222 or 224 or 239 or 241) // Blessed Harvest, King's Yield, and their IIs
            {
                var two = actionId is 224 or 241;
                Gp -= two ? 500 : 400;
                _yieldBonus = two ? 2 : 1;
                Statuses.Add(219);
                _actionLeft = 1;
                return true;
            }
            if (actionId is 218 or 220 or 294 or 235 or 237 or 295) // Field Mastery, Sharp Vision
            {
                Gp -= actionId is 218 or 235 ? 50 : actionId is 220 or 237 ? 100 : 250;
                _actionLeft = 1;
                return true;
            }
            var state = Collectable!.Value;
            if (actionId is 240 or 815) // Collect
            {
                Held++;
                Integrity--;
                if (Integrity <= 0 && !HoldWindowOpen) { NodeOpen = false; Collectable = null; Spawned.Clear(); }
                else Collectable = state with { Collectability = 0, IntegrityLeft = Integrity, ScrutinyUsed = false };
                return true;
            }
            if (actionId is 22185 or 22189) // Scrutiny
            {
                Collectable = state with { ScrutinyUsed = true, Gp = state.Gp - 200 };
                return true;
            }
            Integrity--;
            var raise = actionId is 22184 or 22188 ? MeticulousYield : ScourYield;
            Collectable = state with { Collectability = state.Collectability + raise, IntegrityLeft = Integrity };
            return true;
        }

        public int Stops { get; private set; }
        public void StopMoving() => Stops++;
        public string Conditions => IsMounted ? "Mounted" : "NormalConditions";
        public int Described { get; private set; }
        public void DescribeOpenWindow() => Described++;
        public void ForgetSlotAttempts() { _fired.Clear(); Forgets++; }
        public void CloseNode()
        {
            if (HoldWindowOpen) return; // the game refuses while an action is mid-play
            if (AsksBeforeLeaving) { LeavePromptUp = true; return; }
            NodeOpen = false;
            Collectable = null;
        }

        /// <summary>A node with gathers left: closing it asks first, with a tick box before Yes.</summary>
        public bool AsksBeforeLeaving { get; set; }
        public bool LeavePromptUp { get; private set; }
        public int LeavesConfirmed { get; private set; }
        public bool ConfirmLeavingNode()
        {
            if (!LeavePromptUp) return false;
            LeavePromptUp = false;
            LeavesConfirmed++;
            NodeOpen = false;
            Collectable = null;
            return true;
        }
        void IGatherWorld.Log(string message) => Log.Add(message);

        /// <summary>Actions this character has not learned, with the reason the catalogue would give.</summary>
        public Dictionary<uint, string> Unlearned { get; } = new();
        public int? Chance { get; set; }
        int? IGatherWorld.GatheringChance(uint itemId) => Chance;
        string? IGatherWorld.WhyCannotUse(uint actionId) => Unlearned.GetValueOrDefault(actionId);

        public void Advance(double seconds)
        {
            UtcNow = UtcNow.AddSeconds(seconds);
            if (_actionLeft > 0) _actionLeft--;
            if (_shutIn > 0 && --_shutIn == 0) NodeOpen = false;   // up for a tick, as the game's flag is
        }
    }

    private static GatheringTarget Target(params Vector3[] spawns)
        => new(ItemId: 44850, NodeId: 34838, TerritoryId: 1187, ClassJobId: 16, Level: 90, Spawns: spawns);

    private static (GatherRunner Runner, World World) Ready(GatheringTarget target)
    {
        var world = new World();
        var fake = new FakeTravelWorld { TerritoryId = 1187, ArriveOnMove = true };
        var runner = new GatherRunner(world, new Traveller(fake));
        world.PlayerPosition = target.Spawns[0];
        fake.PlayerPosition = target.Spawns[0];
        world.Spawned.Add(target.NodeId);
        world.Up.Add(target.NodeId);
        return (runner, world);
    }

    /// <summary>Ariadne's every move ends here, as near the node as the mesh goes.</summary>
    private static (GatherRunner Runner, World World, FakeTravelWorld Fake) Short(GatheringTarget target, Vector3 meshEnds)
    {
        var world = new World { PlayerPosition = meshEnds };
        var fake = new FakeTravelWorld { TerritoryId = 1187, ArriveOnMove = true, ResultOnArrive = "closest reachable point", PlayerPosition = meshEnds };
        var runner = new GatherRunner(world, new Traveller(fake));
        world.Spawned.Add(target.NodeId);
        world.Up.Add(target.NodeId);
        world.NodeAt[target.NodeId] = target.Spawns[0];
        return (runner, world, fake);
    }

    private static void Run(GatherRunner runner, World world, int ticks = 200)
    {
        for (var i = 0; i < ticks && runner.State is not (GatherRunState.Done or GatherRunState.Faulted); i++)
        {
            runner.Tick();
            world.Advance(1.5);
        }
    }

    [Fact]
    public void It_works_a_node_until_the_bag_holds_enough()
    {
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        runner.Begin(target, count: 1, minimumCollectability: 600);
        Run(runner, world);

        Assert.Equal(GatherRunState.Done, runner.State);
        Assert.True(world.Held >= 1);

        // GatherBuddy's shape: Scrutiny opens the push, Meticulous raises and finishes, and the
        // Collect banks it the moment the bar clears.
        Assert.Equal(22185u, world.Actions[0]);
        Assert.Contains(22184u, world.Actions);
        Assert.Contains(240u, world.Actions);
    }

    [Fact]
    public void A_plain_item_is_gathered_by_pressing_its_row_with_no_collectable_window()
    {
        // Quest gathers: Sweet Marjoram wants three of a plain item. Each press of the row is
        // one in the bag, and waiting for a collectable window that never comes must not send
        // the run away from a working node.
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.PlainNode = true;
        world.Integrity = 5;
        runner.Begin(target, count: 3, minimumCollectability: 0);
        Run(runner, world);

        Assert.Equal(GatherRunState.Done, runner.State);
        Assert.Equal(5, world.Held);                                   // three asked for, and the node gathered out
        Assert.Equal(5, world.SlotPicks);
        Assert.True(world.Forgets >= 2, "the once-per-item guard was never lifted between presses");
        Assert.Empty(world.Actions);   // no rotation on a plain node
        Assert.DoesNotContain(world.Log, m => m.Contains("collectable window did not open"));
        Assert.DoesNotContain(world.Log, m => m.Contains("has no item"));   // the Cedarwood loop: refused press read as an empty node
    }

    /// <summary>
    /// Grade 3 Shroud Topsoil's unspoiled node: one topsoil, then the row is gone and the node
    /// still holds five attempts and a Dark Matter Cluster at 100%. Those go on the cluster rather
    /// than being walked away from.
    /// </summary>
    [Fact]
    public void When_the_item_runs_out_the_rest_of_the_node_goes_on_dark_matter_clusters()
    {
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.PlainNode = true;
        world.Integrity = 6;
        world.Offers = [44850, 10335];
        runner.Begin(target, count: 10, minimumCollectability: 0);

        for (var i = 0; i < 12 && world.Pressed.Count < 1; i++) { runner.Tick(); world.Advance(1.5); }
        world.Offers = [10335];                                         // the item row is spent
        for (var i = 0; i < 40 && world.NodeOpen; i++) { runner.Tick(); world.Advance(1.5); }

        Assert.Equal(44850u, world.Pressed[0]);
        Assert.Equal(5, world.Pressed.Count(p => p == 10335));        // the node's other five attempts
        Assert.Contains(world.Log, m => m.Contains("spending the rest of it on item 10335"));
    }

    /// <summary>
    /// Mythrite Ore at Gorgagne Holding: a hidden item, its row only sometimes on the node. Not
    /// showing, Luck of the Mountaineer brings it out before anything is gathered — the run used to
    /// spend the node on its other ores, go round its one spot twice and give the item up.
    /// </summary>
    [Fact]
    public void A_hidden_item_not_showing_is_revealed_with_luck_and_gathered()
    {
        var target = Target(new Vector3(10, 0, 10)) with { Hidden = true };
        var (runner, world) = Ready(target);
        world.PlainNode = true;
        world.Integrity = 4;
        world.Gp = 600;
        world.Offers = [12551, 12559];
        world.HiddenRow = 44850;
        runner.Begin(target, count: 4, minimumCollectability: 0);
        Run(runner, world);

        Assert.Equal(GatherRunState.Done, runner.State);
        Assert.Equal(1, world.Actions.Count(a => a == 4081));
        Assert.Equal(4, world.Held);
        Assert.DoesNotContain(world.Pressed, p => p != 44850);         // nothing spent on the other ores
        Assert.Contains(world.Log, m => m.Contains("Luck of the Mountaineer"));
    }

    [Fact]
    public void A_hidden_item_already_showing_is_gathered_without_luck()
    {
        var target = Target(new Vector3(10, 0, 10)) with { Hidden = true };
        var (runner, world) = Ready(target);
        world.PlainNode = true;
        world.Integrity = 4;
        world.Gp = 600;
        world.Offers = [12551, 12559, 44850];
        runner.Begin(target, count: 4, minimumCollectability: 0);
        Run(runner, world);

        Assert.Equal(GatherRunState.Done, runner.State);
        Assert.DoesNotContain(4081u, world.Actions);
        Assert.Equal(600, world.Gp);
    }

    [Fact]
    public void A_hidden_item_with_no_luck_learned_says_so_and_spends_the_node_as_before()
    {
        var target = Target(new Vector3(10, 0, 10)) with { Hidden = true };
        var (runner, world) = Ready(target);
        world.PlainNode = true;
        world.Integrity = 4;
        world.Gp = 600;
        world.Offers = [12551];
        world.HiddenRow = 44850;
        world.Unlearned[4081] = "needs Lv 55";
        runner.Begin(target, count: 4, minimumCollectability: 0);
        for (var i = 0; i < 20 && world.Pressed.Count < 1; i++) { runner.Tick(); world.Advance(1.5); }

        Assert.DoesNotContain(4081u, world.Actions);
        Assert.Contains(world.Log, m => m.Contains("Luck of the Mountaineer would reveal it, but needs Lv 55"));
        Assert.Equal(12551u, world.Pressed[0]);
    }

    [Fact]
    public void A_hidden_item_on_a_node_whose_eight_rows_are_full_is_not_looked_for_with_luck()
    {
        // A Timeworn Dragonskin Map showing in the hidden row and seven ores besides: Luck had
        // nowhere to put the item and spent 200 GP for nothing.
        var target = Target(new Vector3(10, 0, 10)) with { Hidden = true };
        var (runner, world) = Ready(target);
        world.PlainNode = true;
        world.Integrity = 4;
        world.Gp = 600;
        world.Offers = [17558, 12551, 12552, 12553, 5, 12554, 12555, 12556];
        world.HiddenRow = 44850;
        runner.Begin(target, count: 4, minimumCollectability: 0);
        for (var i = 0; i < 20 && world.Pressed.Count < 1; i++) { runner.Tick(); world.Advance(1.5); }

        Assert.DoesNotContain(4081u, world.Actions);
        Assert.Equal(600, world.Gp);
        Assert.Contains(world.Log, m => m.Contains("rows are full"));
        Assert.NotEmpty(world.Pressed);                                  // the node is spent as before
    }

    /// <summary>A timed node's spots are looked at once: nothing up at any of them means it was worked this window.</summary>
    [Fact]
    public void A_timed_node_that_is_not_up_is_looked_for_once_round_not_twice()
    {
        var spots = new[] { new Vector3(10, 0, 10), new Vector3(200, 0, 10), new Vector3(10, 0, 200) };
        var target = Target(spots) with { Timed = true };
        var (runner, world) = Ready(target);
        world.Up.Clear();                                               // spent
        runner.Begin([target], count: 5, minimumCollectability: 0);
        Run(runner, world, 400);

        Assert.Equal(GatherRunState.Faulted, runner.State);
        Assert.Contains("worked already this window", runner.FailReason);
        Assert.Equal(3, world.Log.Count(m => m.Contains("nothing up here") || m.Contains("could not be reached") || m.Contains("took too long")));
    }

    [Theory]
    [InlineData(16u, 600, 241u)]   // Miner: King's Yield II
    [InlineData(17u, 600, 224u)]   // Botanist: Blessed Harvest II
    [InlineData(17u, 450, 222u)]   // not the GP for II: Blessed Harvest
    public void A_timed_node_is_worked_with_the_yield_buff_the_GP_allows(uint job, int gp, uint expected)
    {
        // A timed node is the one node of its window, so each of its gathers is made to count.
        var target = Target(new Vector3(10, 0, 10)) with { ClassJobId = job, Timed = true };
        var (runner, world) = Ready(target);
        world.CurrentClassJob = job;
        world.PlainNode = true;
        world.Gp = gp;
        runner.Begin(target, count: 99, minimumCollectability: 0);
        Run(runner, world);

        Assert.Equal(expected, Assert.Single(world.Actions));              // once a node, and before its first gather
        Assert.Equal(4 * (expected is 224 or 241 ? 3 : 2), world.Held);
        Assert.Contains(world.Log, l => l.Contains("GP"));
    }

    [Theory]
    [InlineData(17u, 62, 400, 294u)]    // 15 more is still short of 80: Field Mastery III
    [InlineData(17u, 66, 400, 220u)]    // the cheapest that reaches 80
    [InlineData(16u, 76, 400, 235u)]    // a Miner's is Sharp Vision
    [InlineData(17u, 62, 200, 220u)]    // not the GP for III: the best there is
    [InlineData(17u, 80, 400, 0u)]      // good enough already
    [InlineData(17u, 0, 400, 0u)]       // nothing raises 0%
    [InlineData(17u, 62, 40, 0u)]       // no GP
    public void A_leve_node_with_a_poor_chance_is_given_the_buff_that_makes_it_good(uint job, int chance, int gp, uint expected)
    {
        var target = Target(new Vector3(10, 0, 10)) with { ClassJobId = job };
        var (runner, world) = Ready(target);
        world.CurrentClassJob = job;
        world.PlainNode = true;
        world.Gp = gp;
        world.Chance = chance;
        runner.Begin([target], 99, 0, raiseChance: true);
        Run(runner, world);

        Assert.Equal(expected == 0 ? [] : [expected], world.Actions);      // once a node
        Assert.Equal(4, world.Held);                                       // and it is gathered either way
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]       // dead both times: on to the next
    public void A_row_press_that_is_lost_is_made_once_more_before_the_node_is_left(int lost, bool left)
    {
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.PlainNode = true;
        world.LostPresses = lost;
        runner.Begin(target, count: 4, minimumCollectability: 0);
        Run(runner, world);
        Assert.Equal(left, world.Log.Any(m => m.Contains("did not respond; trying the next")));
        Assert.Equal(1, world.Log.Count(m => m.Contains("pressing it again")));
        if (!left) Assert.Equal(4, world.Held);
    }

    [Fact]
    public void An_ordinary_node_keeps_its_GP_however_poor_the_chance()
    {
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.PlainNode = true;
        world.Gp = 900;
        world.Chance = 62;
        runner.Begin(target, count: 4, minimumCollectability: 0);
        Run(runner, world);
        Assert.Empty(world.Actions);
    }

    [Theory]
    [InlineData(0x3EFFFFFFu, 0, 62)]    // Bleeding Them Dry
    [InlineData(0xFF3FFFFFu, 5, 63)]    // Nature Calls
    [InlineData(0xFF646464u, 3, 100)]   // an ordinary node
    [InlineData(0xFF646464u, 0, null)]  // its empty slot
    public void A_slots_chance_is_its_byte_of_the_windows_packed_value(uint packed, int slot, int? chance)
        => Assert.Equal(chance, GameGatherWorld.ChanceOf(packed, slot));

    [Fact]
    public void The_yield_buff_is_for_timed_nodes_and_only_what_is_learned_and_affordable()
    {
        var plain = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(plain);
        world.PlainNode = true;
        world.Gp = 900;
        runner.Begin(plain, count: 4, minimumCollectability: 0);
        Run(runner, world);
        Assert.Empty(world.Actions);                                       // an ordinary node: the GP is kept
        Assert.Equal(4, world.Held);

        var timed = plain with { Timed = true };
        (runner, world) = Ready(timed);
        world.PlainNode = true;
        world.Gp = 300;                                                    // not enough for either
        runner.Begin(timed, count: 4, minimumCollectability: 0);
        Run(runner, world);
        Assert.Empty(world.Actions);
        Assert.Equal(4, world.Held);

        (runner, world) = Ready(timed);
        world.PlainNode = true;
        world.Gp = 900;
        world.Unlearned[241] = "King's Yield II needs level 40";
        runner.Begin(timed, count: 99, minimumCollectability: 0);
        Run(runner, world);
        Assert.Equal(239u, Assert.Single(world.Actions));                  // King's Yield, which it has
    }

    [Fact]
    public void Crystals_are_gathered_with_the_Giving_Land_when_it_is_up_and_the_Twelves_Bounty_every_time()
    {
        // The two stack. The Giving Land has a three-minute recast, so it lands on one gather a
        // node; the Twelve's Bounty goes on every gather the GP will pay for.
        var target = Target(new Vector3(10, 0, 10)) with { ItemId = 8 };   // Fire Crystal
        var (runner, world) = Ready(target);
        world.PlainNode = true;
        world.Gp = 700;
        runner.Begin(target, count: 99, minimumCollectability: 0);
        Run(runner, world);

        Assert.Equal([4589u, 280, 280, 280], world.Actions);              // 200 + 150 × 3, then 50 GP: not enough
        Assert.Equal(4 + 5 + 3 * 3, world.Held);
    }

    [Fact]
    public void A_Botanist_under_74_has_the_Twelves_Bounty_alone_and_other_items_get_neither()
    {
        var crystal = Target(new Vector3(10, 0, 10)) with { ItemId = 4, ClassJobId = 17 };   // Wind Shard
        var (runner, world) = Ready(crystal);
        world.CurrentClassJob = 17;
        world.PlainNode = true;
        world.Gp = 700;
        world.Unlearned[4590] = "The Giving Land needs level 74";
        runner.Begin(crystal, count: 99, minimumCollectability: 0);
        Run(runner, world);
        Assert.Equal([282u, 282, 282, 282], world.Actions);

        var ore = Target(new Vector3(10, 0, 10));
        (runner, world) = Ready(ore);
        world.PlainNode = true;
        world.Gp = 700;
        runner.Begin(ore, count: 99, minimumCollectability: 0);
        Run(runner, world);
        Assert.Empty(world.Actions);
    }

    [Fact]
    public void A_long_plain_node_is_worked_past_the_window_wait_without_being_abandoned()
    {
        // Cedarwood: five presses in, the list hid for a gather and the eight-second
        // "no window appeared" clock — counted from the node opening — walked off mid-action.
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.PlainNode = true;
        world.Integrity = 12;
        runner.Begin(target, count: 10, minimumCollectability: 0);
        Run(runner, world);

        Assert.True(runner.State == GatherRunState.Done, runner.FailReason + " || " + string.Join(" ; ", world.Log));
        Assert.Equal(12, world.Held);                                  // ten asked for; the node's last two too
        Assert.DoesNotContain(world.Log, m => m.Contains("no window appeared"));
        Assert.DoesNotContain(world.Log, m => m.Contains("trying the next"));
    }

    [Fact]
    public void A_node_reached_in_the_air_waits_for_the_executor_to_land_before_opening()
    {
        // Southern Thanalan: the fly leg arrived three yalms above the shard node, the runner
        // cancelled the landing and pressed dismount at a descent that never finished.
        var target = Target(new Vector3(10, 0, 10));
        var world = new World();
        var fake = new FakeTravelWorld { TerritoryId = 1187, ArriveOnMove = false, IsMounted = true, IsInFlight = true, CanFlyHere = true };
        var runner = new GatherRunner(world, new Traveller(fake));
        world.PlayerPosition = new Vector3(40, 0, 10);   // out of reach: the leg begins
        fake.PlayerPosition = world.PlayerPosition;
        world.Spawned.Add(target.NodeId);
        world.Up.Add(target.NodeId);
        world.NodeAt[target.NodeId] = target.Spawns[0];   // where the node really stands, not under the player
        world.IsMounted = true;
        world.IsInFlight = true;
        runner.Begin(target, count: 1, minimumCollectability: 0);
        for (var i = 0; i < 6 && runner.State != GatherRunState.Walking; i++) { runner.Tick(); world.Advance(0.5); fake.Advance(0.5); }
        Assert.Equal(GatherRunState.Walking, runner.State);
        // Two walk ticks at distance: the leg is begun and running before the mark is reached.
        for (var i = 0; i < 2; i++) { runner.Tick(); world.Advance(0.5); fake.Advance(0.5); }

        // Within reach but still airborne, the leg running (the executor is mid-descent — its
        // own fake stays short of the mark): no opening, no bare dismount press.
        world.PlayerPosition = new Vector3(11, 0, 10);
        for (var i = 0; i < 6; i++) { runner.Tick(); world.Advance(0.5); fake.Advance(0.5); }
        Assert.True(runner.State == GatherRunState.Walking, $"state={runner.State} status='{runner.Status}' fail='{runner.FailReason}'");
        Assert.Equal(0, world.Dismounts);
        Assert.Contains("landing", runner.Status);

        // On the ground, it opens.
        world.IsInFlight = false; world.IsMounted = false;
        fake.IsInFlight = false; fake.IsMounted = false;
        for (var i = 0; i < 6 && runner.State == GatherRunState.Walking; i++) { runner.Tick(); world.Advance(0.5); fake.Advance(0.5); }
        Assert.NotEqual(GatherRunState.Walking, runner.State);
    }

    [Fact]
    public void A_node_in_reach_while_still_in_the_air_with_no_leg_running_is_landed_by_the_executor()
    {
        // Node 31338 and on, 26 Nov 21:22: hovering half a yalm over the node after a spot was given
        // up, every stop went straight to opening — a bare dismount press for twelve seconds, "would
        // not open after 0 attempt(s) … mounted=True", the next stop, the same — for three minutes.
        var node = new Vector3(10, 0, 10);
        var target = Target(node);
        var world = new World();
        // ArriveOnMove: the step off the node to a floor beside it gets there; the saddle still holds.
        var fake = new FakeTravelWorld { TerritoryId = 1187, IsMounted = true, IsInFlight = true, CanFlyHere = true, HoldsMount = true, ArriveOnMove = true };
        var runner = new GatherRunner(world, new Traveller(fake));
        world.PlayerPosition = fake.PlayerPosition = node + new Vector3(0, 0.5f, 0);
        world.Spawned.Add(target.NodeId);
        world.Up.Add(target.NodeId);
        world.NodeAt[target.NodeId] = node;
        world.IsMounted = true;
        world.IsInFlight = true;
        runner.Begin(target, count: 1, minimumCollectability: 0);

        // Twenty seconds, the game keeping the character in the saddle whoever asks.
        for (var i = 0; i < 40; i++) { runner.Tick(); world.IsMounted = true; world.Advance(0.5); fake.Advance(0.5); }
        Assert.True(runner.State == GatherRunState.Walking, $"state={runner.State} status='{runner.Status}'");
        Assert.Contains("landing", runner.Status);
        Assert.Equal(0, world.Dismounts);                                   // no bare press of our own
        Assert.True(fake.Calls.Count(c => c == "Dismount") >= 4);          // the executor's, still asking
        Assert.DoesNotContain(world.Log, m => m.Contains("would not open"));

        // Down: it opens.
        fake.HoldsMount = false;
        world.IsInFlight = false; world.IsMounted = false;
        for (var i = 0; i < 10 && runner.State == GatherRunState.Walking; i++) { runner.Tick(); world.Advance(0.5); fake.Advance(0.5); }
        Assert.NotEqual(GatherRunState.Walking, runner.State);
    }

    [Fact]
    public void A_node_that_cannot_be_landed_at_twice_running_is_left_for_a_while()
    {
        // Node 32149, The Peaks (the roommate's log, 2026-12-25): the one node up, every stop flew back
        // to it, every landing failed — fourteen minutes of it, then "worked all 12 stops twice".
        var node = new Vector3(10, 0, 10);
        var target = Target(node, new Vector3(300, 0, 300));
        var world = new World();
        var fake = new FakeTravelWorld { TerritoryId = 1187, IsMounted = true, IsInFlight = true, CanFlyHere = true, HoldsMount = true, ArriveOnMove = true };
        var runner = new GatherRunner(world, new Traveller(fake));
        world.PlayerPosition = fake.PlayerPosition = node + new Vector3(0, 0.5f, 0);
        world.Spawned.Add(target.NodeId);
        world.Up.Add(target.NodeId);
        world.NodeAt[target.NodeId] = node;
        world.IsMounted = true;
        world.IsInFlight = true;
        runner.Begin(target, count: 1, minimumCollectability: 0);

        // Four minutes, the game never letting the character down there.
        for (var i = 0; i < 480; i++) { runner.Tick(); world.IsMounted = true; world.Advance(0.5); fake.Advance(0.5); }

        Assert.Contains(world.Log, m => m.Contains($"node {target.NodeId} could not be landed at") && m.Contains("2 times running: left for 2 minutes"));
        var fails = world.Log.Count(m => m.Contains($"node {target.NodeId} could not be landed at"));
        Assert.InRange(fails, 2, 4);   // not one a stop, round and round
    }

    [Fact]
    public void A_node_is_not_asked_while_the_character_is_still_jumping_off_the_mount()
    {
        // "Unable to execute command while jumping": the node asked for straight after the
        // dismount, the one ask spent, twelve seconds lost, 73 times in a night.
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.IsJumping = true;
        runner.Begin(target, count: 1, minimumCollectability: 0);

        for (var i = 0; i < 6; i++) { runner.Tick(); world.Advance(0.5); }
        Assert.Equal(0, world.Interacts);

        world.IsJumping = false;
        for (var i = 0; i < 6 && world.Interacts == 0; i++) { runner.Tick(); world.Advance(0.5); }
        Assert.Equal(1, world.Interacts);
    }

    [Fact]
    public void A_node_is_not_asked_in_the_hop_off_a_landed_mount_which_raises_no_jumping_flag()
    {
        // 22:09:40.843 Mounted cleared, 22:09:41.269 "Opening node 31322", and the game answered
        // "Unable to execute command while jumping" with no Jumping condition ever raised.
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.IsMounted = true;
        runner.Begin(target, count: 1, minimumCollectability: 0);
        runner.Tick();

        world.IsMounted = false;                                   // landed: the mount is off, the hop is not
        for (var i = 0; i < 5; i++) { runner.Tick(); world.Advance(0.25); }   // 1.25 s
        Assert.Equal(0, world.Interacts);

        for (var i = 0; i < 8 && world.Interacts == 0; i++) { runner.Tick(); world.Advance(0.25); }
        Assert.Equal(1, world.Interacts);
    }

    [Fact]
    public void A_class_with_no_gearset_waits_while_one_is_saved_however_long_it_takes()
    {
        var target = Target(new Vector3(10, 0, 10)) with { ClassJobId = 17 };
        var (runner, world) = Ready(target);
        world.HasGearsetFor.Remove(17);
        world.GearUpTicks = 30;                       // 45 s at 1.5 s a tick: past the 15 s switch wait
        runner.Begin(target, count: 1, minimumCollectability: 0);
        for (var i = 0; i < 40 && runner.State == GatherRunState.SwitchingJob; i++) { runner.Tick(); world.Advance(1.5); }

        Assert.NotEqual(GatherRunState.Faulted, runner.State);
        Assert.NotEqual(GatherRunState.SwitchingJob, runner.State);
        Assert.Equal(17u, world.CurrentClassJob);
    }

    [Fact]
    public void A_gearset_that_could_not_be_saved_stops_the_run_with_why()
    {
        var target = Target(new Vector3(10, 0, 10)) with { ClassJobId = 17 };
        var (runner, world) = Ready(target);
        world.HasGearsetFor.Remove(17);
        world.GearUpTicks = 3;
        world.GearUpFails = "no gearset for Botanist, and none could be saved: there is no Botanist tool in the Armoury Chest or the bags";
        runner.Begin(target, count: 1, minimumCollectability: 0);
        for (var i = 0; i < 10 && runner.State == GatherRunState.SwitchingJob; i++) { runner.Tick(); world.Advance(1.5); }

        Assert.Equal(GatherRunState.Faulted, runner.State);
        Assert.Contains("no Botanist tool", runner.FailReason);
    }

    [Fact]
    public void Truth_is_put_on_before_going_anywhere_when_it_is_off()
    {
        // Coerthan Tea Leaves: an unspoiled node, never shown to a Botanist without Truth of Forests,
        // and changing class takes the buff off.
        var target = Target(new Vector3(10, 0, 10)) with { ClassJobId = 17 };
        var (runner, world) = Ready(target);
        world.Statuses.Clear();
        world.IsMounted = true;
        runner.Begin(target, count: 1, minimumCollectability: 0);
        for (var i = 0; i < 10 && runner.State == GatherRunState.SwitchingJob; i++) { runner.Tick(); world.Advance(1.5); }

        Assert.NotEqual(GatherRunState.SwitchingJob, runner.State);
        Assert.True(world.HasStatus(221));
        Assert.Equal(1, world.Actions.Count(a => a == 221));   // a toggle: pressed twice it is off again
        Assert.True(world.Dismounts > 0, "pressed from the saddle");
        Assert.Contains(world.Log, l => l.Contains("Truth of Forests is off"));
    }

    [Fact]
    public void Truth_is_not_pressed_while_the_character_is_jumping()
    {
        // "Can't use this while jumping": pressed the moment the dismount let go, mid-hop.
        var target = Target(new Vector3(10, 0, 10)) with { ClassJobId = 17 };
        var (runner, world) = Ready(target);
        world.Statuses.Clear();
        world.IsJumping = true;
        runner.Begin(target, count: 1, minimumCollectability: 0);
        for (var i = 0; i < 4; i++) { runner.Tick(); world.Advance(0.5); }
        Assert.DoesNotContain(221u, world.Actions);

        world.IsJumping = false;
        for (var i = 0; i < 4 && !world.HasStatus(221); i++) { runner.Tick(); world.Advance(0.5); }
        Assert.True(world.HasStatus(221));
    }

    [Fact]
    public void Truth_already_on_or_not_yet_learned_is_left_alone()
    {
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        runner.Begin(target, count: 1, minimumCollectability: 0);
        runner.Tick();
        Assert.Equal(GatherRunState.Travelling, runner.State);
        Assert.DoesNotContain(238u, world.Actions);

        (runner, world) = Ready(target);
        world.Statuses.Clear();
        world.Unlearned[238] = "Truth of Mountains needs level 46";
        runner.Begin(target, count: 1, minimumCollectability: 0);
        runner.Tick();
        Assert.Equal(GatherRunState.Travelling, runner.State);
        Assert.DoesNotContain(238u, world.Actions);
    }

    [Fact]
    public void Truth_that_will_not_go_on_does_not_hold_the_run_up()
    {
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.Statuses.Clear();
        world.TruthRefused = true;
        runner.Begin(target, count: 1, minimumCollectability: 0);
        for (var i = 0; i < 20 && runner.State == GatherRunState.SwitchingJob; i++) { runner.Tick(); world.Advance(1.5); }

        Assert.NotEqual(GatherRunState.SwitchingJob, runner.State);
        Assert.NotEqual(GatherRunState.Faulted, runner.State);
        Assert.Contains(world.Log, l => l.Contains("would not go on"));
    }

    [Fact]
    public void A_node_that_shuts_before_its_window_shows_is_walked_right_up_to()
    {
        // Lightning Crystal, node 30089: opened from 3.2y, shut, "came back (Revisit)", opened
        // again from the same spot, once a second.
        var node = new Vector3(10, 0, 10);
        var target = Target(node);
        var (_, world) = Ready(target);
        var fake = new FakeTravelWorld { TerritoryId = 1187 };
        var runner = new GatherRunner(world, new Traveller(fake));
        world.PlayerPosition = fake.PlayerPosition = new Vector3(10, 0, 13.2f);
        world.NodeAt[target.NodeId] = node;
        world.ShutsAtOnce = true;
        runner.Begin(target, count: 1, minimumCollectability: 0);
        for (var i = 0; i < 20 && fake.LastMoveTarget is null; i++) { runner.Tick(); world.Advance(1.5); fake.Advance(1.5); }

        Assert.Equal(1, world.Interacts);
        Assert.Equal(node, fake.LastMoveTarget);
        Assert.Contains(world.Log, l => l.Contains("closing in"));
        Assert.DoesNotContain(world.Log, l => l.Contains("came back"));

        // There: the game lets it be gathered.
        world.ShutsAtOnce = false;
        world.PlayerPosition = fake.PlayerPosition = node;
        fake.FinishMove("goal reached", node);
        for (var i = 0; i < 20 && runner.State is not (GatherRunState.Working or GatherRunState.Faulted); i++) { runner.Tick(); world.Advance(1.5); fake.Advance(1.5); }

        Assert.Equal(GatherRunState.Working, runner.State);
        Assert.Equal(2, world.Interacts);
    }

    [Fact]
    public void A_refusal_that_plays_a_gather_action_first_is_still_walked_right_up_to()
    {
        // Mythril Ore, node 30493 from 3y: the game began a gather and refused it, the flicker of
        // the action was taken for the window, and "came back (Revisit)" reopened it from the
        // same spot every second for seven minutes.
        var node = new Vector3(10, 0, 10);
        var target = Target(node);
        var (_, world) = Ready(target);
        var fake = new FakeTravelWorld { TerritoryId = 1187 };
        var runner = new GatherRunner(world, new Traveller(fake));
        world.PlayerPosition = fake.PlayerPosition = new Vector3(10, 0, 13f);
        world.NodeAt[target.NodeId] = node;
        world.ShutsAtOnce = true;
        world.ActsBeforeShutting = true;
        runner.Begin(target, count: 1, minimumCollectability: 0);
        for (var i = 0; i < 20 && fake.LastMoveTarget is null; i++) { runner.Tick(); world.Advance(1.5); fake.Advance(1.5); }

        Assert.Equal(1, world.Interacts);
        Assert.Equal(node, fake.LastMoveTarget);
        Assert.Contains(world.Log, l => l.Contains("closing in"));
        Assert.DoesNotContain(world.Log, l => l.Contains("came back"));
    }

    [Fact]
    public void A_click_on_a_node_right_beside_that_goes_nowhere_is_made_again_not_waited_out()
    {
        // 88 of 1,331 openings on the roommate's v0.1.15 to v0.1.18: "would not open after 1
        // attempt(s) — 1.1y away, mounted=False, last interact returned True", twelve seconds gone,
        // and the very next click opened it.
        var here = new Vector3(10, 0, 10);
        var target = Target(here);
        var (runner, world) = Ready(target);
        world.LostClicks = 1;
        runner.Begin(target, count: 1, minimumCollectability: 0);
        for (var i = 0; i < 20 && runner.State is not (GatherRunState.Working or GatherRunState.Faulted); i++) { runner.Tick(); world.Advance(0.5); }

        Assert.Equal(GatherRunState.Working, runner.State);   // within ten seconds, not after twelve
        Assert.Equal(2, world.Interacts);
        Assert.DoesNotContain(world.Log, l => l.Contains("would not open"));
    }

    [Fact]
    public void A_node_that_will_not_open_from_where_the_walk_stopped_is_walked_right_up_to()
    {
        // Mythril Ore, nodes 30491 and 30493: "would not open … 2.8y away", and the next visit
        // stood just as far off.
        var node = new Vector3(10, 0, 10);
        var target = Target(node);
        var (_, world) = Ready(target);
        var fake = new FakeTravelWorld { TerritoryId = 1187 };
        var runner = new GatherRunner(world, new Traveller(fake));
        world.PlayerPosition = fake.PlayerPosition = new Vector3(10, 0, 12.8f);
        world.NodeAt[target.NodeId] = node;
        world.OpensAt = node;
        world.OpensWithin = 2f;
        runner.Begin(target, count: 1, minimumCollectability: 0);
        for (var i = 0; i < 20 && fake.LastMoveTarget is null; i++) { runner.Tick(); world.Advance(1.5); fake.Advance(1.5); }

        Assert.Equal(1, world.Interacts);
        Assert.Equal(node, fake.LastMoveTarget);
        Assert.Contains(world.Log, l => l.Contains("closing in"));

        // There: the game opens it.
        world.PlayerPosition = fake.PlayerPosition = node;
        fake.FinishMove("goal reached", node);
        for (var i = 0; i < 20 && runner.State is not (GatherRunState.Working or GatherRunState.Faulted); i++) { runner.Tick(); world.Advance(1.5); fake.Advance(1.5); }

        Assert.Equal(GatherRunState.Working, runner.State);
        Assert.Equal(2, world.Interacts);
    }

    [Fact]
    public void A_node_that_shuts_even_close_up_is_left_for_a_while()
    {
        var here = new Vector3(10, 0, 10);
        var target = Target(here);
        var (runner, world) = Ready(target);
        world.ShutsAtOnce = true;
        runner.Begin(target, count: 5, minimumCollectability: 0);
        for (var i = 0; i < 60; i++) { runner.Tick(); world.Advance(1.5); }   // 90 seconds

        Assert.Equal(2, world.Interacts);
        Assert.DoesNotContain(world.Log, l => l.Contains("came back"));
        Assert.Contains(world.Log, l => l.Contains("even close up — left for 2 minutes"));
    }

    [Fact]
    public void A_node_Ariadne_stops_short_of_is_tried_from_there_not_walked_at_for_minutes()
    {
        // The mesh ends 4.5y off the node (on a rock): Ariadne says it has arrived, and the old
        // walk asked it again and again until the three-minute budget ran out.
        var node = new Vector3(10, 0, 10);
        var target = Target(node);
        var (runner, world, fake) = Short(target, new Vector3(10, 0, 14.5f));
        runner.Begin(target, count: 1, minimumCollectability: 0);
        for (var i = 0; i < 20 && runner.State is not (GatherRunState.Working or GatherRunState.Faulted); i++)
        { runner.Tick(); world.Advance(1.5); fake.Advance(1.5); }

        Assert.Equal(GatherRunState.Working, runner.State);
        Assert.Equal(1, world.Interacts);
        Assert.Contains(world.Log, l => l.Contains("goes no closer"));
    }

    [Fact]
    public void A_flight_that_lands_short_of_a_node_is_walked_the_rest_of_the_way()
    {
        // Nature Is a Monster, 2026-12-21: the air ended 5y off a node under a rock, the ground 2y.
        var node = new Vector3(10, 0, 10);
        var target = Target(node);
        var (runner, world, fake) = Short(target, new Vector3(10, 0, 14.9f));
        fake.CanFlyHere = true;
        world.OpensAt = node;
        world.OpensWithin = 3f;
        runner.Begin(target, count: 1, minimumCollectability: 0);
        for (var i = 0; i < 40 && runner.State is not (GatherRunState.Working or GatherRunState.Faulted); i++)
        {
            runner.Tick(); world.Advance(1.5); fake.Advance(1.5);
            if (fake.LastMoveFly == false) world.PlayerPosition = new Vector3(10, 0, 11.8f);
            fake.PlayerPosition = world.PlayerPosition;
        }

        Assert.Equal(GatherRunState.Working, runner.State);
        Assert.Equal(1, world.Interacts);
        Assert.Contains(world.Log, l => l.Contains("walking the rest"));
        Assert.DoesNotContain(world.Log, l => l.Contains("goes no closer"));
    }

    [Fact]
    public void A_node_with_no_way_to_it_on_foot_is_still_tried_from_where_the_flight_landed()
    {
        var node = new Vector3(10, 0, 10);
        var target = Target(node);
        var (runner, world, fake) = Short(target, new Vector3(10, 0, 14.5f));
        fake.CanFlyHere = true;
        runner.Begin(target, count: 1, minimumCollectability: 0);
        for (var i = 0; i < 60 && runner.State is not (GatherRunState.Working or GatherRunState.Faulted); i++)
        {
            runner.Tick(); world.Advance(1.5); fake.Advance(1.5);
            fake.PlayerPosition = world.PlayerPosition;
            // From the walk on, Ariadne refuses every move: the leg fails.
            if (world.Log.Any(l => l.Contains("walking the rest"))) fake.RefuseMoves = true;
        }

        Assert.Equal(GatherRunState.Working, runner.State);
        Assert.Equal(1, world.Interacts);
        Assert.Contains(world.Log, l => l.Contains("goes no closer"));
    }

    [Fact]
    public void A_node_that_will_not_open_from_as_near_as_Ariadne_goes_is_set_aside()
    {
        var node = new Vector3(10, 0, 10);
        var target = Target(node);
        var (runner, world, fake) = Short(target, new Vector3(10, 0, 15.5f));   // the game wants it nearer than this
        world.OpensAt = node;
        runner.Begin(target, count: 1, minimumCollectability: 0);
        // 90 seconds: the old walk was still asking Ariadne.
        for (var i = 0; i < 60 && runner.State is not (GatherRunState.Done or GatherRunState.Faulted); i++)
        { runner.Tick(); world.Advance(1.5); fake.Advance(1.5); }

        Assert.Equal(GatherRunState.Faulted, runner.State);
        Assert.Equal(1, world.Interacts);   // tried once, then left alone
        Assert.Contains(world.Log, l => l.Contains("set aside for this run"));
    }

    [Fact]
    public void A_node_that_comes_back_after_depleting_is_worked_again_where_it_stands()
    {
        // Revisit: the window shuts, the same node refreshes in place a beat later. Two stops
        // at the same spot, so a hop would be invisible; the log line says which happened.
        var here = new Vector3(10, 0, 10);
        var target = Target(here, here);
        var (runner, world) = Ready(target);
        world.PlainNode = true;
        world.Integrity = 2;
        runner.Begin(target, count: 4, minimumCollectability: 0);

        // Two presses deplete it; the fake clears the node.
        for (var i = 0; i < 40 && world.Held < 2; i++) { runner.Tick(); world.Advance(0.5); }
        Assert.False(world.NodeOpen);

        // It comes back within the grace: same node, live, in reach.
        runner.Tick(); world.Advance(0.5);
        world.Spawned.Add(target.NodeId); world.Up.Add(target.NodeId); world.Integrity = 2;
        for (var i = 0; i < 40 && runner.State != GatherRunState.Done; i++) { runner.Tick(); world.Advance(0.5); }

        Assert.Equal(GatherRunState.Done, runner.State);
        Assert.Equal(4, world.Held);
        Assert.Contains(world.Log, m => m.Contains("came back (Revisit)"));
        Assert.DoesNotContain(world.Log, m => m.Contains("spent; trying the next"));
    }

    [Fact]
    public void A_spent_node_sends_the_run_to_the_next_spot_rather_than_failing()
    {
        // Both spots at the same place, so the walk is not what is under test: the node running
        // out and the run carrying on to the next spot is.
        var here = new Vector3(10, 0, 10);
        var target = Target(here, here);
        var (runner, world) = Ready(target);
        world.Integrity = 1; // one swing and it is worked out

        runner.Begin(target, count: 3, minimumCollectability: 600);
        var gone = 0;
        for (var i = 0; i < 40 && runner.State != GatherRunState.Faulted; i++)
        {
            runner.Tick();
            world.Advance(1.5);
            // It re-appears at the next spot, which is where we are already standing — after the
            // Revisit grace has passed, so this is a hop and not a node coming back in place.
            if (world is { NodeOpen: false, Spawned.Count: 0 } && ++gone >= 4) { world.Spawned.Add(target.NodeId); world.Integrity = 1; gone = 0; }
        }

        Assert.NotEqual(GatherRunState.Faulted, runner.State);
        Assert.True(world.Held >= 3, $"held {world.Held}");
        Assert.Contains(world.Log, m => m.Contains("trying the next of 2"));
    }

    [Fact]
    public void Visits_that_fill_the_bag_do_not_count_toward_the_twice_round_limit()
    {
        // Cotton Boll, 186 of 400: twenty-five visits, twenty-three of them worked, and the run
        // gave up as if it had found nothing twice round.
        var here = new Vector3(10, 0, 10);
        var target = Target(here, here);
        var (runner, world) = Ready(target);
        world.Integrity = 1;

        runner.Begin(target, count: 10, minimumCollectability: 600);
        var gone = 0;
        for (var i = 0; i < 600 && runner.State is not (GatherRunState.Done or GatherRunState.Faulted); i++)
        {
            runner.Tick();
            world.Advance(1.5);
            if (world is { NodeOpen: false, Spawned.Count: 0 } && ++gone >= 4) { world.Spawned.Add(target.NodeId); world.Integrity = 1; gone = 0; }
        }

        Assert.True(runner.State == GatherRunState.Done, $"state={runner.State} fail='{runner.FailReason}'");
        Assert.Equal(10, world.Held);
    }

    [Fact]
    public void No_way_to_any_spot_is_said_plainly_after_one_lap()
    {
        // Coerthas Western Highlands on a broken mesh: "no path (failed)" to every point.
        var target = Target(new Vector3(500, 0, 500), new Vector3(520, 0, 500), new Vector3(540, 0, 500));
        var world = new World();
        var fake = new FakeTravelWorld { TerritoryId = 1187 };
        var runner = new GatherRunner(world, new Traveller(fake));
        runner.Begin(target, count: 5, minimumCollectability: 0);
        for (var i = 0; i < 400 && runner.State != GatherRunState.Faulted; i++)
        {
            runner.Tick();
            if (fake.IsMoving) fake.FinishMove("no path (failed)");
            world.Advance(0.5);
            fake.Advance(0.5);
        }

        Assert.Equal(GatherRunState.Faulted, runner.State);
        Assert.Contains("found no way to any of the 3 spots", runner.FailReason);
        Assert.Contains("no path (failed)", runner.FailReason);
        Assert.Equal(3, world.Log.Count(l => l.Contains("trying the next of 3")));
    }

    [Fact]
    public void Twice_round_every_spot_with_nothing_to_show_is_a_fault_not_a_loop()
    {
        var target = Target(new Vector3(10, 0, 10), new Vector3(20, 0, 20));
        var (runner, world) = Ready(target);
        world.Spawned.Clear(); // the node is nowhere

        runner.Begin(target, count: 1, minimumCollectability: 600);
        Run(runner, world, ticks: 400);

        Assert.Equal(GatherRunState.Faulted, runner.State);
        Assert.Contains("twice without filling the bag", runner.FailReason);
    }

    [Fact]
    public void Every_node_that_yields_the_item_is_worked_not_just_the_first()
    {
        // Glass Eye is offered by eleven nodes in one zone, nineteen stops between them. Working
        // one node's spots and giving up walks a short circuit past everything else that has it.
        var a = new GatheringTarget(44850, NodeId: 100, TerritoryId: 1187, ClassJobId: 16, Level: 90,
            Spawns: [new Vector3(0, 0, 0)]);
        // All at our feet, so the walking is not what is under test: which stops exist is.
        var b = new GatheringTarget(44850, NodeId: 200, TerritoryId: 1187, ClassJobId: 16, Level: 90,
            Spawns: [new Vector3(0, 0, 0), new Vector3(0, 0, 0)]);
        // A different zone, and a Botanist's: neither belongs on this trip.
        var elsewhere = new GatheringTarget(44850, NodeId: 300, TerritoryId: 999, ClassJobId: 16, Level: 90,
            Spawns: [new Vector3(0, 0, 0)]);
        var wrongClass = new GatheringTarget(44850, NodeId: 400, TerritoryId: 1187, ClassJobId: 17, Level: 90,
            Spawns: [new Vector3(0, 0, 0)]);

        var world = new World();
        var fake = new FakeTravelWorld { TerritoryId = 1187, ArriveOnMove = true };
        var runner = new GatherRunner(world, new Traveller(fake));
        runner.Begin([a, b, elsewhere, wrongClass], count: 1, minimumCollectability: 600);

        // Nothing is anywhere, so it walks the whole circuit and says how many stops that was.
        for (var i = 0; i < 400 && runner.State != GatherRunState.Faulted; i++)
        {
            runner.Tick();
            world.Advance(1.5);
        }
        Assert.Contains(world.Log, l => l.Contains("trying the next of 3"));
        Assert.Contains("all 3 stops", runner.FailReason);
    }

    [Fact]
    public void Movement_is_stopped_before_a_node_is_touched()
    {
        // The game refuses an interaction from someone still being moved, and refuses silently —
        // which is indistinguishable from one that worked.
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        runner.Begin(target, count: 1, minimumCollectability: 600);
        Run(runner, world);

        var stopped = world.Stops;
        Assert.True(stopped > 0, "never stopped before interacting");
        Assert.Contains(world.Log, l => l.StartsWith("Opening node"));
    }

    [Fact]
    public void A_dry_run_walks_the_whole_thing_and_touches_nothing()
    {
        var target = Target(new Vector3(10, 0, 10), new Vector3(20, 0, 20));
        var (runner, world) = Ready(target);
        runner.DryRun = true;

        runner.Begin(target, count: 1, minimumCollectability: 600);
        for (var i = 0; i < 200 && runner.State is not (GatherRunState.Done or GatherRunState.Faulted); i++)
        {
            runner.Tick();
            world.Advance(1.5);
        }

        Assert.Contains(world.Log, l => l.StartsWith("Dry run: would open node"));
        Assert.False(world.NodeOpen);
        Assert.Empty(world.Actions);
        Assert.Equal(0, world.Held);

        // Reported once and stopped, rather than burning the circuit and calling it a fault.
        Assert.Equal(GatherRunState.Done, runner.State);
        Assert.Single(world.Log, l => l.StartsWith("Dry run: would open node"));
        Assert.DoesNotContain(world.Log, l => l.Contains("trying the next"));
    }

    [Fact]
    public void Nothing_is_fired_into_the_window_while_an_action_is_still_playing()
    {
        // Opening a node plays a reveal animation that sets ExecutingGatheringAction, and a
        // callback fired during it is swallowed silently — the row never highlights and the
        // collectable window never comes.
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.WindowDelay = TimeSpan.FromSeconds(1);
        world.ExecutingAction = true;

        runner.Begin(target, count: 1, minimumCollectability: 600);
        for (var i = 0; i < 20; i++) { runner.Tick(); world.Advance(0.5); }

        Assert.Equal(0, world.SlotPicks);      // the animation never ended, so nothing was asked

        world.ExecutingAction = false;
        Run(runner, world);
        Assert.Equal(GatherRunState.Done, runner.State);
        Assert.True(world.SlotPicks > 0);
    }

    [Fact]
    public void Gathering_that_has_begun_is_waited_out_rather_than_walked_away_from()
    {
        // The game reports gathering before it puts a window up. Deciding "no window, nothing to
        // pick" in that gap and leaving is what strands the character in an interaction that never
        // finishes — the state that needs the client killed.
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.WindowDelay = TimeSpan.FromSeconds(3);

        runner.Begin(target, count: 1, minimumCollectability: 600);
        for (var i = 0; i < 8; i++) { runner.Tick(); world.Advance(0.25); }

        // Two seconds in: gathering has begun, no window yet, and nothing has been abandoned.
        Assert.True(world.NodeOpen);
        Assert.Equal(0, world.SlotPicks);
        Assert.DoesNotContain(world.Log, l => l.Contains("trying the next"));

        Run(runner, world);
        Assert.Equal(GatherRunState.Done, runner.State);
        Assert.True(world.SlotPicks > 0, "never picked the item once the list appeared");
    }

    [Fact]
    public void A_node_is_not_interacted_with_over_and_over_while_one_is_in_flight()
    {
        // Firing the interaction again into the second it takes the game to report gathering wedged
        // a client. Few tries, well spaced, and the phase clock ends it rather than another press.
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.OpensAt = new Vector3(999, 0, 999);   // it will never open, whatever we do

        runner.Begin(target, count: 1, minimumCollectability: 600);

        // Twelve seconds of trying to open the same node — one phase's worth.
        for (var i = 0; i < 24 && runner.State is not (GatherRunState.Done or GatherRunState.Faulted); i++)
        {
            runner.Tick();
            world.Advance(0.5);
        }

        // Three, spaced four seconds apart, rather than one a second for the whole phase.
        var attempts = world.Log.Count(l => l == $"face {target.NodeId}");
        Assert.InRange(attempts, 1, 3);
    }

    [Fact]
    public void A_node_that_is_up_is_gone_to_even_when_the_circuit_points_elsewhere()
    {
        // The spent one is right where we stand and the live one is across the field. Walking the
        // circuit in order, or to "the nearest object with this id", both go to the wrong one.
        var spent = new GatheringTarget(44850, NodeId: 100, TerritoryId: 1187, ClassJobId: 16, Level: 90,
            Spawns: [new Vector3(0, 0, 0)]);
        var upOne = new GatheringTarget(44850, NodeId: 200, TerritoryId: 1187, ClassJobId: 16, Level: 90,
            Spawns: [new Vector3(50, 0, 0)]);

        var world = new World();
        var fake = new FakeTravelWorld { TerritoryId = 1187, ArriveOnMove = true };
        var runner = new GatherRunner(world, new Traveller(fake));

        world.PlayerPosition = new Vector3(0, 0, 0);
        world.Spawned.Add(100);                       // loaded, worked out, not targetable
        world.Spawned.Add(200);
        world.Up.Add(200);                            // the only one that is up
        world.NodeAt[100] = new Vector3(0, 0, 0);
        world.NodeAt[200] = new Vector3(50, 0, 0);

        runner.Begin([spent, upOne], count: 1, minimumCollectability: 600);

        for (var i = 0; i < 60 && runner.State is not (GatherRunState.Done or GatherRunState.Faulted); i++)
        {
            runner.Tick();
            world.Advance(1.5);
            if (runner.State == GatherRunState.Walking)
                world.PlayerPosition = new Vector3(50, 0, 0);   // the walk gets us there
        }

        Assert.Equal(GatherRunState.Done, runner.State);
        Assert.Contains(world.Log, l => l == "face 200");
        Assert.DoesNotContain(world.Log, l => l == "face 100");
    }

    [Fact]
    public void Done_is_not_reported_while_the_window_is_still_open()
    {
        // The teleport that follows a finished gather is refused while the gathering window
        // stands — which is exactly how a full bag turned into "teleport to aetheryte 75 was
        // refused". Finished means the window has shut.
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.HoldWindowOpen = true;   // the collect leaves the window up, as a real node does
        world.Integrity = 1;           // and that collect was the node's last

        runner.Begin(target, count: 1, minimumCollectability: 600);
        for (var i = 0; i < 10 && world.Held < 1; i++) { runner.Tick(); world.Advance(1.5); }

        runner.Tick();
        Assert.Equal(GatherRunState.Closing, runner.State);
        Assert.True(world.NodeOpen);

        world.HoldWindowOpen = false;  // the close lands
        for (var i = 0; i < 10 && runner.State != GatherRunState.Done; i++) { runner.Tick(); world.Advance(1.5); }
        Assert.Equal(GatherRunState.Done, runner.State);
        Assert.False(world.NodeOpen);
    }

    [Fact]
    public void A_node_left_with_gathers_on_it_has_its_prompt_answered()
    {
        var target = Target(new Vector3(10, 0, 10)) with { Timed = true };
        var (runner, world) = Ready(target);
        world.PlainNode = true;
        runner.Begin(target, count: 9, minimumCollectability: 0);
        for (var i = 0; i < 10 && world.Held < 1; i++) { runner.Tick(); world.Advance(1.5); }

        world.AsksBeforeLeaving = true; // "leave anyway?", Yes greyed until the box is ticked
        runner.Cancel();                // stopped with the node part-gathered
        for (var i = 0; i < 20 && runner.State != GatherRunState.Idle; i++) { runner.Tick(); world.Advance(1.5); }

        Assert.Equal(GatherRunState.Idle, runner.State);
        Assert.Equal(1, world.LeavesConfirmed);
        Assert.False(world.NodeOpen);
    }

    [Fact]
    public void A_timed_node_is_gathered_out_on_its_item_once_enough_is_in_the_bag()
    {
        var target = Target(new Vector3(10, 0, 10)) with { Timed = true };
        var (runner, world) = Ready(target);
        world.PlainNode = true;
        world.AsksBeforeLeaving = true;   // leaving it early would ask
        runner.Begin(target, count: 1, minimumCollectability: 0);
        Run(runner, world);

        Assert.Equal(GatherRunState.Done, runner.State);
        Assert.Equal(4, world.Held);                                  // all four of its gathers
        Assert.All(world.Pressed, p => Assert.Equal(44850u, p));
        Assert.Equal(0, world.LeavesConfirmed);                      // gathered out, so never asked
    }

    [Fact]
    public void An_ordinary_node_is_finished_on_its_best_crystal_row_once_enough_is_in_the_bag()
    {
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.PlainNode = true;
        world.Integrity = 5;
        world.Offers = [44850, 2, 14];                                 // Fire Shard and Fire Cluster beside the item
        runner.Begin(target, count: 2, minimumCollectability: 0);
        Run(runner, world);

        Assert.Equal(GatherRunState.Done, runner.State);
        Assert.Equal([44850u, 44850, 14, 14, 14], world.Pressed);    // the cluster, not the shard
        Assert.Contains(world.Log, l => l.Contains("finishing it on item 14"));
    }

    [Fact]
    public void A_class_change_the_game_dropped_is_asked_for_again()
    {
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.CurrentClassJob = 34;
        world.SwitchesDropped = 1;

        runner.Begin(target, count: 1, minimumCollectability: 600);
        Run(runner, world);

        Assert.Equal(GatherRunState.Done, runner.State);
        Assert.Equal(2, world.Switches);   // not once a tick
    }

    [Fact]
    public void The_gathering_class_is_switched_to_before_anything_moves()
    {
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.CurrentClassJob = 34; // a Samurai, which is nobody's idea of a Miner

        runner.Begin(target, count: 1, minimumCollectability: 600);
        runner.Tick();

        Assert.Equal(1, world.Switches);
        Assert.Equal(16u, world.CurrentClassJob);
        Run(runner, world);
        Assert.Equal(GatherRunState.Done, runner.State);
    }

    [Fact]
    public void No_gearset_for_the_class_is_said_plainly_rather_than_travelled_to()
    {
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.CurrentClassJob = 34;
        world.HasGearsetFor.Clear();

        runner.Begin(target, count: 1, minimumCollectability: 600);
        runner.Tick();

        Assert.Equal(GatherRunState.Faulted, runner.State);
        Assert.Contains("no gearset", runner.FailReason);
        Assert.Empty(world.Actions); // nothing was attempted at a node
    }

    [Fact]
    public void A_node_is_not_worked_from_the_saddle()
    {
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.IsMounted = true;

        runner.Begin(target, count: 1, minimumCollectability: 600);
        Run(runner, world);

        Assert.True(world.Dismounts > 0, "never got off the mount");
        var dismounted = world.Log.FindIndex(l => l.StartsWith("face"));
        Assert.True(dismounted >= 0, "never interacted");
        Assert.Equal(GatherRunState.Done, runner.State);
    }

    [Fact]
    public void A_spent_node_left_lying_at_the_first_spot_does_not_hold_the_run_there()
    {
        // The node was worked out at spot 1 and has moved up to spot 3, but an object with its id
        // is still sitting at spot 1. Walking to "the nearest one with this id" goes back to the
        // spent one for ever; the run has to carry on round the spots.
        var first = new Vector3(0, 0, 0);
        var second = new Vector3(60, 0, 0);
        var third = new Vector3(0, 40, 60);
        var target = Target(first, second, third);
        var (runner, world) = Ready(target);

        world.PlayerPosition = first;
        world.NodeAt[target.NodeId] = first;   // the leftover, right where we stand
        world.OpensAt = third;                 // only the one up there actually opens

        runner.Begin(target, count: 1, minimumCollectability: 600);
        for (var i = 0; i < 400 && runner.State is not (GatherRunState.Done or GatherRunState.Faulted); i++)
        {
            runner.Tick();
            world.Advance(1.5);
            // Walking moves us, and the live node is wherever it really is.
            if (runner.State == GatherRunState.Walking && world.Log.Count(l => l.Contains("trying the next")) >= 2)
            {
                world.PlayerPosition = third;
                world.NodeAt[target.NodeId] = third;
            }
        }

        Assert.Contains(world.Log, l => l.Contains("trying the next of 3"));
        Assert.Equal(GatherRunState.Done, runner.State);
    }

    [Fact]
    public void A_node_within_reach_is_worked_even_when_its_recorded_spot_cannot_be_stood_on()
    {
        // The coordinate is up a cliff the mesh will not climb; the node itself is two yalms away.
        // Waiting to stand on the coordinate is how a run ends up circling it.
        var unreachable = new Vector3(0, 20, 0);              // up a face the mesh will not climb
        var target = Target(unreachable);
        var (runner, world) = Ready(target);
        world.PlayerPosition = new Vector3(0, 8, 0);           // as close as the walk can get
        world.NodeAt[target.NodeId] = new Vector3(0, 10, 0);   // the node, two yalms off and reachable

        runner.Begin(target, count: 1, minimumCollectability: 600);
        Run(runner, world);

        Assert.Equal(GatherRunState.Done, runner.State);
        Assert.Contains(world.Log, l => l.StartsWith("face"));
    }

    [Fact]
    public void The_ask_is_a_shortfall_so_stock_already_held_does_not_satisfy_it()
    {
        // The delivery says "get one more". Three already in the bag is why it says that, not a
        // reason to do nothing — judging the ask against the whole bag ended a run in twenty
        // milliseconds while the turn-in still counted itself short.
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.Held = 3;

        runner.Begin(target, count: 1, minimumCollectability: 600);
        Assert.NotEqual(GatherRunState.Done, runner.Tick());

        Run(runner, world);
        Assert.Equal(GatherRunState.Done, runner.State);
        Assert.Equal(4, world.Held);
    }

    [Fact]
    public void A_collectable_without_Collect_learned_stops_before_travelling_and_names_the_quest()
    {
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.Unlearned[240] = "Collect needs quest \"Inscrutable Tastes\"";
        runner.Begin(target, count: 1, minimumCollectability: 600);
        Run(runner, world);

        Assert.Equal(GatherRunState.Faulted, runner.State);
        Assert.Contains("Inscrutable Tastes", runner.FailReason);
        Assert.Equal(0, world.Interacts);
    }

    [Fact]
    public void Without_Scrutiny_learned_it_is_never_pressed()
    {
        var target = Target(new Vector3(10, 0, 10));
        var (runner, world) = Ready(target);
        world.Unlearned[22185] = "Scrutiny needs Lv 50";
        runner.Begin(target, count: 1, minimumCollectability: 600);
        Run(runner, world);

        Assert.Equal(GatherRunState.Done, runner.State);
        Assert.DoesNotContain(22185u, world.Actions);
    }

    [Fact]
    public void Asked_to_stop_after_the_node_it_works_that_node_out_and_goes_no_further()
    {
        // Two spots, so a run left alone would carry on to the next one after this node.
        var here = new Vector3(10, 0, 10);
        var target = Target(here, here);
        var (runner, world) = Ready(target);
        world.PlainNode = true;
        world.Integrity = 2;

        runner.Begin(target, count: 5, minimumCollectability: 0);
        for (var i = 0; i < 40 && runner.State != GatherRunState.Working; i++) { runner.Tick(); world.Advance(0.5); }
        Assert.Equal(GatherRunState.Working, runner.State);
        runner.StopAfterNode();
        runner.StopAfterNode();   // asking again changes nothing

        for (var i = 0; i < 40 && runner.State != GatherRunState.Idle; i++) { runner.Tick(); world.Advance(0.5); }
        Assert.Equal(GatherRunState.Idle, runner.State);
        Assert.Equal(2, world.Held);          // both attempts used, not walked away from
        Assert.False(world.NodeOpen);
        Assert.Equal(1, world.Interacts);
        Assert.Contains(world.Log, m => m.Contains("stopping there, as asked"));
        Assert.DoesNotContain(world.Log, m => m.Contains("trying the next"));

        // A fresh start is not still stopping.
        world.Spawned.Add(target.NodeId);
        world.Integrity = 5;
        runner.Begin(target, count: 2, minimumCollectability: 0);
        Run(runner, world);
        Assert.Equal(GatherRunState.Done, runner.State);
    }
}
