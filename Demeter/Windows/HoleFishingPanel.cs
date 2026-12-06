using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Demeter.Config;
using Demeter.Services.Fishing;

namespace Demeter.Windows;

/// <summary>Everything the Hole Fishing panel reads.</summary>
public sealed record HoleFishingPanelDeps(
    DemeterConfig Config,
    Action SaveConfig,
    HoleFishing Run,
    FishSpots Spots,
    FishingHoles Records,
    FishCatalog Fish,
    Func<int> FisherLevel,
    Func<FishingHole, bool> Reachable,
    Func<uint, int> ItemCount,
    Func<uint, bool> HasStatus,
    Func<DateTime?> BigManualUsed,
    Func<bool> OtherBusy,
    Action<FishingHole> Start,
    Func<bool> FreeTrial,
    Func<uint, int?> InSaddlebag,
    SellListDeps? Selling = null);

/// <summary>
/// The Hole Fishing mode, for levelling Fisher: pick a hole (the best for the level is picked for
/// you), and Demeter fishes it dry — every bite hooked, stand point after stand point — with the bait
/// most of its fish bite on and the gathering EXP manuals kept up.
/// </summary>
public sealed class HoleFishingPanel
{
    private readonly HoleFishingPanelDeps _d;
    private List<FishingHole> _choices = [];
    private int _choicesLevel = -1;

    public HoleFishingPanel(HoleFishingPanelDeps deps) => _d = deps;

    public void Draw()
    {
        var level = _d.FisherLevel();
        if (level <= 0)
        {
            DemeterTheme.TextWrappedColored(DemeterTheme.StatusRed, "Fisher is not unlocked on this character.");
            return;
        }
        var hole = DrawHole(level);
        DrawBait(hole);
        DrawManuals();
        DrawRun(hole);
    }

    /// <summary>
    /// Holes at or under the Fisher's level that Demeter can get to and knows where to stand at,
    /// highest level first: the top one is the best EXP for the level.
    /// </summary>
    private List<FishingHole> Choices(int level)
    {
        if (level == _choicesLevel)
            return _choices;
        _choicesLevel = level;
        _choices = _d.Spots.Holes
            .Where(h => h.Level <= level && _d.Records.StandsAt(h.Id).Count > 0
                        && HoleFishing.BaitsFor(h.Id, _d.Fish, _d.Spots.FishAt, _d.Records, _d.FreeTrial()).Count > 0 && _d.Reachable(h))
            .OrderByDescending(h => h.Level)
            .ThenBy(h => h.Name)
            .ToList();
        return _choices;
    }

    private FishingHole? DrawHole(int level)
    {
        DemeterTheme.SectionHeader("HOLE");
        var choices = Choices(level);
        if (choices.Count == 0)
        {
            DemeterTheme.TextWrappedColored(DemeterTheme.StatusYellow, $"No hole at Lv {level} or under that Demeter can get to.");
            return null;
        }
        var cfg = _d.Config;
        var chosen = choices.FirstOrDefault(h => h.Id == cfg.HoleFishingHole) ?? choices[0];
        ImGui.TextColored(DemeterTheme.TextSecondary, $"Fisher Lv {level}");
        ImGui.SetNextItemWidth(-1f);
        using (ImRaii.Disabled(_d.Run.Busy))
        {
            if (ImGui.BeginCombo("##holeFishingHole", Label(chosen)))
            {
                foreach (var h in choices)
                    if (ImGui.Selectable(Label(h), h.Id == chosen.Id))
                    {
                        cfg.HoleFishingHole = h.Id;
                        _d.SaveConfig();
                    }
                ImGui.EndCombo();
            }
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Holes at your Fisher level or under, highest first — the first is the best EXP. "
                             + "Only holes Demeter can get to and knows where to stand at.");
        if (cfg.HoleFishingHole == 0 || cfg.HoleFishingHole != chosen.Id)
            DemeterTheme.TextWrappedColored(DemeterTheme.TextDisabled, "The best hole for your level is picked until you choose one.");
        return chosen;
    }

    private void DrawBait(FishingHole? hole)
    {
        if (hole is null)
            return;
        DemeterTheme.SectionHeader("BAIT");
        var baits = HoleFishing.BaitsFor(hole.Id, _d.Fish, _d.Spots.FishAt, _d.Records, _d.FreeTrial());
        DrawSaddlebag(baits);
        var held = baits.FirstOrDefault(b => _d.ItemCount(b.Bait) > 0);
        if (held.Bait == 0)
        {
            var lure = baits.Any(b => b.Bait == HoleFishing.VersatileLure);
            DemeterTheme.TextWrappedColored(lure ? DemeterTheme.StatusYellow : DemeterTheme.StatusRed, lure
                ? "No bait for it in the bag — Demeter buys Versatile Lures at the Limsa docks first."
                : $"No bait for it in the bag — buy {_d.Spots.ItemName(baits[0].Bait)}.");
            DrawLures(baits);
            return;
        }
        DrawLures(baits);
        var colour = held.Bait == baits[0].Bait ? DemeterTheme.StatusGreen : DemeterTheme.StatusYellow;
        DemeterTheme.TextWrappedColored(colour,
            $"{_d.Spots.ItemName(held.Bait)} ×{_d.ItemCount(held.Bait)} — {held.Fish} of the fish here bite on it");
        if (held.Bait != baits[0].Bait)
            DemeterTheme.TextWrappedColored(DemeterTheme.TextDisabled,
                $"{_d.Spots.ItemName(baits[0].Bait)} would suit it better ({baits[0].Fish} fish).");
    }

