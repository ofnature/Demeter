using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Demeter.Config;
using Demeter.Services.Fishing;
using Demeter.Services.Fishing.Ocean;
using Demeter.Services.Game;
using Demeter.Services.Gathering;
using Demeter.Services.Ipc;
using Demeter.Services.Travel;
using Demeter.Windows;
using static Demeter.Service;

namespace Demeter;

/// <summary>
/// Demeter — gathering (and, in time, fishing) for the plugin suite.
///
/// <para>
/// The gatherer that grew up inside Odysseus, moved out so that anything can ask for it: the
/// player's own gather lists, Hephaestus's material shortfalls, Odysseus's quest gathers and custom
/// deliveries. Everything here runs off one frame tick, and only one thing drives the character at
/// a time — a list run (the player's, or one another plugin asked for) or a single item for a
/// caller that drives its own flow.
/// </para>
///
/// <para>Design and phased scope live in <c>PLAN.md</c> at the repo root (local-only).</para>
/// </summary>
public sealed class DemeterPlugin : IDalamudPlugin
{
    private const string CommandMain = "/demeter";

    public static string PluginVersion { get; } =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    private readonly WindowSystem _windowSystem = new("Demeter");
    private readonly DemeterConfig _config = null!;
    private readonly GameBasics _game = null!;
    private readonly CompositeGatherer _gatherer = null!;
    private readonly GatherListRunner _lists = null!;
    private readonly GatherGateway _gateway = null!;
    private readonly ItemGateway _items = null!;
    private readonly DemeterIpc _ipc = null!;
    private readonly MainWindow _mainWindow = null!;
    private readonly GatherListsWindow _listsWindow = null!;
    private readonly ItemContextMenu _itemMenu = null!;
    private readonly DebugWindow? _debugWindow;
    private readonly FishWindow _fishWindow = null!;
    private readonly HoleApproach _approach = null!;
    private readonly FishingRun _fishing = null!;
    private readonly GameFisherWorld _fisherWorld = null!;
    private readonly FishSession _session = null!;
    private readonly HoleFishing _holeFishing = null!;
    private readonly VoyageFisher _voyageFisher = null!;
    private readonly IOceanVoyageSource _voyage = null!;
    private readonly OceanSignUp _signUp = null!;
    private readonly FishSeller _seller = null!;
    private readonly FishDesynther _desynther = null!;
    private bool _desynthAfterSell;
    private readonly HashSet<uint> _spectralFish = [];
    private bool _sellAfterLanding;
    private bool _homeAfterVoyage;
    private readonly MenuRecorder _recorder = null!;
    private readonly FishGateway _fishGate = null!;
    private readonly FishScores _scores = null!;
    private readonly FishStand _stand = null!;
    private readonly GpMeter _gp = new();
    private readonly Windows.Dock.DockLayoutShare _dockLayout = null!;
    private bool _listsWereRunning;
    private string? _homeCommand;
    private readonly Func<uint, string> _nameOf = id => $"item {id}";

    /// <summary>How long after being cut off a list run is still picked up again.</summary>
    public static readonly TimeSpan ResumeWithin = TimeSpan.FromMinutes(10);

    /// <summary>How long the character is left to settle, free, before a cut-off run is picked up.</summary>
    private static readonly TimeSpan ResumeSettle = TimeSpan.FromSeconds(5);
    private ListResume? _resume;
    private DateTime _resumeFreeSince;

    /// <summary>Each timed item on the lists, and whether its node was up when last looked at.</summary>
    private readonly Dictionary<uint, bool> _timedUp = new();
    private DateTime _timedLookedAt;

    /// <summary>
    /// Return asks "Return to your home point?" before it goes. Demeter pressed it, so Demeter says
    /// Yes, while the window comes up within a few seconds of the press (Orion's way).
    /// </summary>
    private DateTime? _confirmReturnUntil;
    private static readonly TimeSpan ReturnConfirmWindow = TimeSpan.FromSeconds(8);

