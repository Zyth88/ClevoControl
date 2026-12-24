using System.Windows;
using System.Windows.Controls;
using ClevoControl.Core;
using ClevoControl.Core.Services;

namespace ClevoControl.App.Pages;

public sealed class SettingsPage(ControlCenter cc) : AppPage(cc)
{
    public const string RepoUrl = "https://github.com/Jannik99/ClevoControl";

    public override UIElement Build()
    {
        var g = Cc.Settings.General;
        var root = new StackPanel();
        root.Children.Add(Ui.PageTitle("Settings"));
        root.Children.Add(Ui.PageSubtitle("App behaviour and startup"));

        var s = new StackPanel();
        s.Children.Add(AutostartSwitch(Cc, "Start with Windows"));
        s.Children.Add(Ui.Switch("Start minimized on autostart", g.StartMinimized, v => { g.StartMinimized = v; Cc.Store.SaveSoon(); }));
        s.Children.Add(Ui.Switch("Keep running in the tray when closed", g.CloseToTray, v => { g.CloseToTray = v; Cc.Store.SaveSoon(); },
            "Custom fan curves only run while the app is running."));
        // The toggle shows the inverted restore value. Software curves are always restored on exit.
        s.Children.Add(Ui.Switch("Keep manual fan speed when the app exits", !g.RestoreAutoFanOnExit,
            v => { g.RestoreAutoFanOnExit = !v; Cc.Store.SaveSoon(); },
            "Applies to maximum and static speed. Custom fan curves are always handed back to the BIOS on exit."));
        root.Children.Add(Ui.Card(s, "General", icon: Icons.Settings));
        root.Children.Add(VendorCard());
        return root;
    }

    // ------------------------------------------------------------------ vendor software at startup

    /// <summary>
    /// Card with the autostart entries of Clevo's own software (found by <see cref="VendorAutostart"/>), each
    /// with a toggle. Discovery and switching run off the UI thread; a failed or cancelled switch flips back.
    /// </summary>
    private static UIElement VendorCard()
    {
        var body = new StackPanel();
        body.Children.Add(Ui.Text("Looking for startup entries …", 13, sub: true));
        var card = Ui.Card(body, "Vendor software at startup",
            "Keeps Clevo's own programs from starting at sign-in and overriding fans or light. You can turn them back on at any time.",
            icon: Icons.Power);
        Task.Run(() =>
        {
            IReadOnlyList<VendorStartupItem> items;
            IReadOnlyList<string> running;
            try { items = VendorAutostart.Discover(); }
            catch (Exception ex) { Log.Error("VendorAutostart", ex); items = []; }
            try { running = VendorAutostart.RunningControlApps(); }
            catch { running = []; }
            Application.Current?.Dispatcher.BeginInvoke(() => FillVendorCard(body, items, running));
        });
        return card;
    }

    private static void FillVendorCard(StackPanel body, IReadOnlyList<VendorStartupItem> items, IReadOnlyList<string> running)
    {
        body.Children.Clear();
        if (items.Count == 0)
            body.Children.Add(Ui.Text("No startup entries of Clevo or TUXEDO software found.", 13, sub: true, bottom: running.Count > 0 ? 12 : 0));
        foreach (var item in items) body.Children.Add(VendorRow(item));
        if (running.Count > 0)
        {
            Button? quit = null;
            quit = Ui.Button("Quit Clevo Control Center now", () =>
            {
                if (MessageBox.Show("Quit Clevo Control Center and the LED keyboard app now? Unsaved settings in them are lost.",
                        "ClevoControl", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                VendorAutostart.QuitControlApps();
                quit!.Visibility = Visibility.Collapsed;
            }, icon: Icons.Delete);
            quit.HorizontalAlignment = HorizontalAlignment.Left;
            quit.Margin = new Thickness(0, 4, 0, 0);
            body.Children.Add(quit);
        }
        Ui.TrimBottom(body.Children.Count > 0 ? body.Children[^1] : null);
    }

    /// <summary>
    /// The "start with Windows" switch. Reading and changing the autostart starts schtasks, so both
    /// run off the UI thread; the switch is disabled meanwhile and then shows the real state.
    /// </summary>
    internal static Grid AutostartSwitch(ControlCenter cc, string label, string? description = null)
    {
        var exe = Environment.ProcessPath ?? "";
        var current = cc.Settings.General.StartWithWindows;
        var busy = true;
        CheckBox? toggle = null;
        toggle = Ui.Toggle(current, v =>
        {
            if (busy || v == current) return;
            busy = true;
            toggle!.IsEnabled = false;
            Run(() => Autostart.Set(v, exe));
        });
        var row = Ui.Row(label, toggle, description);
        toggle.IsEnabled = false;
        Run(null);
        return row;

        void Run(Action? change) => Task.Run(() =>
        {
            string? error = null;
            try { change?.Invoke(); }
            catch (Exception ex) { Log.Error("Autostart", ex); error = ex.Message; }
            var enabled = Autostart.IsEnabled;
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                current = enabled;
                cc.Settings.General.StartWithWindows = enabled;
                cc.Store.SaveSoon();
                toggle!.IsChecked = enabled;
                toggle.IsEnabled = true;
                busy = false;
                if (error is not null)
                    MessageBox.Show("Could not change autostart: " + error,
                        "ClevoControl", MessageBoxButton.OK, MessageBoxImage.Warning);
            });
        });
    }

    private static UIElement VendorRow(VendorStartupItem item)
    {
        var box = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        var status = Ui.Text("", 12, sub: true);
        status.Visibility = Visibility.Collapsed;
        var current = item.Enabled;
        var reverting = false;
        CheckBox? toggle = null;
        toggle = Ui.Toggle(item.Enabled, v =>
        {
            if (reverting || v == current) return;
            toggle!.IsEnabled = false;
            status.Visibility = Visibility.Collapsed;
            Task.Run(() =>
            {
                var ok = VendorAutostart.SetEnabled(item, v, out var error);
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    toggle.IsEnabled = true;
                    if (ok) { current = v; Log.Info($"Vendor autostart {item.Id} → {(v ? "on" : "off")}"); return; }
                    reverting = true;
                    toggle.IsChecked = current;
                    reverting = false;
                    status.Text = "Not changed: " + (error ?? "?");
                    status.Visibility = Visibility.Visible;
                });
            });
        });
        box.Children.Add(Ui.Row(item.Name, toggle, item.Description + "\n" + VendorAutostart.KindLabel(item), bottom: 0));
        if (item.Warning is { } w)
        {
            var warn = Ui.Text(w, 12);
            warn.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");
            warn.Margin = new Thickness(0, 4, 0, 0);
            box.Children.Add(warn);
        }
        box.Children.Add(status);
        return box;
    }
}