    /// <summary>What the game's item search remembers of the hole's baits in the chocobo saddlebag.</summary>
    private void DrawSaddlebag(IReadOnlyList<(uint Bait, int Fish)> baits)
    {
        var there = baits.Select(b => (b.Bait, Count: _d.InSaddlebag(b.Bait) ?? 0)).Where(b => b.Count > 0).ToList();
        if (there.Count == 0)
            return;
        DemeterTheme.TextWrappedColored(DemeterTheme.TextSecondary,
            "In the saddlebag: " + string.Join(", ", there.Select(b => $"{_d.Spots.ItemName(b.Bait)} ×{b.Count}")) + " — taken out when fishing starts.");
    }

    /// <summary>The lure stock to buy up to, where the lure works here.</summary>
    private void DrawLures(IReadOnlyList<(uint Bait, int Fish)> baits)
    {
        if (!baits.Any(b => b.Bait == HoleFishing.VersatileLure))
            return;
        var stock = _d.Config.LureStock;
        ImGui.SetNextItemWidth(90f);
        if (ImGui.InputInt("Lures to buy up to##lureStock", ref stock, 5))
        {
            _d.Config.LureStock = Math.Clamp(stock, 1, 999);
            _d.SaveConfig();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(_d.FreeTrial()
                ? $"Free trial: under {HoleFishing.LowLures} lures, Demeter buys up to this many at the Limsa Lominsa docks (300 gil each) before going, and again if they run out."
                : "Bought at the Limsa Lominsa docks (300 gil each) only when no bait of the hole's own is in the bag.");
    }

    private void DrawManuals()
    {
        DemeterTheme.SectionHeader("MANUALS");
        var any = false;
        foreach (var manual in HoleFishing.Manuals)
        {
            var count = _d.ItemCount(manual.ItemId);
            var up = manual.Status is { } status
                ? _d.HasStatus(status)
                : _d.BigManualUsed() is { } last && DateTime.UtcNow - last < manual.Lasts;
            if (count <= 0 && !up)
                continue;
            any = true;
            var state = up ? "up" : "used when fishing starts";
            ImGui.TextColored(up ? DemeterTheme.StatusGreen : DemeterTheme.TextSecondary, $"{manual.Name} ×{count} · {state}");
        }
        if (!any)
            DemeterTheme.TextWrappedColored(DemeterTheme.TextDisabled, "No Survival Manual in the bag.");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Squadron: +20% gathering EXP for 2 hours, used again whenever it drops.\n"
                             + "Revised / Commercial: +150% for 18 hours. They show no status, so Demeter uses one only if it\n"
                             + "has not used one in the last 18 hours — one you read yourself, it does not know about.");
    }

    private void DrawRun(FishingHole? hole)
    {
        DemeterTheme.SectionHeader("RUN");
        var run = _d.Run;
        if (run.Busy)
        {
            if (DemeterTheme.IconTextButton(FontAwesomeIcon.Stop, "Stop", DemeterTheme.RedDark, "Stop now; the line is reeled in."))
                run.Cancel();
            DemeterTheme.TextWrappedColored(DemeterTheme.WakeFoam, run.Status);
        }
        else
        {
            using (ImRaii.Disabled(hole is null || _d.OtherBusy()))
            {
                if (DemeterTheme.IconTextButton(FontAwesomeIcon.Fish, "Fish it dry", DemeterTheme.GreenDark,
                        "Go to the hole and hook every bite, moving to its next stand point each time the fish sense something amiss, "
                        + "until every one is fished out.") && hole is not null)
                    _d.Start(hole);
            }
            if (run.State is HoleFishingState.Done or HoleFishingState.Faulted && run.Status.Length > 0)
                DemeterTheme.TextWrappedColored(run.State == HoleFishingState.Faulted ? DemeterTheme.StatusRed : DemeterTheme.StatusGreen, run.Status);
        }
        var landed = run.Landed;
        if (landed.Count > 0)
            DemeterTheme.TextWrappedColored(DemeterTheme.TextSecondary,
                "Landed: " + string.Join(", ", landed.Select(kv => $"{_d.Spots.ItemName(kv.Key)} ×{kv.Value}")));
        if (_d.Selling is { } selling)
            SellListView.Draw(selling);
    }

    private static string Label(FishingHole h) => $"Lv {h.Level} · {h.Name} — {h.ZoneName}";
}