    public DemeterPlugin(IDalamudPluginInterface pluginInterface)
    {
        // Create<T> constructs a T. It must be given the service holder, never this plugin — see
        // Service for why that distinction silently kills the client.
        pluginInterface.Create<Service>();
        OpenOwnLog(); // needs the services above; before them it is a load error

        // Everything below is wrapped so a construction failure lands in a file we control —
        // Dalamud's own log stops writing once it hits its size cap.
        try
        {
            _config = PluginInterface.GetPluginConfig() as DemeterConfig ?? new DemeterConfig();
            if (OdysseusGatherSettings.MigrateInto(_config,
                    OdysseusGatherSettings.ReadFile(OdysseusGatherSettings.PathBeside(PluginInterface.ConfigDirectory.FullName))))
            {
                if (_config.GatherLists.Count > 0)
                    Say($"Brought {_config.GatherLists.Count} gather list(s) over from Odysseus.");
                PluginInterface.SavePluginConfig(_config);
            }
            if (_config.Migrate())
                PluginInterface.SavePluginConfig(_config);
            DemeterTheme.SetMode(_config.Theme);

            var aetherytes = new AetheryteCatalog(DataManager, message => Warn(message));
            _game = new GameBasics(ClientState, ObjectTable, Condition, GameGui, DataManager,
                new AriadneIpc(PluginInterface, message => Warn(message)),
                new LifestreamIpc(PluginInterface, message => Warn(message)),
                new DaedalusIpc(PluginInterface), aetherytes,
                new ChatCommandSender(message => Warn(message)),
                message => Say(message));

            // What the character has learned, from the Action sheet: nothing is pressed that is not, and
            // the main window says what each class still lacks and which quest teaches it.
            var abilities = new GatheringAbilities(GameAbilityCatalog.Read(DataManager, message => Warn(message)), _game);
            var gatherWorld = new GameGatherWorld(ClientState, ObjectTable, Condition, GameGui, _game, message => Say(message))
            {
                Abilities = abilities,
            };
            var source = new GatheringSource(DataManager, message => Warn(message));
            var territories = DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>();
            Zones.Name = id => territories.GetRowOrDefault(id)?.PlaceName.ValueNullable?.Name.ExtractText();
            var atlas = new NodeAtlas(NodeAtlas.PathBeside(PluginInterface.AssemblyLocation.DirectoryName), message => Warn(message));
            var nodes = new OwnGatherer(new GatherRunner(gatherWorld, new Traveller(_game)), source, atlas, message => Say(message))
            {
                Enabled = _config.Enabled,
                Workable = t => GatherReadiness.Shows(_game.LevelOfJob(t.ClassJobId), t.Level)
                    && (t.TerritoryId == _game.TerritoryId || _game.RouteTo(t.TerritoryId, t.Spawns[0]) is not null),
                LevelOf = _game.LevelOfJob,
                Unlocked = Unlocked,
            };

            // Fishing, phase 1: what is known about every fish, and when each can next be caught.
            var fish = FishCatalog.Load(FishCatalog.PathBeside(PluginInterface.AssemblyLocation.DirectoryName), message => Warn(message));
            // Phase 2: getting to a hole — the community's recorded stand points, Lifestream and Ariadne
            // to get there, a test cast to prove it, and what worked remembered per hole.
            var holes = FishingHoles.Load(FishingHoles.PathBeside(PluginInterface.AssemblyLocation.DirectoryName), message => Warn(message));
            var holeWorld = new GameFishingWorld(_game, gatherWorld, ObjectTable, Condition, message => Say(message));
            _approach = new HoleApproach(holeWorld, new Traveller(_game), SaveConfig);
            // A place another plugin chose (Selene): walk there in the zone and face the water.
            _stand = new FishStand(holeWorld, new Traveller(_game), () => _game.TerritoryId, () => _game.PlayerPosition);
            // Phase 3: the fisher — cast, judge each bite, hook or let go, mooch, Intuition, stop at the count.
            var spots = new FishSpots(DataManager, message => Warn(message));
            _fisherWorld = new GameFisherWorld(_game, gatherWorld, GameGui, ObjectTable, SigScanner, GameInterop, message => Say(message));
            _fishing = new FishingRun(_fisherWorld, _approach, fish, holes, abilities.Knows, spots.RatesFor, spots.ItemName);
            // Fishing from where the character stands, for a caller that chose the place (Selene's Cosmic missions).
            // Points per fish per mission: shipped with a release, added to by a Debug build as it fishes.
            _scores = FishScores.Load(
            [
                Path.Combine(PluginInterface.AssemblyLocation.DirectoryName ?? string.Empty, "Assets", FishScores.FileName),
                ScoresRecordFile,
            ], message => Warn(message));
            _session = new FishSession(_fisherWorld, () => _game.CurrentClassJob == HoleApproach.Fisher, fish, spots.ItemName,
                abilities.Knows, _scores, () => _fisherWorld.CosmicMission, () => _fisherWorld.CosmicScore);
            // The sell list: what a voyage or Hole Fishing lands is written down per character as it lands.
            _session.ForSaleLanded = OnSellList;
            // "/demeter record": what the game shows and sends while you click through a vendor or the saddlebag by hand.
            _recorder = new MenuRecorder(GameInterop, ObjectTable, TargetManager, spots.ItemName, PluginInterface.ConfigDirectory.FullName);
            var saddlebag = new GameSaddlebag(_game, GameGui, DataManager, message => Say(message));
            var shop = new GameBaitShop(_game, GameGui, ObjectTable, DataManager, message => Say(message));
            // The Hole Fishing mode: a hole fished dry for EXP, stand point after stand point, manuals kept up.
            _holeFishing = new HoleFishing(_fisherWorld, _approach, _session, fish, spots.FishAt, holes, spots.ItemName,
                () => _config.SurvivalManualUsed.TryGetValue(PlayerState.ContentId, out var used) ? used : null,
                at =>
                {
                    _config.SurvivalManualUsed[PlayerState.ContentId] = at;
                    SaveConfig();
                },
                // A free trial fishes on the Versatile Lure first: lost only on a failed hook, and its gil is capped.
                () => Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OnFreeTrial],
                // Lures bought at the Limsa docks when the run would fish on them and is short.
                new BaitBuyer(shop, new Traveller(_game), ShopName,
                    spots.ItemName,
                    item => DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(item)?.PriceMid ?? 0),
                () => _config.LureStock,
                // The hole's baits and lures in the chocobo saddlebag are taken out before anything is bought.
                new SaddlebagFetch(saddlebag, spots.ItemName));
            // The Ocean Fishing mode: once aboard, the voyage is fished with Demeter's own session.
            var voyage = new GameOceanVoyage(DataManager);
            _voyage = voyage;
            // Ashore, when sign-up opens: Dryskthota on the Limsa docks, the route, the Duty Finder's pop.
            _signUp = new OceanSignUp(new GameOceanSignUp(shop, holeWorld, GameGui, message => Say(message)), new Traveller(_game),
                () => voyage.Read() is not null,
                // The baits made up first: out of the saddlebag, then bought beside her.
                new BaitBuyer(shop, new Traveller(_game), ShopName, spots.ItemName,
                    item => DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(item)?.PriceMid ?? 0),
                new SaddlebagFetch(saddlebag, spots.ItemName),
                bait => bait == HoleFishing.VersatileLure ? _config.LureStock : _config.OceanBaitStock,
                () => Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OnFreeTrial],
                spots.ItemName);
            _voyageFisher = new VoyageFisher(voyage, _fisherWorld, _session, fish, spots.FishAt, spots.ItemName,
                () => _config.Enabled && _config.Mode == DemeterMode.OceanFishing,
                () => Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OnFreeTrial],
                new FishStand(holeWorld, new Traveller(_game), () => _game.TerritoryId, () => _game.PlayerPosition),
                () => _game.TerritoryId, () => _game.PlayerPosition,
                spot => holes.ById(spot)?.Bites ?? [],
                Cordials());
            // The sell list is sold at the same merchant: ordinary fish to the vendor, a spectral current's
            // fish (the ones the IKDSpot sheet puts only at a SpotSub) kept back for desynthesis.
            try
            {
                var normal = new HashSet<uint>();
                foreach (var spot in DataManager.GetExcelSheet<Lumina.Excel.Sheets.IKDSpot>())
                {
                    _spectralFish.UnionWith(spots.FishAt(spot.SpotSub.RowId));
                    normal.UnionWith(spots.FishAt(spot.SpotMain.RowId));
                }
                _spectralFish.ExceptWith(normal);
            }
            catch (Exception ex)
            {
                Warn($"Reading the spectral current fish failed: {ex.Message}");
            }
            _seller = new FishSeller(shop, new Traveller(_game), ShopName, spots.ItemName,
                item => DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(item)?.PriceLow ?? 0,
                _spectralFish.Contains,
                () => Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OnFreeTrial]);
            _desynther = new FishDesynther(new GameDesynth(_game, GameGui, DataManager, message => Say(message)), spots.ItemName,
                _spectralFish.Contains);
            var baitShelf = new GameBaitShelf(DataManager,
                fish.All.Where(f => !f.IsOcean && f.Path is { Count: > 0 }).Select(f => f.Path![0]), _game.IsQuestComplete,
                message => Warn(message));
            // Phase 4: fish go wherever gathered items go — the lists, Hephaestus's and Odysseus's gates.
            var fisher = new FishGatherer(fish, spots, holes, _fishing, MemoryFor, _game.LevelOfJob, abilities.Knows)
            {
                Enabled = _config.Enabled,
                Unlocked = Unlocked,
                // Bait the bags are short of, bought before the fish is gone for.
                Shopper = new BaitShopper(shop,
                    new BaitBuyer(shop, new Traveller(_game), ShopName, spots.ItemName, baitShelf.PriceOf),
                    baitShelf, TroubleToReach, _fisherWorld.ItemCount, spots.ItemName)
                {
                    Allowed = () => _config.BuyBait,
                    KeepGil = () => _config.BaitGilToKeep,
                },
            };
            _gatherer = new CompositeGatherer(nodes, fisher);

            var gatherables = new GatherableIndex(DataManager, message => Warn(message));
            _nameOf = gatherables.NameOf;
            gatherables.Include(fish.All.Where(f => !f.IsSpearfish && !f.IsOcean).Select(f => (f.Id, f.Name ?? spots.ItemName(f.Id))));
            _lists = new GatherListRunner(_gatherer, _game.ItemCount, gatherables.NameOf, message => Say(message),
                new GearRepair(_game, message => Say(message)), () => _config.RepairAtPercent, () => _game.FreeBagSlots);

            // The list gate's promise is stricter than the gatherer's own CanGather: a node has to
            // exist AND this character has to be able to work it, because a crafting queue plans
            // on the answer. A fish is the fisher's to answer for.
            GatheringTarget? PlanFor(uint itemId) => _config.Enabled ? nodes.Choose(itemId) : null;
            _items = new ItemGateway(_gatherer, () => _config.Enabled,
                () => _lists.State == GatherListRunState.Running || FishingBusy, message => Say(message));
            _gateway = new GatherGateway(
                _lists,
                _config.GatherLists,
                SaveConfig,
                itemId => fisher.Handles(itemId)
                    ? fisher.CanGather(itemId)
                    : GatherReadiness.CanGather(PlanFor(itemId), _game.LevelOfJob),
                itemId => !_config.Enabled
                    ? "Demeter is switched off"
                    : fisher.Handles(itemId)
                        ? fisher.WhyNot(itemId)
                        : GatherReadiness.WhyNot(PlanFor(itemId), _game.LevelOfJob, $"item {itemId}") ?? "nothing is in the way",
                _game.ItemCount,
                () => _lists.State == GatherListRunState.Running || _items.IsRunning || FishingBusy,
                message => Say(message));
            _fishGate = new FishGateway(_session, _stand, () => _config.Enabled,
                () => _lists.State == GatherListRunState.Running || _items.IsRunning || _approach.Busy || _fishing.Busy || _holeFishing.Busy || _voyageFisher.Busy,
                message => Say(message));

            _fishWindow = new FishWindow(fish, spots, holes, _approach, GoToHole, FishHere, _fishing,
                () => _lists.State == GatherListRunState.Running || _items.IsRunning,
                () => _fisherWorld.CurrentBait is var bait and not 0 ? (bait, _fisherWorld.ItemCount(bait)) : (0u, 0),
                _session, () => _fishGate.Start("{\"requestedBy\":\"Demeter's Fish window\"}"), () => _fishGate.LastRefusal, _gp,
                _stand, request => _fishGate.StandAt(System.Text.Json.JsonSerializer.Serialize(request)),
                () => ObjectTable.LocalPlayer is { } player ? (player.Position, player.Rotation) : null);

            _listsWindow = new GatherListsWindow(_config, SaveConfig, _lists, gatherables, _gatherer, _game.ItemCount,
                () => _items.IsRunning || FishingBusy);
            _itemMenu = new ItemContextMenu(ContextMenu, _config, SaveConfig, gatherables, _listsWindow, message => Say(message));
