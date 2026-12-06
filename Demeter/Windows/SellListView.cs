using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Demeter.Services.Fishing;

namespace Demeter.Windows;

/// <summary>What selling the catch reads and does, shared by the Ocean and Hole Fishing tabs.</summary>
public sealed record SellListDeps(
    Func<IReadOnlyDictionary<uint, int>?> List,
    Func<uint, string> NameOf,
    Func<uint, bool> ForDesynth,
    FishSeller Seller,
    FishDesynther Desynther,
    Action Sell,
    Func<bool> OtherBusy);

/// <summary>The sell list (fish named on hover), "Sell the catch", and how the selling goes.</summary>
public static class SellListView
{
    public static void Draw(SellListDeps d)
    {
        var list = d.List();
        var total = list?.Values.Sum() ?? 0;
        if (list is null || total == 0)
            ImGui.TextColored(DemeterTheme.TextDisabled, "Sell list: empty");
        else
        {
            var desynth = list.Where(l => d.ForDesynth(l.Key)).Sum(l => l.Value);
            ImGui.TextColored(DemeterTheme.TextSecondary, $"Sell list: {total} fish" + (desynth > 0 ? $" ({desynth} for desynthesis)" : string.Empty));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Fish Demeter caught on a voyage or fishing a hole. The vendor gets the ordinary ones; "
                                 + "a spectral current's are kept for desynthesis.\n"
                                 + string.Join("\n", list.Where(l => l.Value > 0).OrderByDescending(l => l.Value)
                                     .Select(l => $"{d.NameOf(l.Key)} ×{l.Value}{(d.ForDesynth(l.Key) ? " (desynth)" : string.Empty)}")));
        }

        var seller = d.Seller;
        var desynther = d.Desynther;
        if (seller.Busy || desynther.Busy)
        {
            if (DemeterTheme.IconTextButton(FontAwesomeIcon.Stop, "Stop##sell", DemeterTheme.RedDark, "Stop selling and desynthesizing."))
            {
                seller.Cancel();
                desynther.Cancel();
            }
            ImGui.SameLine();
            ImGui.TextColored(DemeterTheme.WakeFoam, seller.Busy ? seller.Status : desynther.Status);
            return;
        }
        using (ImRaii.Disabled(total == 0 || d.OtherBusy()))
        {
            if (DemeterTheme.IconTextButton(FontAwesomeIcon.Coins, "Sell the catch", DemeterTheme.GreenDark,
                    "Go to the merchant & mender at the Limsa Lominsa docks and sell the ordinary fish on the sell list "
                    + "(never past the gil cap), then desynthesize the spectral current's fish. After a voyage this happens by itself."))
                d.Sell();
        }
        if (seller.State is FishSellerState.Done or FishSellerState.Faulted && seller.Status.Length > 0)
            DemeterTheme.TextWrappedColored(seller.State == FishSellerState.Faulted ? DemeterTheme.StatusRed : DemeterTheme.StatusGreen, seller.Status);
        if (desynther.State is FishDesyntherState.Done or FishDesyntherState.Faulted && desynther.Status.Length > 0)
            DemeterTheme.TextWrappedColored(desynther.State == FishDesyntherState.Faulted ? DemeterTheme.StatusRed : DemeterTheme.StatusGreen, desynther.Status);
    }
}
