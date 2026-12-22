using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClevoControl.App.Controls;
using ClevoControl.Core;
using ClevoControl.Core.Settings;

namespace ClevoControl.App.Pages;

public sealed class FansPage(ControlCenter cc) : AppPage(cc)
{
    private DispatcherTimer? _timer;
    private FanSettings F => Cc.Settings.Fan;

    public static string ModeName(FanMode m) => m switch
    {
        FanMode.Auto => Loc.T("Automatisch (BIOS)", "Automatic (BIOS)"),
        FanMode.Max => Loc.T("Maximum", "Maximum"),
        FanMode.Custom => Loc.T("Eigene Kurve", "Custom curve"),
        FanMode.Static => Loc.T("Feste Drehzahl", "Static speed"),
        _ => m.ToString(),
    };

    public override UIElement Build()
    {
        var root = new StackPanel();
        root.Children.Add(Ui.PageTitle(Loc.T("Lüfter", "Fans")));
        root.Children.Add(Ui.PageSubtitle(Loc.T("Lüfterdrehzahl live sehen und selbst bestimmen.", "Watch fan speeds live and take control.")));

        // Live readouts
        var cpu = Ui.Text("", 22, true);
        var cpuSub = Ui.Text("", 12.5, sub: true);
        var gpu = Ui.Text("", 22, true);
        var gpuSub = Ui.Text("", 12.5, sub: true);
        var live = new Grid();
        live.ColumnDefinitions.Add(new ColumnDefinition());
        live.ColumnDefinitions.Add(new ColumnDefinition());
        var l = Ui.Stack(Ui.Text(Loc.T("CPU-Lüfter", "CPU fan"), 11.5, true, sub: true), cpu, cpuSub);
        var r = Ui.Stack(Ui.Text(Loc.T("GPU-Lüfter", "GPU fan"), 11.5, true, sub: true), gpu, gpuSub);
        Grid.SetColumn(r, 1);
        live.Children.Add(l);
        live.Children.Add(r);
        root.Children.Add(Ui.Card(live));

        // Mode
        var modes = Ui.TileGrid(200, 8);
        var modeTiles = new Dictionary<FanMode, RadioButton>();
        foreach (var m in Enum.GetValues<FanMode>())
        {
            var mode = m;
            var desc = m switch
            {
                FanMode.Auto => Loc.T("Das BIOS regelt", "The BIOS decides"),
                FanMode.Max => Loc.T("Volle Kühlung, laut", "Full cooling, loud"),
                FanMode.Custom => Loc.T("Deine Kurve unten", "Your curve below"),
                FanMode.Static => Loc.T("Konstante Geschwindigkeit", "Constant speed"),
                _ => m.ToString(),
            };
            var icon = m switch { FanMode.Auto => Icons.Auto, FanMode.Max => Icons.Max, FanMode.Static => Icons.Gauge, _ => Icons.Edit };
            var tile = Ui.Tile(icon, ModeName(m), desc, F.Mode == m, "fanmode", () => { F.Mode = mode; Cc.ApplyFans(); Cc.Store.SaveSoon(); }, 170);
            modeTiles[m] = tile;
            modes.Children.Add(tile);
        }
        var modeStack = Ui.Stack(modes,
            Ui.Switch(Loc.T("Eigene Lüftereinstellung pro Leistungsprofil", "Separate fan settings per performance profile"), F.PerProfile, v =>
            {
                F.PerProfile = v;
                if (v) Cc.InitFanProfiles();
                Cc.Store.SaveSoon();
            }, Loc.T($"Modus und Kurven gelten dann nur für das aktuelle Profil ({PowerPage.ProfileName(Cc.Settings.Power.Profile)}). Wechselst du das Profil, werden dessen Lüftereinstellungen geladen.",
                     $"Mode and curves then only apply to the current profile ({PowerPage.ProfileName(Cc.Settings.Power.Profile)}). Switching the profile loads its fan settings.")));
        root.Children.Add(Ui.Card(modeStack, Loc.T("Modus", "Mode"), icon: Icons.Gauge, indent: false));
        var staticSpeed = Ui.Stack(
            Ui.SliderRow(Loc.T("Feste Lüfterdrehzahl", "Fixed fan speed"), 0, 100, F.StaticDuty, value =>
            {
                F.StaticDuty = (int)value;
                F.Mode = FanMode.Static;
                modeTiles[FanMode.Static].IsChecked = true;
                Cc.ApplyFans();
                Cc.Store.SaveSoon();
            }, value => $"{value:0} %"),
            Ui.Text(Loc.T("Hält CPU- und GPU-Lüfter konstant auf diesem Wert.",
                "Holds CPU and GPU fans at this speed."), 12, sub: true));
        root.Children.Add(Ui.Card(staticSpeed, Loc.T("Feste Drehzahl", "Static speed"), icon: Icons.Gauge));
        Cc.FanSettingsSwapped += OnSwapped;

        // Curves
        var cpuCurve = new FanCurveEditor(F.CpuCurve);
        var gpuCurve = new FanCurveEditor(F.GpuCurve);
        cpuCurve.Changed += () => OnCurveEdited();
        gpuCurve.Changed += () => OnCurveEdited();
        var curves = new StackPanel();
        curves.Children.Add(Ui.Text("CPU", 13, true, bottom: 4));
        curves.Children.Add(cpuCurve);
        curves.Children.Add(Ui.Text("GPU", 13, true, bottom: 4));
        curves.Children.Add(gpuCurve);
        curves.Children.Add(Ui.Switch(Loc.T("GPU-Lüfter reagiert auch auf CPU-Temperatur", "GPU fan also follows CPU temperature"), F.GpuFollowsCpu,
            v => { F.GpuFollowsCpu = v; Cc.ApplyFans(); }, Loc.T("Empfohlen – CPU und GPU teilen sich meist die Heatpipes.", "Recommended – CPU and GPU usually share heat pipes.")));
        var ramp = Ui.SliderRow(Loc.T("Lüfter höchstens so schnell herunterregeln", "Max. fan slow-down speed"), 1, 20, F.RampDownPerSecond,
            v => { F.RampDownPerSecond = (int)v; Cc.ApplyFans(); }, v => Loc.T($"{v:0} % pro Sekunde", $"{v:0} % per second"), 1);
        if (ramp is StackPanel rampStack)
            rampStack.Children.Insert(1, Ui.Text(Loc.T("Verhindert ständiges Auf und Ab", "Prevents constant up and down"), 12, sub: true));
        curves.Children.Add(ramp);
        WrapPanel presets = null!;
        presets = Ui.Wrap(
            PresetLabel(),
            Ui.Button(Loc.T("Leise Kurve", "Quiet curve"), () => SetPreset([new(45, 0), new(60, 25), new(70, 40), new(80, 70), new(90, 100)])),
            Ui.Button(Loc.T("Ausgewogene Kurve", "Balanced curve"), () => SetPreset(FanSettings.DefaultCurve())),
            Ui.Button(Loc.T("Kühle Kurve", "Cool curve"), () => SetPreset([new(35, 35), new(50, 50), new(60, 65), new(70, 80), new(80, 100)])));
        curves.Children.Add(presets);
        var safety = Ui.InfoBar(Loc.T("Sicherheitsnetz für die eigene Lüfterkurve: Ab 70 °C mindestens 35 %, ab 80 °C mindestens 70 %, ab 88 °C immer 100 %. Bei Fehlern und im Standby übernimmt automatisch wieder das BIOS; beim Beenden bleiben manuelle Modi nur auf Wunsch aktiv (Einstellungen).",
                "Custom-curve safety floor: from 70 °C at least 35 %, from 80 °C at least 70 %, and from 88 °C always 100%. On errors and during sleep the BIOS takes over; manual modes stay active on exit only if requested (Settings)."));
        curves.Children.Add(safety);
        root.Children.Add(Ui.Card(curves, Loc.T("Eigene Lüfterkurve", "Custom fan curve"),
            Loc.T("Punkte mit der Maus ziehen oder mit Tab/Pfeiltasten auswählen und verschieben (↑↓ Leistung, Strg+←→ Temperatur). Sobald du die Kurve änderst, wird „Eigene Kurve“ aktiv.",
                "Drag the points, or select them with Tab/arrow keys and move them (↑↓ duty, Ctrl+←→ temperature). As soon as you change the curve, “Custom curve” becomes active."), Icons.Edit, indent: false));

        void Refresh()
        {
            var s = Cc.Sensors.Latest;
            cpu.Text = $"{s.Cpu.Rpm} RPM";
            cpuSub.Text = $"{s.Cpu.TemperatureC} °C · {s.Cpu.DutyPercent} %";
            gpu.Text = $"{s.Gpu.Rpm} RPM";
            gpuSub.Text = $"{s.Gpu.TemperatureC} °C · {s.Gpu.DutyPercent} %";
            cpuCurve.CurrentTemperature = s.Cpu.TemperatureC;
            gpuCurve.CurrentTemperature = F.GpuFollowsCpu ? Math.Max(s.Gpu.TemperatureC, s.Cpu.TemperatureC) : s.Gpu.TemperatureC;
            gpuCurve.MarkerPrefix = F.GpuFollowsCpu ? "max(CPU,GPU) " : null;
            var accent = ((SolidColorBrush)Application.Current.FindResource("AccentFillColorDefaultBrush")).Color;
            cpuCurve.Accent = gpuCurve.Accent = accent;
            cpuCurve.InvalidateVisual();
            gpuCurve.InvalidateVisual();
        }
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Refresh();
        return root;

        void SetPreset(List<FanCurvePoint> pts)
        {
            // Keep a copy of both curves (and the mode) for undo.
            var oldCpu = Copy(F.CpuCurve);
            var oldGpu = Copy(F.GpuCurve);
            var oldMode = F.Mode;
            Replace(F.CpuCurve, pts);
            Replace(F.GpuCurve, pts);
            Cc.ApplyFans();
            SwitchToCustom();
            cpuCurve.InvalidateVisual();
            gpuCurve.InvalidateVisual();
            Ui.ShowUndo(curves, Loc.T("Kurve ersetzt", "Curve replaced"), () =>
            {
                Replace(F.CpuCurve, oldCpu);
                Replace(F.GpuCurve, oldGpu);
                Cc.ApplyFans();
                if (oldMode != F.Mode && modeTiles.TryGetValue(oldMode, out var t)) t.IsChecked = true;
                Cc.Store.SaveSoon();
                cpuCurve.InvalidateVisual();
                gpuCurve.InvalidateVisual();
            }, curves.Children.IndexOf(presets) + 1);
        }

        void OnCurveEdited()
        {
            Cc.ApplyFans();
            SwitchToCustom();
        }

        // Selects the "Custom curve" tile in place (its action sets the mode and applies it).
        void SwitchToCustom()
        {
            if (F.Mode == FanMode.Custom) return;
            modeTiles[FanMode.Custom].IsChecked = true;
            if (F.Mode != FanMode.Custom)
            {
                F.Mode = FanMode.Custom;
                Cc.ApplyFans();
            }
            Cc.Store.SaveSoon();
        }
    }

    private static List<FanCurvePoint> Copy(List<FanCurvePoint> pts) => pts.Select(p => new FanCurvePoint(p.Temperature, p.Duty)).ToList();

    private static void Replace(List<FanCurvePoint> target, List<FanCurvePoint> pts)
    {
        var copy = Copy(pts);
        target.Clear();
        target.AddRange(copy);
    }

    private static TextBlock PresetLabel()
    {
        var t = Ui.Text(Loc.T("Vorlage laden:", "Load preset:"), 13, sub: true);
        t.VerticalAlignment = VerticalAlignment.Center;
        t.Margin = new Thickness(0, 0, 12, 8);
        return t;
    }

    public override void OnLeave()
    {
        _timer?.Stop();
        Cc.FanSettingsSwapped -= OnSwapped;
    }

    // The profile changed and with it the fan settings: rebuild the page so the editors show the new curves.
    private void OnSwapped() => Application.Current.Dispatcher.BeginInvoke(() =>
    {
        if (Application.Current.MainWindow is MainWindow w && w.IsVisible) w.Navigate("fans");
    });
}
