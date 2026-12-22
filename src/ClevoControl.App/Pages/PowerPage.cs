using System.Windows;
using System.Windows.Controls;
using ClevoControl.Core;
using ClevoControl.Core.Services;
using ClevoControl.Core.Settings;

namespace ClevoControl.App.Pages;

public sealed class PowerPage(ControlCenter cc) : AppPage(cc)
{
    private PowerSettings P => Cc.Settings.Power;

    /// <summary>Profiles ordered from least to most power (used for tiles, combos and the quick tile).</summary>
    public static readonly PerformanceProfile[] ProfileOrder =
        [PerformanceProfile.PowerSaving, PerformanceProfile.Quiet, PerformanceProfile.Entertainment, PerformanceProfile.Performance];

    public static string ProfileName(PerformanceProfile p) => p switch
    {
        PerformanceProfile.Quiet => Loc.T("Leise", "Quiet"),
        PerformanceProfile.PowerSaving => Loc.T("Stromsparen", "Power saving"),
        PerformanceProfile.Performance => Loc.T("Maximale Leistung", "Max performance"),
        PerformanceProfile.Entertainment => Loc.T("Ausgewogen", "Balanced"),
        _ => p.ToString(),
    };

    public static IEnumerable<(PerformanceProfile, string)> ProfileItems() => ProfileOrder.Select(p => (p, ProfileName(p)));

    // Tiles are updated in place after a profile change.
    private readonly List<(PerformanceProfile Profile, RadioButton Tile)> _profileTiles = [];
    private bool _syncing;
    private Border? _autoInfo;

    public override UIElement Build()
    {
        _profileTiles.Clear();
        var root = new StackPanel();
        root.Children.Add(Ui.PageTitle(Loc.T("Leistung", "Performance")));
        root.Children.Add(Ui.PageSubtitle(Loc.T("Leistungsprofil.", "Performance profile.")));
        root.Children.Add(ProfileCard());
        root.Children.Add(AutoSwitchCard());
        // The AC/battery switch changes the profile in the background: keep the tiles in step.
        Cc.StatusChanged += OnStatusChanged;
        return root;
    }

    public override void OnLeave() => Cc.StatusChanged -= OnStatusChanged;

    private void OnStatusChanged() => System.Windows.Application.Current?.Dispatcher.BeginInvoke(SyncTiles);

    /// <summary>Selects the tile matching the current profile, without running its action.</summary>
    private void SyncTiles()
    {
        _syncing = true;
        try
        {
            foreach (var (p, t) in _profileTiles) t.IsChecked = P.Profile == p;
        }
        finally { _syncing = false; }
    }

    private void UpdateAutoInfo()
    {
        if (_autoInfo is null) return;
        _autoInfo.Visibility = P.AutoSwitch ? Visibility.Visible : Visibility.Collapsed;
        _autoInfo.Child = Ui.InfoBar(Loc.T(
            $"Wird beim Ein-/Ausstecken automatisch umgestellt (Netzteil: {ProfileName(P.ProfileOnAc)}, Akku: {ProfileName(P.ProfileOnBattery)})",
            $"Switches automatically when you plug in or unplug (charger: {ProfileName(P.ProfileOnAc)}, battery: {ProfileName(P.ProfileOnBattery)})"));
    }

    private Border ProfileCard()
    {
        _autoInfo = new Border();
        UpdateAutoInfo();

        var profiles = Ui.TileGrid(160, 8);
        foreach (var p in ProfileOrder)
        {
            var prof = p;
            var (icon, desc) = p switch
            {
                PerformanceProfile.PowerSaving => (Icons.BatterySaver, Loc.T("Längste Akkulaufzeit", "Longest battery life")),
                PerformanceProfile.Quiet => (Icons.Moon, Loc.T("Leise Lüfter, weniger Leistung", "Quiet fans, less power")),
                PerformanceProfile.Performance => (Icons.Lightning, Loc.T("Volle Leistung, lautere Lüfter", "Full power, louder fans")),
                _ => (Icons.Tune, Loc.T("Standard für Alltag und Filme", "Default for everyday use and video")),
            };
            var tile = Ui.Tile(icon, ProfileName(p), desc, P.Profile == p, "profile", () =>
            {
                if (_syncing) return;
                P.Profile = prof;
                Cc.ApplyPower();
                SyncTiles();
            }, 205);
            _profileTiles.Add((p, tile));
            profiles.Children.Add(tile);
        }

        var s = Ui.Stack(_autoInfo, profiles);
        return Ui.Card(s, Loc.T("Leistungsprofil", "Performance profile"), Loc.T("Wie viel Strom CPU und GPU bekommen.", "How much power CPU and GPU get."), Icons.Lightning, indent: false);
    }

    private Border AutoSwitchCard()
    {
        var auto = new StackPanel();
        var rates = DisplayService.GetRefreshRates();
        var showRates = rates.Count > 1;
        Grid? acRow = null, batteryRow = null;
        auto.Children.Add(Ui.Switch(Loc.T("Automatisch umschalten", "Switch automatically"), P.AutoSwitch, v =>
            {
                P.AutoSwitch = v;
                acRow!.IsEnabled = batteryRow!.IsEnabled = v;
                Cc.ApplyPower();
                UpdateAutoInfo();
                SyncTiles();
            },
            Loc.T("Wechselt das Profil, sobald du das Netzteil ein- oder aussteckst.", "Changes the profile when you plug in or unplug the charger.")));
        acRow = Ui.Row(Loc.T("Am Netzteil", "Plugged in"), Ui.Combo(ProfileItems(), P.ProfileOnAc, p => { P.ProfileOnAc = p; Cc.ApplyPower(); UpdateAutoInfo(); SyncTiles(); }));
        batteryRow = Ui.Row(Loc.T("Im Akkubetrieb", "On battery"), Ui.Combo(ProfileItems(), P.ProfileOnBattery, p => { P.ProfileOnBattery = p; Cc.ApplyPower(); UpdateAutoInfo(); SyncTiles(); }),
            bottom: showRates ? 14 : 0);
        acRow.IsEnabled = batteryRow.IsEnabled = P.AutoSwitch;
        auto.Children.Add(acRow);
        auto.Children.Add(batteryRow);

        // Refresh rate: the biggest battery saver on high-Hz laptop panels. Hidden when there is nothing to choose.
        if (showRates)
        {
            auto.Children.Add(Ui.Row(Loc.T("Bildwiederholrate jetzt", "Refresh rate now"), Ui.Combo(rates.Select(r => (r, $"{r} Hz")), DisplayService.GetRefreshRate(),
                r => DisplayService.SetRefreshRate(r), 120)));
            auto.Children.Add(Ui.Switch(Loc.T("Im Akkubetrieb automatisch senken", "Lower automatically on battery"), P.LowRefreshOnBattery,
                v => { P.LowRefreshOnBattery = v; Cc.ApplyPower(); }, Loc.T("Spart spürbar Strom. Am Netzteil wieder die höchste Rate.", "Saves noticeable power. Highest rate again when plugged in.")));
            auto.Children.Add(Ui.Row(Loc.T("Rate im Akkubetrieb", "Rate on battery"), Ui.Combo(rates.Select(r => (r, $"{r} Hz")), rates.OrderBy(r => Math.Abs(r - P.BatteryRefreshRate)).First(),
                r => { P.BatteryRefreshRate = r; Cc.ApplyPower(); }, 120), bottom: 0));
        }
        return Ui.Card(auto, Loc.T("Akku und Netzteil", "Battery and charger"), icon: Icons.Plug);
    }
}