#if DEBUG
            _debugWindow = new DebugWindow(nodes, gatherWorld);
#endif
            var selling = new SellListDeps(SellList, spots.ItemName, _spectralFish.Contains, _seller, _desynther, SellCatch,
                () => _lists.State == GatherListRunState.Running || _items.IsRunning || FishingBusy);
            _mainWindow = new MainWindow(new MainWindowDeps(
                _config, SaveConfig, _lists, _gateway, _items, _gatherer, gatherables.NameOf, abilities, _game.LevelOfJob,
                PluginLoaded, ToggleLists,
                _debugWindow is null ? null : () => _debugWindow.IsOpen = true,
                StopAll, ShowLogFile,
                new OceanPanel(new OceanPanelDeps(_config, SaveConfig, voyage,
                    () => _game.IsAttuned(KuganeAetheryte), () => _game.IsQuestComplete(OceanPanel.UnlockQuest),
                    () => _game.LevelOfJob(GatherReadiness.Fisher), _voyageFisher, selling, _signUp,
                    () => Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OnFreeTrial])),
                new HoleFishingPanel(new HoleFishingPanelDeps(_config, SaveConfig, _holeFishing, spots, holes, fish,
                    () => _game.LevelOfJob(GatherReadiness.Fisher),
                    hole => hole.TerritoryId == _game.TerritoryId
                            || holes.StandsAt(hole.Id) is { Count: > 0 } stands && _game.RouteTo(hole.TerritoryId, stands[0].Position) is not null,
                    _fisherWorld.ItemCount, _fisherWorld.HasStatus,
                    () => _config.SurvivalManualUsed.TryGetValue(PlayerState.ContentId, out var used) ? used : null,
                    () => _lists.State == GatherListRunState.Running || _items.IsRunning || FishingBusy,
                    hole => FishHoleDry(hole, holes.StandsAt(hole.Id)),
                    () => Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OnFreeTrial],
                    saddlebag.Remembered, selling))));

            _ipc = new DemeterIpc(PluginInterface, IsBusy, RequestStopAfterRun, _gateway, _items, _fishGate, ToggleLists);

            _windowSystem.AddWindow(_mainWindow);
            _windowSystem.AddWindow(_listsWindow);
            _windowSystem.AddWindow(_fishWindow);
            if (_debugWindow is not null)
                _windowSystem.AddWindow(_debugWindow);

            // Minimized, the main window is a tab on the screen edge, stacked with Daedalus's (10),
            // Charon's (20) and Odysseus's (30). Any edge, any spot along it. The gather lists can be
            // a tab of their own beside it.
            _dockLayout = new Windows.Dock.DockLayoutShare(PluginInterface, "Demeter", order: 40);
            _windowSystem.AddWindow(new Windows.Dock.EdgeDockWindow(
            [
                new Windows.Dock.EdgeDockWindow.Tab("main", "Demeter", () => _config.MinimizedToTab, _mainWindow.DrawDocked, Windows.MainWindow.DockedWidth, OpenMain),
                new Windows.Dock.EdgeDockWindow.Tab("lists", "Gather lists", () => _config.ListsMinimizedToTab, _listsWindow.DrawDocked, 560f, _listsWindow.Restore),
            ],
                id => id == "lists" ? (_config.ListsTabEdge, _config.ListsTabAlong) : (_config.EdgeTabEdge, _config.EdgeTabAlong),
                (id, edge, along) =>
                {
                    if (id == "lists")
                    {
                        _config.ListsTabEdge = edge;
                        _config.ListsTabAlong = along;
                    }
                    else
                    {
                        _config.EdgeTabEdge = edge;
                        _config.EdgeTabAlong = along;
                    }
                    SaveConfig();
                },
                _dockLayout,
                () => (_config.MinimizedToTab || _config.ListsMinimizedToTab) && ClientState.IsLoggedIn));

            PluginInterface.UiBuilder.Draw += _windowSystem.Draw;
            PluginInterface.UiBuilder.OpenMainUi += OpenMain;
            PluginInterface.UiBuilder.OpenConfigUi += OpenMain;
            Framework.Update += OnFrameworkUpdate;
            ChatGui.LogMessage += OnLogMessage;

            CommandManager.AddHandler(CommandMain, new CommandInfo(OnCommand)
            {
                HelpMessage = "Open Demeter. \"/demeter lists\" the gather lists, \"/demeter fish\" when and how a fish is caught, \"/demeter stop\" stops gathering, \"/demeter record\" records what you click through by hand (again to stop)"
#if DEBUG
                              + ", \"/demeter debug\" the gathering probes"
#endif
                              + ".",
            });

            // A run an update or reload cut off is picked up again once the character is free.
            if (_config.ResumeLists is { } resume)
            {
                _config.ResumeLists = null;
                SaveConfig();
                if (DateTime.UtcNow - resume.SavedUtc <= ResumeWithin)
                {
                    _resume = resume;
                    Say($"Gather lists: a run was cut off when Demeter unloaded — picking it up again once the character is free.");
                }
            }

            Log.Information($"Demeter v{PluginVersion} loaded.");
        }
        catch (Exception ex)
        {
            WriteStartupError(pluginInterface, ex);
            throw;
        }
    }

    /// <summary>Full exception to <c>startup-error.txt</c> in the plugin's config directory, and to the log.</summary>
    private static void WriteStartupError(IDalamudPluginInterface pluginInterface, Exception ex)
    {
        try
        {
            Log.Error(ex, "Demeter failed to construct.");
            var dir = pluginInterface.ConfigDirectory.FullName;
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "startup-error.txt"), $"{DateTime.Now:O}\nDemeter v{PluginVersion}\n\n{ex}\n");
        }
        catch
        {
            // Nothing left to report to.
        }
    }

    // ── Demeter's own log file ──
    // Dalamud's log stops writing at its size cap, and a run's own narration is the one thing worth
    // having when something goes wrong. So it also goes to demeter.log beside the config, moved
    // aside at start when it grows past a few MB. (Odysseus's pattern.)
    private StreamWriter? _ownLog;

    private void Say(string message) { Log.Information(message); WriteOwn("INF", message); }
    private void Warn(string message) { Log.Warning(message); WriteOwn("WRN", message); }

    private void OpenOwnLog()
    {
        try
        {
            Directory.CreateDirectory(PluginInterface.ConfigDirectory.FullName);
            var file = Path.Combine(PluginInterface.ConfigDirectory.FullName, "demeter.log");
            if (File.Exists(file) && new FileInfo(file).Length > 8_000_000)
                File.Move(file, Path.ChangeExtension(file, ".old.log"), overwrite: true);
            _ownLog = new StreamWriter(file, append: true) { AutoFlush = true };
            WriteOwn("INF", $"— Demeter v{typeof(DemeterPlugin).Assembly.GetName().Version} —");
        }
        catch (Exception ex)
        {
            Log.Warning($"Own log file unavailable ({ex.GetType().Name}: {ex.Message}); Dalamud's log only.");
        }
    }

    /// <summary>Kugane's aetheryte: attuned, the Ruby route is the character's to choose.</summary>
    private const uint KuganeAetheryte = 111;

    /// <summary>Explorer at demeter.log, selected, ready to be dragged into a message.</summary>
    private void ShowLogFile()
    {
        var folder = PluginInterface.ConfigDirectory.FullName;
        var file = Path.Combine(folder, "demeter.log");
        try
        {
            var args = File.Exists(file) ? $"/select,\"{file}\"" : $"\"{folder}\"";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Warn($"Could not open the log's folder ({ex.Message}): {file}");
        }
    }

    private void WriteOwn(string level, string message)
    {
        try { _ownLog?.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}"); }
        catch { /* a log line is never worth a fault */ }
    }

    public void Dispose()
    {
        Zones.Name = null;
        CommandManager.RemoveHandler(CommandMain);
        Framework.Update -= OnFrameworkUpdate;
        ChatGui.LogMessage -= OnLogMessage;
        PluginInterface.UiBuilder.Draw -= _windowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= OpenMain;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenMain;
        try { RememberRunForResume(); } catch { }
        try { StopAll(); } catch { }
        _windowSystem.RemoveAllWindows();
        _ipc?.Dispose();
        _itemMenu?.Dispose();
        _fisherWorld?.Dispose();
        _recorder?.Dispose();
        try { _dockLayout?.Dispose(); } catch { }
        _ownLog?.Dispose();
    }

    /// <summary>
    /// Anything Demeter is driving — what <c>Demeter.IsBusy</c> answers, and what Daedalus fights for.
    /// A trip home still to be sent after a finished run counts: it moves the character on its own.
    /// </summary>
    private bool IsBusy() => _config.Enabled && (_lists.State == GatherListRunState.Running || _items.IsRunning || FishingBusy)
                             || _homeCommand is not null || _homeAfterVoyage;

    /// <summary>
    /// <c>Demeter.RequestStopAfterRun</c>: finish the node or cast in hand, then stop and stay stopped —
    /// no next node, item or cast, and no trip home. Each runner keeps the request until it stops or is
    /// started afresh. False, with nothing armed, when Demeter is idle; asking again changes nothing.
    /// </summary>
    private bool RequestStopAfterRun()
    {
        if (!IsBusy())
            return false;
        _homeCommand = null;
        _homeAfterVoyage = false;
        _lists.RequestStopAfterRun();
        _items.RequestStopAfterRun();
        _voyageFisher.Cancel();
        _signUp.Cancel();
        if (_holeFishing.Busy)
            _holeFishing.StopAfterCast();
        else if (_session.Busy)
            _session.Stop();
        if (_stand.Busy)
            _stand.Cancel();
        if (_fishingDirect)
        {
            if (_fishing.Busy)
                _fishing.StopAfterCast();
            else
                _approach.StopWhenFree();
        }
        return true;
    }

    /// <summary>Going to a hole, or fishing at one — whoever started it.</summary>
    private bool FishingBusy => _approach?.Busy == true || _fishing?.Busy == true || _session?.Busy == true || _stand?.Busy == true
                                || _holeFishing?.Busy == true || _voyageFisher?.Busy == true || _seller?.Busy == true
                                || _desynther?.Busy == true || _signUp?.Busy == true;

    /// <summary>"The fish sense something amiss. Perhaps it is time to try another location."</summary>
    private const uint AmissLogMessage = 3516;

    /// <summary>"You earn a score of N." after a catch on a Cosmic mission.</summary>
    private const uint ScoreLogMessage = 10804;

    /// <summary>"Your score has changed to N." — a mission scored as a whole reports its running total.</summary>
    private const uint ScoreTotalLogMessage = 10805;

    /// <summary>"All stellar mission objectives complete!" — the game puts the rod away.</summary>
    private const uint MissionCompleteLogMessage = 10766;

    /// <summary>The game refusing a cast, by id (the text is the English client's, for the log).</summary>
    private static readonly Dictionary<uint, string> CastRefusedLogMessages = new()
    {
        [10760] = "Unable to fish at this location.",
        [1109] = "Unable to fish at this time.",
        [1123] = "Unable to fish. No bait has been specified.",
    };

    /// <summary>Where a Debug build records the fish scores it sees, beside the config.</summary>
    private static string ScoresRecordFile => Path.Combine(PluginInterface.ConfigDirectory.FullName, FishScores.FileName);

    /// <summary>The game's own messages by their id, so they are heard in every client language.</summary>
    private void OnLogMessage(Dalamud.Game.Chat.ILogMessage message)
    {
        try
        {
            var id = message.LogMessageId;
            if (id == AmissLogMessage)
            {
                _session.Amiss();
                _fishing.Amiss();
            }
            else if (id == MissionCompleteLogMessage)
                _session.MissionComplete();
            else if (CastRefusedLogMessages.TryGetValue(id, out var refused))
                _session.CastRefused(refused);
            else if (id == ScoreTotalLogMessage && _session.State != FishSessionState.Idle)
            {
                if (message.TryGetIntParameter(0, out var total))
                    _session.ScoreChanged(total);
            }
            else if (id == ScoreLogMessage && _session.State != FishSessionState.Idle)
            {
#if DEBUG
                Say($"Score message: {message.FormatLogMessageForDebugging()}");
#endif
                if (message.TryGetIntParameter(0, out var score))
                    _session.Scored(score);
            }
        }
        catch
        {
            // a chat line is never worth a fault
        }
    }

    /// <summary>The fishing run (or the bare approach) was started from the Fish window, so the frame ticks it.
    /// One started by the lists or a gate is ticked by them, through the gatherer.</summary>
    private bool _fishingDirect;

    /// <summary>What Demeter has learned about a hole's stand points, made on first use.</summary>
    private HoleMemory MemoryFor(uint holeId)
    {
        if (!_config.HoleMemory.TryGetValue(holeId, out var memory))
            _config.HoleMemory[holeId] = memory = new HoleMemory();
        return memory;
    }

    /// <summary>The Fish window's "Fish": go to the hole and catch this many of the fish.</summary>
    private void FishHere(FishInfo fish, int count, FishingHole hole, IReadOnlyList<StandPoint> recorded)
    {
        if (!_config.Enabled || _lists.State == GatherListRunState.Running || _items.IsRunning || FishingBusy)
            return;
        _fishingDirect = true;
        _fishing.Begin(fish, count, hole, recorded, MemoryFor(hole.Id));
        Say($"Fishing {fish.Name} ×{count} at {hole.Name} ({hole.ZoneName}).");
    }

    /// <summary>The Hole Fishing mode's "Fish it dry": to the hole, every bite hooked, stand point after stand point.</summary>
    private void FishHoleDry(FishingHole hole, IReadOnlyList<StandPoint> recorded)
    {
        if (!_config.Enabled || _lists.State == GatherListRunState.Running || _items.IsRunning || FishingBusy)
            return;
        _holeFishing.Begin(hole, recorded, MemoryFor(hole.Id));
        Say($"Fishing {hole.Name} ({hole.ZoneName}) dry.");
    }

    /// <summary>The Fish window's "Go there": Fisher on, to the hole, a test cast, reeled in.</summary>
    private void GoToHole(FishingHole hole, IReadOnlyList<StandPoint> recorded)
    {
        if (!_config.Enabled || _lists.State == GatherListRunState.Running || _items.IsRunning || FishingBusy)
            return;
        _fishingDirect = true;
        _approach.KeepFishing = false;
        _approach.Begin(hole, recorded, MemoryFor(hole.Id));
        Say($"Going to {hole.Name} ({hole.ZoneName}) to prove a stand point.");
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        _recorder.Update();
        _gatherer.Enabled = _config.Enabled;

        if (!_config.Enabled)
        {
            if (_lists.State == GatherListRunState.Running || _items.IsRunning || FishingBusy)
                StopAll();
        }

        // The catch report is heard only while a fishing run is going, whoever runs it.
        _fisherWorld.Listening = _fishing.Busy || _session.Busy;
        _gp.Observe(DateTime.UtcNow, _fisherWorld.Gp, _fisherWorld.MaxGp);
        ConfirmReturn();
        WatchTimedNodes();
        ResumeCutOffRun();
#if DEBUG
        // A Debug build records what each fish scores and how long it was, for the release to ship.
        if (_scores.Dirty)
        {
            try { _scores.Save(ScoresRecordFile); }
            catch (Exception ex) { Warn($"Fish scores could not be saved: {ex.Message}"); }
        }
#endif

        // The Ocean Fishing mode, aboard: it starts and ends fishing sessions; the session ticks below.
        _voyageFisher.Tick();

        // Ashore after a voyage: the catch is sold at the merchant beside the landing, once the character can move.
        if (_voyageFisher.TakeLanding())
        {
            _sellAfterLanding = true;
            _homeAfterVoyage = _config.OceanHome != GatherHome.Stay;
        }
        if (_sellAfterLanding && _game.IsReady && !FishingBusy && _lists.State != GatherListRunState.Running && !_items.IsRunning)
        {
            _sellAfterLanding = false;
            SellCatch();
        }
        if (_seller.Busy)
        {
            if (_seller.Tick() is not (FishSellerState.Travelling or FishSellerState.Talking or FishSellerState.Selling or FishSellerState.Closing)
                && _desynthAfterSell)
                DesynthCatch();
            return;
        }
        if (_desynther.Busy)
        {
            _desynther.Tick();
            return;
        }

        // Then home, the voyage's "Afterwards" — once the catch is sold and desynthesized, and the character can act.
        if (_homeAfterVoyage && !_sellAfterLanding && !_desynthAfterSell && !FishingBusy && _game.IsReady && !_game.IsOccupied)
        {
            _homeAfterVoyage = false;
            if (GatherHomeCommands.For(_config.OceanHome) is { } home)
            {
                Say($"Ocean fishing: heading home ({home}).");
                _game.SendChatCommand(home);
                if (home == GatherHomeCommands.For(GatherHome.Return))
                    _confirmReturnUntil = DateTime.UtcNow + ReturnConfirmWindow;
            }
        }

        // The Ocean Fishing mode, ashore: queued for a boat, off to Dryskthota when its sign-up opens.
        if (_signUp.Busy)
        {
            if (_signUp.Tick() is OceanSignUpState.Done or OceanSignUpState.Faulted)
                Unqueue();
            return;
        }
        if (_config.OceanQueuedFor is { } queued && DateTime.UtcNow >= queued + OceanSchedule.SignUp)
        {
            Say("Ocean fishing: the queued boat's sign-up closed without Demeter going — unqueued.");
            Unqueue();
        }
        if (OceanSignUpDue())
        {
            _signUp.Begin(_game.IsAttuned(KuganeAetheryte) ? _config.OceanRoute : OceanRoute.Indigo);
            if (!_signUp.Busy)
                Unqueue();
            return;
        }

        // The Hole Fishing mode: it ticks its own approach and fishing session.
        if (_holeFishing.Busy)
        {
            _holeFishing.Tick();
            return;
        }

        // Walking to a place a gate caller chose (or the Fish window's mark).
        if (_stand.Busy)
        {
            _stand.Tick();
            return;
        }

        // Fishing where the character stands, for a gate caller or the Fish window's "Fish here".
        if (_session.Busy)
        {
            _session.Tick();
            return;
        }

        // Started from the Fish window: "Fish" (the run ticks its own approach) or "Go there".
        if (_fishingDirect)
        {
            if (_fishing.Busy)
            {
                _fishing.Tick();
                return;
            }
            if (_approach.Busy)
            {
                _approach.Tick();
                return;
            }
            _fishingDirect = false;
        }

        // A single item for a caller that drives its own flow (Odysseus).
        if (_items.IsRunning)
        {
            _items.Tick();
            return;
        }

        // The lists — the player's, or one another plugin asked for — own the frame while they run.
        if (_lists.State == GatherListRunState.Running)
        {
            _listsWereRunning = true;
            _lists.Tick();
            _gateway.Tick();
            return;
        }
        if (_listsWereRunning)
        {
            _listsWereRunning = false;
            _gateway.Tick();
            // Remove-completed is per list, applied once the run has ended however it ended.
            var pruned = 0;
            foreach (var list in _config.GatherLists)
                if (list.RemoveCompleted)
                    pruned += list.Items.RemoveAll(i => _game.ItemCount(i.ItemId) >= i.TargetCount);
            if (pruned > 0)
            {
                SaveConfig();
                Say($"Gather lists: removed {pruned} completed item(s).");
            }
            // Going home is for a run that finished, not one you stopped (or asked to stop after its
            // node: whoever asked is about to move the character). A request says for itself
            // whether to go home; the player's "Afterwards" is for the player's own runs, and sending
            // a crafter to the estate between crafts is not one.
            var requested = _gateway.TakeEndedRequest(out var requestWantsHome);
            if (_lists.State == GatherListRunState.Done && !_lists.StopAfterRunRequested && (!requested || requestWantsHome))
                _homeCommand = GatherHomeCommands.For(_config.GatherHome);
        }
        // Sent once the character can act — the last node's window has only just shut.
        if (_homeCommand is { } goHome && _game.IsReady && !_game.IsOccupied)
        {
            _homeCommand = null;
            Say($"Gather lists: heading home ({goHome}).");
            _game.SendChatCommand(goHome);
            if (goHome == GatherHomeCommands.For(GatherHome.Return))
                _confirmReturnUntil = DateTime.UtcNow + ReturnConfirmWindow;
        }
    }

    /// <summary>
    /// Unloading mid-run (an update, a reload): the player's own list run is written down to be
    /// picked up again. One another plugin asked for is not — its caller is gone too — and nor is
    /// one that was asked to stop after its node.
    /// </summary>
    private void RememberRunForResume()
    {
        if (_lists.State != GatherListRunState.Running || _gateway.IsRunning || _lists.StopAfterRunRequested)
            return;
        _config.ResumeLists = new ListResume
        {
            Lists = _lists.ListNames.ToList(),
            ContentId = PlayerState.ContentId,
            SavedUtc = DateTime.UtcNow,
        };
        PluginInterface.SavePluginConfig(_config);
        Say($"Gather lists: Demeter is unloading mid-run — it picks the run up again when it is back (within {ResumeWithin.TotalMinutes:0} minutes).");
    }

    private void ResumeCutOffRun()
    {
        if (_resume is not { } resume)
            return;
        var now = DateTime.UtcNow;
        string? dropped = null;
        if (now - resume.SavedUtc > ResumeWithin)
            dropped = $"{ResumeWithin.TotalMinutes:0} minutes went by first";
        else if (_lists.State == GatherListRunState.Running || _items.IsRunning || FishingBusy)
            dropped = "something else was started first";
        else if (ClientState.IsLoggedIn && PlayerState.ContentId != 0 && PlayerState.ContentId != resume.ContentId)
            dropped = "a different character is logged in";
        if (dropped is not null)
        {
            _resume = null;
            Say($"Gather lists: the run cut off by the reload is not picked up again — {dropped}.");
            return;
        }

        if (!_config.Enabled || !ClientState.IsLoggedIn || !_game.IsReady || _game.IsOccupied)
        {
            _resumeFreeSince = default;
            return;
        }
        if (_resumeFreeSince == default)
            _resumeFreeSince = now;
        if (now - _resumeFreeSince < ResumeSettle)
            return;

        _resume = null;
        var lists = _config.GatherLists
            .Where(l => resume.Lists.Contains(l.Name))
            .Select(l => new GatherList { Name = l.Name, Enabled = true, Items = l.Items })
            .ToList();
        if (lists.Count == 0)
            Say("Gather lists: the run cut off by the reload is not picked up again — its lists are gone.");
        else if (!_lists.Begin(lists, " again after Demeter reloaded"))
            Say($"Gather lists: picking the run up again after the reload — {_lists.Status}");
    }

    /// <summary>
    /// A line in the log whenever a timed item on the lists has its node come up, with what Demeter
    /// is doing at the time — so a window that came and went with nothing gathered says why.
    /// </summary>
    private void WatchTimedNodes()
    {
        var now = DateTime.UtcNow;
        if (now - _timedLookedAt < TimeSpan.FromSeconds(1) || !ClientState.IsLoggedIn)
            return;
        _timedLookedAt = now;

        var wanted = new Dictionary<uint, int>();
        foreach (var list in _config.GatherLists)
            foreach (var item in list.Items)
                if (item.TargetCount > 0)
                    wanted[item.ItemId] = Math.Max(wanted.GetValueOrDefault(item.ItemId), item.TargetCount);

        foreach (var (item, target) in wanted)
        {
            if (_gatherer.WaitFor(item, now) is null)
            {
                _timedUp.Remove(item);   // not timed
                continue;
            }
            var up = _gatherer.UpFor(item, now) is not null;
            var seen = _timedUp.TryGetValue(item, out var was);
            _timedUp[item] = up;
            if (!up || (seen && was))
                continue;

            var minute = (int)EorzeaClock.MinuteOfDay(now);
            var doing = _lists.State == GatherListRunState.Running
                ? $"gather lists running{(_gateway.IsRunning ? $" for {_gateway.RequestedBy}" : string.Empty)}: {_lists.Status}"
                : _items.IsRunning ? "gathering a single item for another plugin"
                : FishingBusy ? "fishing"
                : !_config.Enabled ? "Demeter is switched off"
                : "gather lists not running";
            Say($"{_nameOf(item)}: its timed node is up ({minute / 60:00}:{minute % 60:00} ET; {_game.ItemCount(item)}/{target} held) — {doing}.");
        }
    }

    private void ConfirmReturn()
    {
        if (_confirmReturnUntil is not { } until)
            return;
        if (DateTime.UtcNow > until)
        {
            _confirmReturnUntil = null;
            return;
        }
        if (!_game.IsAddonVisible("SelectYesno"))
            return;
        _game.SelectYesNo(true);
        _confirmReturnUntil = null;
    }

    private string ShopName(uint shopId)
        => DataManager.GetExcelSheet<Lumina.Excel.Sheets.GilShop>().GetRowOrDefault(shopId)?.Name.ExtractText() ?? string.Empty;

    /// <summary>
    /// Bait merchants in order: a city before open country (where a festival's sellers stand in the
    /// sheets all year), then this zone, then a zone with an aetheryte of its own, then across the
    /// aethernet. Null when there is no way there.
    /// </summary>
    private int? TroubleToReach(BaitVendor vendor)
    {
        var city = DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(vendor.TerritoryId)?.TerritoryIntendedUse.RowId == GameBaitShelf.City;
        int? trip = vendor.TerritoryId == _game.TerritoryId ? 0
            : _game.RouteTo(vendor.TerritoryId, vendor.Position) is { } route ? route.AethernetName is null ? 1 : 2 : null;
        return trip + (city ? 0 : 10);
    }

    /// <summary>"Sell the catch", or a voyage just ended: the sell list sold at the Limsa docks merchant.</summary>
    private void SellCatch()
    {
        if (!_config.Enabled || _lists.State == GatherListRunState.Running || _items.IsRunning || FishingBusy)
        {
            Say("Not selling: Demeter is busy with something else.");
            return;
        }
        if (!_config.SellList.TryGetValue(PlayerState.ContentId, out var list) || list.Count == 0)
        {
            Say("The sell list is empty.");
            return;
        }
        _seller.Begin(list, SaveConfig);
        // Then the spectral current's fish are desynthesized: straight away when nothing was to be sold.
        _desynthAfterSell = true;
        if (!_seller.Busy)
            DesynthCatch();
    }

    private void DesynthCatch()
    {
        _desynthAfterSell = false;
        if (_config.SellList.TryGetValue(PlayerState.ContentId, out var list) && _desynther.Waiting(list) > 0)
            _desynther.Begin(list, SaveConfig);
    }

    private IReadOnlyDictionary<uint, int>? SellList() => _config.SellList.GetValueOrDefault(PlayerState.ContentId);

    private void OnSellList(uint fish, int amount)
    {
        var id = PlayerState.ContentId;
        if (id == 0 || amount <= 0)
            return;
        if (!_config.SellList.TryGetValue(id, out var list))
            _config.SellList[id] = list = new Dictionary<uint, int>();
        list[fish] = list.GetValueOrDefault(fish) + amount;
        SaveConfig();
    }

    /// <summary>Queued for the boat whose sign-up is open now, in the Ocean Fishing mode, and the character free and ashore.</summary>
    private bool OceanSignUpDue()
    {
        var now = DateTime.UtcNow;
        return _config.Enabled && _config.Mode == DemeterMode.OceanFishing
               && OceanSchedule.SignUpOpen(now)
               && _config.OceanQueuedFor is { } queued && Math.Abs((queued - OceanSchedule.NextSignUp(now)).TotalMinutes) < 1
               && _game.IsReady && _voyage.Read() is null
               && !FishingBusy && _lists.State != GatherListRunState.Running && !_items.IsRunning
               && _game.LevelOfJob(GatherReadiness.Fisher) > 0 && _game.IsQuestComplete(OceanPanel.UnlockQuest);
    }

    /// <summary>One voyage per queue: boarded, given up or stopped, it is not gone for again.</summary>
    private void Unqueue()
    {
        if (_config.OceanQueuedFor is null)
            return;
        _config.OceanQueuedFor = null;
        SaveConfig();
    }

    private void StopAll()
    {
        _confirmReturnUntil = null;
        _holeFishing.Cancel();
        _voyageFisher.Cancel();
        _signUp.Cancel();
        Unqueue();
        _seller.Cancel();
        _desynther.Cancel();
        _sellAfterLanding = false;
        _homeAfterVoyage = false;
        _desynthAfterSell = false;
        if (_session.Busy)
            _session.Cancel();
        _stand.Cancel();
        if (_fishing.Busy)
            _fishing.Cancel();
        if (_approach.Busy)
            _approach.Cancel();
        _gateway.Stop();
        if (_lists.State == GatherListRunState.Running)
            _lists.Stop();
        _items.Stop();
    }

    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "lists":
            case "gather":
                _listsWindow.Restore();
                break;
            case "fish":
                _fishWindow.IsOpen = true;
                break;
            case "stop":
                StopAll();
                break;
            case "record":
                Say(_recorder.Toggle());
                break;
