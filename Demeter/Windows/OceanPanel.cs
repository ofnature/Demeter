using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Demeter.Config;
using Demeter.Services.Fishing.Ocean;
using Demeter.Services.Gathering;

namespace Demeter.Windows;

/// <summary>Everything the Ocean Fishing panel reads.</summary>
public sealed record OceanPanelDeps(
    DemeterConfig Config,
    Action SaveConfig,
    IOceanVoyageSource Voyage,
    Func<bool> KuganeOpen,
    Func<bool> OceanUnlocked,
    Func<int> FisherLevel,
    VoyageFisher? Fisher = null,
    SellListDeps? Selling = null,
    OceanSignUp? SignUp = null,
    Func<bool>? FreeTrial = null);

/// <summary>
/// The Ocean Fishing mode: when the next boat goes, which route, where to go after, and what the
/// voyage under way is doing. Queued for a boat, Demeter signs up at Dryskthota when its sign-up opens
/// (<see cref="OceanSignUp"/>) and, once aboard, fishes the voyage by itself (<see cref="VoyageFisher"/>).
/// </summary>
public sealed class OceanPanel
{
    /// <summary>"All the Fish in the Sea", in Limsa Lominsa: the quest that opens ocean fishing.</summary>
    public const uint UnlockQuest = 69379;

    private readonly OceanPanelDeps _d;

    public OceanPanel(OceanPanelDeps deps) => _d = deps;

    public void Draw()
    {
        DrawNeeds();
        DrawNextBoat();
        DrawSettings();
        DrawVoyage();
        if (_d.Selling is { } selling)
        {
            DemeterTheme.SectionHeader("CATCH");
            SellListView.Draw(selling);
        }
    }

    private void DrawNeeds()
    {
        if (_d.FisherLevel() <= 0)
            DemeterTheme.TextWrappedColored(DemeterTheme.StatusRed, "Fisher is not unlocked on this character.");
        else if (!_d.OceanUnlocked())
            DemeterTheme.TextWrappedColored(DemeterTheme.StatusYellow, "Ocean fishing is not open yet: it needs the quest \"All the Fish in the Sea\" in Limsa Lominsa.");
    }

    private void DrawNextBoat()
    {
        DemeterTheme.SectionHeader("NEXT BOAT");
        var now = DateTime.UtcNow;
        var signUp = OceanSchedule.NextSignUp(now);
        var leaves = signUp + OceanSchedule.SignUp;
        if (OceanSchedule.SignUpOpen(now))
            ImGui.TextColored(DemeterTheme.StatusGreen, $"Sign-up open — closes in {Clock(leaves - now)}");
        else
            ImGui.TextColored(DemeterTheme.TextSecondary, $"Sign-up opens in {Clock(signUp - now)}");
        DemeterTheme.TextWrappedColored(DemeterTheme.TextDisabled, $"Boat leaves at {leaves.ToLocalTime():HH:mm} your time");
        DrawQueue(now, signUp, leaves);
    }

