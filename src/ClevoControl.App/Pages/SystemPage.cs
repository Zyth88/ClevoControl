using System.Windows;
using System.Windows.Controls;
using ClevoControl.Core;
using ClevoControl.Core.Services;

namespace ClevoControl.App.Pages;

/// <summary>System information for support requests and an overview of Clevo's background software.</summary>
public sealed class SystemPage(ControlCenter cc) : AppPage(cc)
{
    private StackPanel? _components;

    public override UIElement Build()
    {
        var root = new StackPanel();
        root.Children.Add(Ui.PageTitle("About & support"));
        root.Children.Add(Ui.PageSubtitle("System info for bug reports, Clevo background software and about the app."));

        var items = SystemInfoService.Collect(Cc.Hardware);
        var list = new StackPanel();
        foreach (var i in items.Where(i => !i.Key.StartsWith("EC spec", StringComparison.Ordinal) && !i.Key.StartsWith("EC fan", StringComparison.Ordinal)))
        {
            var val = i.Value;
            if (i.Key == "Keyboard type") val = MainWindow.KeyboardTypeText(Cc.Hardware.KeyboardType);
            else if (i.Key == "Driver" && !Cc.Hardware.IsReal) val = "Demo mode (no Clevo driver found)";
            else if (i.Key == "Support check") val = SupportText(val);
            var value = Ui.Text(val, 13);
            value.TextAlignment = TextAlignment.Right;
            value.MaxWidth = 560;
            list.Children.Add(Ui.Row(KeyLabel(i.Key), value, bottom: 8));
        }
        var copy = Ui.Button("Copy for bug report", () =>
        {
            Clipboard.SetText("```\n" + SystemInfoService.AsText(items) + "```");
            MessageBox.Show("Copied. Paste it into your GitHub issue or forum post.", "ClevoControl");
        }, accent: true, icon: Icons.Save);
        var issue = Ui.Button("Report a problem (GitHub)", () =>
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SettingsPage.RepoUrl + "/issues/new") { UseShellExecute = true }), icon: Icons.OpenExternal);
        list.Children.Add(new Border { Height = 6 });
        var log = Ui.Button("Open log file", () =>
        {
            if (System.IO.File.Exists(Log.FilePath)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Log.FilePath) { UseShellExecute = true });
            else MessageBox.Show("No entries yet.", "ClevoControl");
        }, icon: Icons.History);
        list.Children.Add(Ui.Wrap(copy, issue, log));
        root.Children.Add(Ui.Card(list, "System information", icon: Icons.Laptop));

        root.Children.Add(Ui.Card(Ui.Stack(
            Ui.Text(Cc.Store.FilePath, 12, sub: true, bottom: 10),
            Ui.Wrap(Ui.Button("Open folder", () =>
                System.Diagnostics.Process.Start("explorer.exe", System.IO.Path.GetDirectoryName(Cc.Store.FilePath)!), icon: Icons.OpenExternal))),
            "Settings file", icon: Icons.Save));

        root.Children.Add(Ui.Section("Clevo background software"));
        root.Children.Add(Ui.Text("Clevo's own programs keep running next to ClevoControl. Here you see what is running. The annoying popups (caps lock, volume …) come from “Fn hotkeys and OSD”.", 12.5, sub: true, bottom: 10));
        _components = new StackPanel();
        root.Children.Add(_components);
        FillComponents();

        var about = Ui.Stack(
            Ui.Text($"ClevoControl {typeof(SettingsPage).Assembly.GetName().Version?.ToString(3)}", 14, true, bottom: 6),
            Ui.Text("This software was generated with AI (Claude by Anthropic) and tested on a Clevo N9x0TD_TF. It is an unofficial community project and not affiliated with Clevo. Use at your own risk – see license (MIT).", 12.5, sub: true, bottom: 6),
            Ui.Text("Requires the Clevo Control Center driver (InsydeDCHU / AcpiBridge). It is not bundled but loaded from the installed driver.", 12.5, sub: true, bottom: 10),
            Ui.Wrap(Ui.Button("GitHub", () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SettingsPage.RepoUrl) { UseShellExecute = true }), icon: Icons.OpenExternal)));
        var aboutCard = Ui.Card(about, "About ClevoControl", icon: Icons.Info);
        aboutCard.Margin = new Thickness(0, 16, 0, 8);
        root.Children.Add(aboutCard);
        return root;
    }

    private static string KeyLabel(string key) => key switch
    {
        "Model" => "Model",
        "System manufacturer" => "Manufacturer",
        "Mainboard" => "Mainboard",
        "BIOS" => "BIOS version",
        "BIOS date" => "BIOS date",
        "EC firmware" => "EC firmware",
        "CPU" => "Processor",
        "GPU" => "Graphics",
        "RAM" => "Memory",
        "Windows" => "Windows",
        "Keyboard type" => "Keyboard type",
        "Driver" => "Clevo driver",
        "Support check" => "Support check",
        "ClevoControl" => "App version",
        _ => key,
    };

    /// <summary>Formats Core's English support-check verdict for display.</summary>
    private static string SupportText(string value)
    {
        var split = value.IndexOf(": ", StringComparison.Ordinal);
        if (split < 0) return value;
        var verdict = value[..split] switch
        {
            "Supported" => "Supported",
            "Partial" => "Partial",
            "NotSupported" => "Not supported",
            "Unknown" => "Unknown",
            var v => v,
        };
        var summary = value[(split + 2)..];
        summary = summary switch
        {
            "Clevo driver (InsydeDCHU) found." => summary,
            "Clevo driver (InsydeDCHU.dll) not found – install Clevo Control Center / your vendor's driver." =>
                summary,
            "No Clevo interface found – this does not look like a Clevo-based laptop." =>
                summary,

            _ => summary,
        };
        return $"{verdict}: {summary}";
    }

    /// <summary>What a running component can break; null when it does not compete with ClevoControl.</summary>
    private static string? ConflictText(ClevoComponent c) => !c.Running ? null : c.ProcessName switch
    {
        "ControlCenter30" => "may override fans/lighting",
        "LedKeyboardSetting" => "may override the lighting",
        _ => null,
    };

    private void FillComponents()
    {
        _components!.Children.Clear();
        foreach (var c in SystemInfoService.ClevoComponents())
        {
            var comp = c;
            var conflict = ConflictText(comp);
            var state = Ui.Text(conflict is not null ? "running – " + conflict
                : comp.Running ? "running" : "not running", 13, conflict is not null, sub: !comp.Running);
            if (conflict is not null) state.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");
            UIElement control = state;
            if (comp.Running && comp.ProcessName is "FnKey")
            {
                var panel = new StackPanel { Orientation = Orientation.Horizontal };
                state.Margin = new Thickness(0, 0, 12, 0);
                state.VerticalAlignment = VerticalAlignment.Center;
                panel.Children.Add(state);
                panel.Children.Add(Ui.Button("End until sign-out", () =>
                {
                    var ok = MessageBox.Show(
                        "This removes the popups, but Fn functions such as brightness or airplane mode also stop working until the next sign-in. Continue?",
                        "ClevoControl", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (ok == MessageBoxResult.Yes)
                    {
                        SystemInfoService.StopProcess("FnKey");
                        FillComponents();
                    }
                }));
                control = panel;
            }
            _components.Children.Add(Ui.SettingsCard(conflict is not null ? Icons.Warning : comp.Running ? Icons.Auto : Icons.Power,
                comp.Name, comp.Description, control));
        }
    }
}