#if DEBUG
            case "debug":
                if (_debugWindow is not null)
                    _debugWindow.IsOpen = true;
                break;
#endif
            default:
                OpenMain();
                break;
        }
    }

    /// <summary>The lists window open or shut; from the edge tab, back to the window.</summary>
    /// <summary>A folklore tome read, or a quest done: what a node or a fish waits on before it shows.</summary>
    private bool Unlocked(Services.Gathering.GatheringUnlock unlock)
        => unlock.IsFolklore ? _game.FolkloreRead(unlock.FolkloreClass, unlock.FolkloreIndex) : _game.UnlockDone(unlock.QuestId);

    private void ToggleLists()
    {
        if (_config.ListsMinimizedToTab)
            _listsWindow.Restore();
        else
            _listsWindow.IsOpen = !_listsWindow.IsOpen;
    }

    private static bool PluginLoaded(string internalName)
    {
        try
        {
            return PluginInterface.InstalledPlugins.Any(p => p.IsLoaded && string.Equals(p.InternalName, internalName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// The cordials a spectral current may use, found by name in the Item sheet (GP restored, NQ: Hi-Cordial
    /// 400, Cordial 300, Watered Cordial 150). One that is not found is left out, with a warning.
    /// </summary>
    private IReadOnlyList<Services.Fishing.Ocean.Cordial> Cordials()
    {
        var wanted = new Dictionary<string, int> { ["Hi-Cordial"] = 400, ["Cordial"] = 300, ["Watered Cordial"] = 150 };
        var found = new List<Services.Fishing.Ocean.Cordial>();
        try
        {
            foreach (var item in DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>())
            {
                var name = item.Name.ExtractText();
                if (wanted.Remove(name, out var restores))
                    found.Add(new Services.Fishing.Ocean.Cordial(item.RowId, name, restores));
                if (wanted.Count == 0)
                    break;
            }
        }
        catch (Exception ex)
        {
            Warn($"Reading the cordials failed: {ex.Message}");
        }
        foreach (var missing in wanted.Keys)
            Warn($"No item named {missing}: it is not used in a spectral current.");
        return found;
    }

    /// <summary>The ordinary window — out of the edge tab, if it was minimized there.</summary>
    private void OpenMain()
    {
        if (_config.MinimizedToTab)
        {
            _config.MinimizedToTab = false;
            SaveConfig();
        }
        _mainWindow.IsOpen = true;
    }

    private void SaveConfig()
    {
        DemeterTheme.SetMode(_config.Theme);
        PluginInterface.SavePluginConfig(_config);
    }
}