    /// <summary>Queue for one boat: Demeter signs up when its window opens (bait first) and fishes the voyage.</summary>
    private void DrawQueue(DateTime now, DateTime signUp, DateTime leaves)
    {
        if (_d.Voyage.Read() is not null)
            return;
        var cfg = _d.Config;
        var sign = _d.SignUp;
        if (sign is { Busy: true })
        {
            DemeterTheme.TextWrappedColored(DemeterTheme.WakeFoam, $"Signing up: {sign.Status}");
            if (ImGui.Button("Stop##oceanSignUpStop"))
            {
                sign.Cancel();
                cfg.OceanQueuedFor = null;
                _d.SaveConfig();
            }
            return;
        }
        if (sign is { State: OceanSignUpState.Faulted, Status.Length: > 0 })
            DemeterTheme.TextWrappedColored(DemeterTheme.StatusYellow, $"Last sign-up: {sign.Status}");

        if (cfg.OceanQueuedFor is { } queued)
        {
            var boat = queued + OceanSchedule.SignUp;
            ImGui.TextColored(DemeterTheme.StatusGreen, $"Queued for the {boat.ToLocalTime():HH:mm} boat");
            DemeterTheme.TextWrappedColored(DemeterTheme.TextDisabled, now < queued
                ? $"Demeter goes to Dryskthota in {Clock(queued - now)}, bait bought first."
                : "Sign-up is open: Demeter goes as soon as the character is free.");
            if (!cfg.Enabled)
                DemeterTheme.TextWrappedColored(DemeterTheme.StatusYellow, "Demeter is switched off: it will not go until it is on.");
            if (ImGui.Button("Unqueue##oceanUnqueue"))
            {
                cfg.OceanQueuedFor = null;
                _d.SaveConfig();
            }
            return;
        }

        if (ImGui.Button($"Queue for the {leaves.ToLocalTime():HH:mm} boat##oceanQueue"))
        {
            cfg.OceanQueuedFor = signUp;
            _d.SaveConfig();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("One voyage: when its sign-up opens, Demeter makes up the bait, registers with Dryskthota on the Limsa Lominsa docks, boards, fishes the voyage and sells the catch.");
    }

    private void DrawSettings()
    {
        DemeterTheme.SectionHeader("SETTINGS");
        var cfg = _d.Config;
        var kugane = _d.KuganeOpen();
        var route = kugane ? cfg.OceanRoute : OceanRoute.Indigo;

        // Labels above, combos the full width: the edge tab's pop-out is narrow.
        ImGui.TextColored(DemeterTheme.TextSecondary, "Route");
        ImGui.SetNextItemWidth(-1f);
        using (ImRaii.Disabled(!kugane))
        {
            if (ImGui.BeginCombo("##oceanRoute", RouteLabel(route)))
            {
                foreach (var r in Enum.GetValues<OceanRoute>())
                    if (ImGui.Selectable(RouteLabel(r), r == route))
                    {
                        cfg.OceanRoute = r;
                        _d.SaveConfig();
                    }
                ImGui.EndCombo();
            }
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(kugane ? "Indigo leaves from Limsa Lominsa, Ruby from Kugane." : "Indigo, from Limsa Lominsa. The Ruby route is offered once Kugane's aetheryte is attuned.");

        ImGui.TextColored(DemeterTheme.TextSecondary, "Afterwards");
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.BeginCombo("##oceanHome", GatherHomeCommands.Label(cfg.OceanHome)))
        {
            foreach (var home in Enum.GetValues<GatherHome>())
                if (ImGui.Selectable(GatherHomeCommands.Label(home), home == cfg.OceanHome))
                {
                    cfg.OceanHome = home;
                    _d.SaveConfig();
                }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Where to go once the voyage is over and the catch is sold (and its spectral-current fish desynthesized).");

        // Bait made up before boarding: the three baits, or lures on a free trial (300 gil each, lost only on a failed hook).
        var trial = _d.FreeTrial?.Invoke() == true;
        ImGui.TextColored(DemeterTheme.TextSecondary, trial ? "Lures to carry" : "Bait to carry (each)");
        var stock = trial ? cfg.LureStock : cfg.OceanBaitStock;
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.InputInt("##oceanBaitStock", ref stock, 5))
        {
            if (trial)
                cfg.LureStock = Math.Clamp(stock, 1, 999);
            else
                cfg.OceanBaitStock = Math.Clamp(stock, 1, 999);
            _d.SaveConfig();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(trial
                ? "Free trial: Versatile Lures are made up to this before signing up — from the saddlebag, then bought beside Dryskthota (300 gil each)."
                : "Ragworm, Krill and Plump Worm are each made up to this before signing up — from the saddlebag, then bought beside Dryskthota.");
    }

    private void DrawVoyage()
    {
        DemeterTheme.SectionHeader("VOYAGE");
        if (_d.Voyage.Read() is not { } v)
        {
            ImGui.TextColored(DemeterTheme.TextDisabled, "Not on a voyage.");
            return;
        }
        DemeterTheme.TextWrappedColored(DemeterTheme.Accent, $"{v.RouteName} ({OceanSchedule.RouteOf(v.RouteId)} route {v.RouteId})");
        DemeterTheme.TextWrappedColored(DemeterTheme.TextPrimary, $"Stop {v.Zone + 1} of 3: {v.ZoneName}");
        ImGui.TextColored(DemeterTheme.TextSecondary, StatusText(v.Status));
        if (v.Spectral)
            ImGui.TextColored(DemeterTheme.StatusGreen, "Spectral current!");
        DrawFishing();
    }

    private void DrawFishing()
    {
        if (_d.Fisher is not { } fisher)
            return;
        if (fisher.Status.Length > 0)
            DemeterTheme.TextWrappedColored(DemeterTheme.WakeFoam, fisher.Status);
        else if (!_d.Config.Enabled)
            DemeterTheme.TextWrappedColored(DemeterTheme.TextDisabled, "Not fishing: Demeter is off.");
        if (fisher.Landed.Count > 0)
            ImGui.TextColored(DemeterTheme.TextSecondary, $"Landed this voyage: {fisher.Landed.Values.Sum()}");
    }

    private static string RouteLabel(OceanRoute route) => route switch
    {
        OceanRoute.Indigo => "Indigo (Limsa)",
        OceanRoute.Ruby => "Ruby (Kugane)",
        _ => route.ToString(),
    };

    private static string StatusText(VoyageStatus status) => status switch
    {
        VoyageStatus.WaitingForPlayers => "Waiting for everyone to board",
        VoyageStatus.SwitchingZone => "Sailing to the next stop",
        VoyageStatus.Fishing => "Fishing",
        VoyageStatus.NewZone => "Arriving at a new stop",
        VoyageStatus.Finished => "Voyage over",
        _ => status.ToString(),
    };

    private static string Clock(TimeSpan t)
        => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
}
