using System.Windows;
using ClevoControl.Core;
using ClevoControl.Core.Hardware;
using ClevoControl.Core.Settings;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace ClevoControl.App;

public partial class App : Application
{
    private const string MutexName = "ClevoControl.SingleInstance";
    private const string ShowEventName = "ClevoControl.Show";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private ControlCenter? _cc;
    private MainWindow? _window;
    private Forms.NotifyIcon? _tray;

    public static bool IsExiting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Ui.InstallControlStyles(this);

        // Screenshot runs (developer tool) may run next to an installed instance.
        var isScreenshotRun = e.Args.Contains("--screenshots");
        _mutex = new Mutex(true, isScreenshotRun ? MutexName + ".Screenshots" : MutexName, out var first);
        if (!first)
        {
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
            Shutdown();
            return;
        }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, isScreenshotRun ? ShowEventName + ".Screenshots" : ShowEventName);
        new Thread(() =>
        {
            while (_showEvent.WaitOne()) Dispatcher.BeginInvoke(ShowWindow);
        }) { IsBackground = true }.Start();

        var store = new SettingsStore();
        Loc.Init(store.Current.General.Language);
        var simulate = e.Args.Contains("--simulate");
        var hw = HardwareFactory.Create(simulate);
        Log.Info($"Start ClevoControl {typeof(App).Assembly.GetName().Version} – {hw.Description}, keyboard {hw.KeyboardType}");
        _cc = new ControlCenter(hw, store);
        // Keep the autostart on this exe (a new version elsewhere must not keep starting an old one).
        if (!isScreenshotRun && !simulate) System.Threading.Tasks.Task.Run(() => ClevoControl.Core.Services.Autostart.EnsureCurrent(Environment.ProcessPath));
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.Error("Unhandled exception (app terminates)", args.ExceptionObject as Exception);
            _cc?.Fans.SafeRestoreAuto();
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("UI error", args.Exception);
            MessageBox.Show(Loc.T("Es ist ein Fehler aufgetreten:\n\n", "An error occurred:\n\n") + args.Exception.Message +
                Loc.T("\n\nDie App läuft weiter. Details stehen in der Logdatei (Info & Support → Logdatei öffnen).",
                      "\n\nThe app keeps running. Details are in the log file (About & support → Open log file)."),
                "ClevoControl", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        _window = new MainWindow(_cc);
        CreateTray();

        var shotIndex = Array.IndexOf(e.Args, "--screenshots");
        if (shotIndex >= 0 && shotIndex + 1 < e.Args.Length)
        {
            _window.Show();
            _ = TakeScreenshots(e.Args[shotIndex + 1]);
            return;
        }

        var minimized = e.Args.Contains("--minimized") && store.Current.General.StartMinimized;
        if (!minimized) _window.Show();
        _window.UpdateBackgroundSensorPolling();

        if (!hw.IsReal && !simulate)
        {
            _window.Show();
            MessageBox.Show(_window,
                Loc.T("ClevoControl hat keinen Clevo-Treiber gefunden und läuft im Demo-Modus: Du kannst alles ausprobieren, an der Hardware ändert sich aber nichts.\n\nInstalliere das Clevo Control Center (oder den Treiber deines Laptop-Herstellers), damit die App funktioniert. Technische Details stehen unter „Info & Support“.",
                      "ClevoControl found no Clevo driver and runs in demo mode: you can try everything, but nothing changes on the hardware.\n\nInstall Clevo Control Center (or your laptop vendor's driver) for the app to work. Technical details are under “About & support”."),
                "ClevoControl", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    /// <summary>Developer helper: renders every page to PNG (used for README images and UI checks).</summary>
    private async Task TakeScreenshots(string folder)
    {
        // Renders the app window page by page into PNG files (app content only).
        System.IO.Directory.CreateDirectory(folder);
        _window!.ShowActivated = false;
        _window.Width = 1120;
        _window.Height = Math.Min(SystemParameters.WorkArea.Height - 20, 1000);
        _window.Left = 10;
        _window.Top = 10;
        var scroll = (System.Windows.Controls.ScrollViewer)_window.FindName("ContentScroll");
        foreach (var key in (Environment.GetEnvironmentVariable("CC_SHOTS") ?? "dashboard,lighting,power,fans,battery,monitor,system,settings").Split(','))
        {
            _window.Navigate(key);
            await Task.Delay(2200);
            Capture(System.IO.Path.Combine(folder, key + ".png"));
            if (scroll.ScrollableHeight > 50)
            {
                scroll.ScrollToVerticalOffset(scroll.ViewportHeight - 60);
                await Task.Delay(500);
                Capture(System.IO.Path.Combine(folder, key + "-2.png"));
            }
        }
        ExitApp();

        void Capture(string path)
        {
            // Renders only the app's own visual tree (never the screen), on an opaque Windows 11 base
            // background because the Mica backdrop is composed by DWM and not part of the visual tree.
            var content = (FrameworkElement)_window.Content;
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(content);
            var w = content.ActualWidth;
            var h = content.ActualHeight;
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle((System.Windows.Media.Brush)FindResource("SolidBackgroundFillColorBaseBrush"), null, new Rect(0, 0, w, h));
                dc.DrawRectangle(new System.Windows.Media.VisualBrush(content), null, new Rect(0, 0, w, h));
            }
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(w * dpi.DpiScaleX), (int)(h * dpi.DpiScaleY),
                96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, System.Windows.Media.PixelFormats.Pbgra32);
            bmp.Render(dv);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var fs = System.IO.File.Create(path);
            enc.Save(fs);
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        switch (e.Mode)
        {
            case PowerModes.Suspend: _cc?.OnSuspend(); break;
            case PowerModes.Resume: _cc?.OnResume(); break;
            case PowerModes.StatusChange:
                try { _cc?.CheckPowerSource(); } catch { }
                break;
        }
    }

    private void ShowWindow()
    {
        if (_window is null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void CreateTray()
    {
        var iconStream = GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))?.Stream;
        _tray = new Forms.NotifyIcon
        {
            Icon = iconStream is null ? System.Drawing.SystemIcons.Application : new System.Drawing.Icon(iconStream),
            Text = "ClevoControl",
            Visible = true,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ShowWindow(); };
        _tray.ContextMenuStrip = new Forms.ContextMenuStrip();
        _tray.ContextMenuStrip.Opening += (_, _) => BuildTrayMenu();
        BuildTrayMenu();
    }

    private void BuildTrayMenu()
    {
        if (_tray?.ContextMenuStrip is not { } menu || _cc is null) return;
        menu.Items.Clear();
        menu.Items.Add(Loc.T("Öffnen", "Open"), null, (_, _) => ShowWindow());
        menu.Items.Add(new Forms.ToolStripSeparator());

        var kb = _cc.Settings.Keyboard;
        var light = new Forms.ToolStripMenuItem(Loc.T("Tastaturlicht", "Keyboard light")) { Checked = kb.Enabled };
        light.Click += (_, _) => Dispatcher.Invoke(ToggleKeyboard);
        menu.Items.Add(light);

        var profiles = new Forms.ToolStripMenuItem(Loc.T("Leistungsprofil", "Performance profile"));
        foreach (var p in Pages.PowerPage.ProfileOrder)
        {
            var prof = p;
            var item = new Forms.ToolStripMenuItem(Pages.PowerPage.ProfileName(prof)) { Checked = _cc.Settings.Power.Profile == prof };
            item.Click += (_, _) => Dispatcher.Invoke(() => { _cc.Settings.Power.Profile = prof; _cc.ApplyPower(); });
            profiles.DropDownItems.Add(item);
        }
        menu.Items.Add(profiles);

        var fans = new Forms.ToolStripMenuItem(Loc.T("Lüfter", "Fans"));
        foreach (var m in Enum.GetValues<FanMode>())
        {
            var mode = m;
            var item = new Forms.ToolStripMenuItem(Pages.FansPage.ModeName(mode)) { Checked = _cc.Settings.Fan.Mode == mode };
            item.Click += (_, _) => Dispatcher.Invoke(() =>
            {
                _cc.Settings.Fan.Mode = mode;
                _cc.ApplyFans();
                _window?.UpdateBackgroundSensorPolling();
            });
            fans.DropDownItems.Add(item);
        }
        menu.Items.Add(fans);

        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(Loc.T("Beenden", "Exit"), null, (_, _) => Dispatcher.Invoke(ExitApp));
    }

    public void ToggleKeyboard()
    {
        if (_cc is null) return;
        _cc.Settings.Keyboard.Enabled = !_cc.Settings.Keyboard.Enabled;
        _cc.ApplyKeyboard();
    }

    /// <summary>Once: tells the user that closing the window keeps the app running in the tray.</summary>
    public void ShowTrayHint()
    {
        if (_cc is null || _cc.Settings.General.TrayHintShown) return;
        _cc.Settings.General.TrayHintShown = true;
        _cc.Store.SaveSoon();
        _tray?.ShowBalloonTip(6000, "ClevoControl",
            Loc.T("ClevoControl läuft im Infobereich weiter. Beenden über Rechtsklick → Beenden.",
                  "ClevoControl keeps running in the notification area. To quit, right-click → Exit."), Forms.ToolTipIcon.Info);
    }

    public void ExitApp()
    {
        IsExiting = true;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
        _window?.Close();
        _cc?.Dispose();
        _mutex?.ReleaseMutex();
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (e.Cancel || _cc is null) return;
        // Not Dispose: another app can still cancel the logoff, and ClevoControl would keep running
        // without lighting, sensors or fan control. Save and hand the fans to the firmware instead.
        _cc.Store.SaveNow();
        _cc.Fans.Suspend();
        // Still running after a while: the logoff was cancelled, so take the fans back.
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += (_, _) => { timer.Stop(); if (!IsExiting) _cc?.Fans.Resume(); };
        timer.Start();
    }
}
