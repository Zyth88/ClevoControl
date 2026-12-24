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
        PerformanceProfile.Quiet => "Quiet",
        PerformanceProfile.PowerSaving => "Power saving",
        PerformanceProfile.Performance => "Max performance",
        PerformanceProfile.Entertainment => "Balanced",
        _ => p.ToString(),
    };

    public static IEnumerable<(PerformanceProfile, string)> ProfileItems() => ProfileOrder.Select(p => (p, ProfileName(p)));

    // Tiles are updated in place after a profile or Windows power mode change.
    private readonly List<(PerformanceProfile Profile, RadioButton Tile)> _profileTiles = [];
    private readonly List<(WindowsPowerMode Mode, RadioButton Tile)> _modeTiles = [];
    private bool _syncing;
    private Border? _autoInfo;

    public override UIElement Build()
    {
        _profileTiles.Clear();
        _modeTiles.Clear();
        var root = new StackPanel();
        root.Children.Add(Ui.PageTitle("Performance"));
        root.Children.Add(Ui.PageSubtitle("Performance profile."));
        root.Children.Add(ProfileCard());
        root.Children.Add(AutoSwitchCard());
        // The AC/battery switch changes the profile in the background: keep the tiles in step.
        Cc.StatusChanged += OnStatusChanged;
        return root;
    }

    public override void OnLeave() => Cc.StatusChanged -= OnStatusChanged;

    private void OnStatusChanged() => System.Windows.Application.Current?.Dispatcher.BeginInvoke(SyncTiles);

    /// <summary>Selects tiles matching the current profile and Windows power mode without running their actions.</summary>
    private void SyncTiles()
    {
        _syncing = true;
        try
        {
            foreach (var (p, t) in _profileTiles) t.IsChecked = P.Profile == p;
            if (PowerService.GetWindowsPowerMode() is { } mode)
                foreach (var (m, t) in _modeTiles) t.IsChecked = m == mode;
        }
        finally { _syncing = false; }
    }

    private void UpdateAutoInfo()
    {
        if (_autoInfo is null) return;
        _autoInfo.Visibility = P.AutoSwitch ? Visibility.Visible : Visibility.Collapsed;
        _autoInfo.Child = Ui.InfoBar($"Switches automatically when you plug in or unplug (charger: {ProfileName(P.ProfileOnAc)}, battery: {ProfileName(P.ProfileOnBattery)})");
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
                PerformanceProfile.PowerSaving => (Icons.BatterySaver, "Longest battery life"),
                PerformanceProfile.Quiet => (Icons.Moon, "Quiet fans, less power"),
                PerformanceProfile.Performance => (Icons.Lightning, "Full power, louder fans"),
                _ => (Icons.Tune, "Default for everyday use and video"),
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

        var currentMode = PowerService.GetWindowsPowerMode();
        var modes = Ui.TileGrid(200, 8);
        foreach (var (mode, title, icon) in new[]
                 {
                     (WindowsPowerMode.BestEfficiency, "Best power efficiency", Icons.BatterySaver),
                     (WindowsPowerMode.Balanced, "Windows: Balanced", Icons.Tune),
                     (WindowsPowerMode.BestPerformance, "Best performance", Icons.Lightning),
                 })
        {
            var selectedMode = mode;
            var tile = Ui.Tile(icon, title, null, currentMode == mode, "winmode", () =>
            {
                if (_syncing) return;
                if (!PowerService.TrySetWindowsPowerMode(selectedMode))
                    MessageBox.Show("Windows could not change the power mode. This feature requires Windows 11 22H2 or newer.", "ClevoControl");
                SyncTiles();
            }, 205);
            _modeTiles.Add((mode, tile));
            modes.Children.Add(tile);
        }
        modes.IsEnabled = !P.SyncWindowsPowerMode;
        var modeHint = Ui.Text("Controlled by the Clevo performance profile. Turn off “Switch too” to choose yourself.", 12, sub: true, bottom: 4);
        modeHint.Visibility = P.SyncWindowsPowerMode ? Visibility.Visible : Visibility.Collapsed;
        var syncWindows = Ui.Switch("Switch Windows power mode too", P.SyncWindowsPowerMode, enabled =>
        {
            P.SyncWindowsPowerMode = enabled;
            modes.IsEnabled = !enabled;
            modeHint.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            Cc.ApplyPower();
            SyncTiles();
        }, "Performance profiles also control Windows power mode.");

        var s = Ui.Stack(_autoInfo, profiles, new Border { Height = 8 }, syncWindows,
            Ui.Text("Windows power mode", 13, true, bottom: 2), modeHint, modes);
        return Ui.Card(s, "Performance profile", "How much power CPU and GPU get.", Icons.Lightning, indent: false);
    }

    private Border AutoSwitchCard()
    {
        var auto = new StackPanel();
        var rates = DisplayService.GetRefreshRates();
        var showRates = rates.Count > 1;
        Grid? acRow = null, batteryRow = null;
        auto.Children.Add(Ui.Switch("Switch automatically", P.AutoSwitch, v =>
            {
                P.AutoSwitch = v;
                acRow!.IsEnabled = batteryRow!.IsEnabled = v;
                Cc.ApplyPower();
                UpdateAutoInfo();
                SyncTiles();
            },
            "Changes the profile when you plug in or unplug the charger."));
        acRow = Ui.Row("Plugged in", Ui.Combo(ProfileItems(), P.ProfileOnAc, p => { P.ProfileOnAc = p; Cc.ApplyPower(); UpdateAutoInfo(); SyncTiles(); }));
        batteryRow = Ui.Row("On battery", Ui.Combo(ProfileItems(), P.ProfileOnBattery, p => { P.ProfileOnBattery = p; Cc.ApplyPower(); UpdateAutoInfo(); SyncTiles(); }),
            bottom: showRates ? 14 : 0);
        acRow.IsEnabled = batteryRow.IsEnabled = P.AutoSwitch;
        auto.Children.Add(acRow);
        auto.Children.Add(batteryRow);

        // Refresh rate: the biggest battery saver on high-Hz laptop panels. Hidden when there is nothing to choose.
        if (showRates)
        {
            auto.Children.Add(Ui.Row("Refresh rate now", Ui.Combo(rates.Select(r => (r, $"{r} Hz")), DisplayService.GetRefreshRate(),
                r => DisplayService.SetRefreshRate(r), 120)));
            auto.Children.Add(Ui.Switch("Lower automatically on battery", P.LowRefreshOnBattery,
                v => { P.LowRefreshOnBattery = v; Cc.ApplyPower(); }, "Saves noticeable power. Highest rate again when plugged in."));
            auto.Children.Add(Ui.Row("Rate on battery", Ui.Combo(rates.Select(r => (r, $"{r} Hz")), rates.OrderBy(r => Math.Abs(r - P.BatteryRefreshRate)).First(),
                r => { P.BatteryRefreshRate = r; Cc.ApplyPower(); }, 120), bottom: 0));
        }
        return Ui.Card(auto, "Battery and charger", icon: Icons.Plug);
    }
}
