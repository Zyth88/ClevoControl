using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClevoControl.App.Controls;
using ClevoControl.Core;
using ClevoControl.Core.Lighting;
using ClevoControl.Core.Settings;

namespace ClevoControl.App.Pages;

public sealed class LightingPage(ControlCenter cc) : AppPage(cc)
{
    private KeyboardSettings Kb => Cc.Settings.Keyboard;
    private Border? _preview;
    private System.Windows.Media.Effects.DropShadowEffect? _glow;

    public override UIElement Build()
    {
        var root = new StackPanel();
        root.Children.Add(Ui.PageTitle(Loc.T("Beleuchtung", "Lighting")));
        root.Children.Add(Ui.PageSubtitle(Loc.T("Eine feste Farbe für deine Tastatur, mit Helligkeits- und Leerlaufsteuerung.", "One fixed keyboard color, with brightness and idle controls.")));

        // Preview
        _preview = new Border { Height = 70, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 0, 0, 18) };
        _glow = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 40, ShadowDepth = 0, Opacity = 0.9 };
        _preview.Effect = _glow;
        root.Children.Add(_preview);
        Cc.Lighting.ColorChanged += OnLightingColorChanged;
        var previewColor = Cc.Lighting.KeyboardIsOn ? Cc.Lighting.CurrentColor : RgbColor.Black;
        _preview.Background = previewColor.ToBrush();
        _glow.Color = previewColor.ToWpf();

        root.Children.Add(BuildColorCard());
        root.Children.Add(Ui.Card(Ui.Stack(
            Ui.Switch(Loc.T("Beleuchtung an", "Light on"), Kb.Enabled, on => { Kb.Enabled = on; Cc.ApplyKeyboard(); }),
            Ui.SliderRow(Loc.T("Helligkeit", "Brightness"), 0, 100, Kb.Brightness, v => { Kb.Brightness = (int)v; Cc.ApplyKeyboard(); }, v => $"{v:0} %"),
            Ui.Row(Loc.T("Aus bei Inaktivität", "Off when idle"),
                Ui.Combo(new[] { 0, 1, 2, 5, 10, 15, 30, 60 }.Select(m => (m, m == 0 ? Loc.T("nie", "never") : $"{m} min")), Kb.IdleTimeoutMinutes,
                    m => { Kb.IdleTimeoutMinutes = m; Cc.ApplyKeyboard(); }, 120),
                Loc.T("Geht beim nächsten Tastendruck wieder an", "Turns back on with the next key press"), 0)
        ), Loc.T("Allgemein", "General"), icon: Icons.Brightness));

        root.Children.Add(BuildWhiteBalance());
        root.Children.Add(BuildRearLightBarCard());
        return root;
    }

    public override void OnLeave() => Cc.Lighting.ColorChanged -= OnLightingColorChanged;

    private void OnLightingColorChanged(RgbColor color) => Application.Current.Dispatcher.BeginInvoke(() =>
    {
        if (_preview is null || _glow is null) return;
        _preview.Background = color.ToBrush();
        _glow.Color = color.ToWpf();
    });

    private Border BuildRearLightBarCard()
    {
        var lightBar = Cc.Hardware.ChassisLightBar;
        if (lightBar is null)
            return Ui.Card(Ui.Text(Loc.T("Kein kompatibler ITE-Lichtleisten-Controller erkannt.", "No compatible ITE light-bar controller detected."), 13, sub: true),
                Loc.T("Hintere Lichtleiste", "Rear light bar"), icon: Icons.Lamp);

        var settings = Cc.Settings.RearLightBar;
        var content = new StackPanel();
        var status = Ui.Text(Cc.ChassisLightBarError is { } error
            ? Loc.T($"Fehler: {error}", $"Error: {error}")
            : Loc.T("Lichtleisten-Controller erkannt. Die Segmentsteuerung ist experimentell.",
                "Light-bar controller detected. Segment-level control is experimental."), 12, sub: true);
        void Apply()
        {
            Cc.ApplyChassisLightBar();
            status.Text = Cc.ChassisLightBarError is { } message
                ? Loc.T($"Fehler: {message}", $"Error: {message}")
                : Loc.T("Änderung angewendet.", "Change applied.");
        }
        content.Children.Add(Ui.Switch(Loc.T("Lichtleiste an", "Light bar on"), settings.Enabled, on => { settings.Enabled = on; Apply(); }));
        content.Children.Add(Ui.SliderRow(Loc.T("Helligkeit", "Brightness"), 0, 100, settings.Brightness,
            value => { settings.Brightness = (int)value; Apply(); }, value => $"{value:0} %"));
        var picker = new ColorPicker(settings.Color);
        picker.ColorChanged += color => { settings.Color = color; Apply(); };
        content.Children.Add(picker);
        if (lightBar.UsesDiscreteColorPalette)
            content.Children.Add(Ui.Text(Loc.T("Dieser Controller bietet sieben feste Farben; Picker-Farben werden der nächstgelegenen Option zugeordnet.",
                "This controller has seven fixed colors; picker colors are mapped to the nearest option."), 12, sub: true));
        content.Children.Add(status);
        return Ui.Card(content, Loc.T("Hintere Lichtleiste", "Rear light bar"), icon: Icons.Lamp);
    }

    private Border BuildColorCard()
    {
        var picker = new ColorPicker(Kb.Color);
        picker.ColorChanged += c => { Kb.Color = c; Cc.ApplyKeyboard(); };

        var left = new StackPanel();
        var favorites = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        void FillFavorites(int focus = -1)
        {
            favorites.Children.Clear();
            foreach (var f in Kb.Favorites.ToList())
            {
                var col = f;
                var sw = Ui.Swatch(col, 30, () => { picker.SetColor(col); Kb.Color = col; Cc.ApplyKeyboard(); },
                    col.ToHex() + Loc.T(" · Entf oder Rechtsklick: entfernen", " · Delete or right-click: remove"));
                var item = new MenuItem { Header = Loc.T("Aus Favoriten entfernen", "Remove from favourites"), Icon = Ui.Icon(Icons.Delete, 14) };
                item.Click += (_, _) => RemoveFavorite(col);
                sw.ContextMenu = new ContextMenu { Items = { item } };
                sw.KeyDown += (_, e) =>
                {
                    if (e.Key != System.Windows.Input.Key.Delete) return;
                    e.Handled = true;
                    RemoveFavorite(col);
                };
                favorites.Children.Add(sw);
            }
            var add = Ui.IconButton(Icons.Add, Loc.T("Aktuelle Farbe merken", "Save current color"), () =>
            {
                if (!Kb.Favorites.Contains(Kb.Color)) Kb.Favorites.Add(Kb.Color);
                Cc.ApplyKeyboard();
                FillFavorites(Kb.Favorites.Count);
            });
            add.Width = add.Height = 30;
            add.MinWidth = add.MinHeight = 0;
            add.Padding = new Thickness(0);
            add.SetValue(Border.CornerRadiusProperty, new CornerRadius(15));
            favorites.Children.Add(add);
            if (focus >= 0 && favorites.Children.Count > 0)
            {
                var target = (FrameworkElement)favorites.Children[Math.Min(focus, favorites.Children.Count - 1)];
                target.Dispatcher.BeginInvoke(() => target.Focus(), DispatcherPriority.Loaded);
            }
        }
        void RemoveFavorite(RgbColor col)
        {
            var index = Kb.Favorites.IndexOf(col);
            if (index < 0) return;
            Kb.Favorites.RemoveAt(index);
            Cc.ApplyKeyboard();
            FillFavorites(index);
            Ui.ShowUndo(left, Loc.T($"{col.ToHex()} aus den Favoriten entfernt.", $"{col.ToHex()} removed from favourites."), () =>
            {
                if (!Kb.Favorites.Contains(col)) Kb.Favorites.Insert(Math.Min(index, Kb.Favorites.Count), col);
                Cc.ApplyKeyboard();
                FillFavorites(index);
            });
        }
        FillFavorites();
        left.Children.Add(picker);
        left.Children.Add(favorites);

        return Ui.Card(left, Loc.T("Feste Farbe", "Fixed color"), icon: Icons.Color, indent: false);
    }

    private Border BuildWhiteBalance()
    {
        var s = new StackPanel();
        s.Children.Add(Ui.SliderRow(Loc.T("Rot", "Red"), 0.3, 1, Kb.GainRed, v => { Kb.GainRed = v; Cc.ApplyKeyboard(); }, v => $"{v * 100:0} %", 0.01, Ui.Gradient(Colors.Black, Colors.Red)));
        s.Children.Add(Ui.SliderRow(Loc.T("Grün", "Green"), 0.3, 1, Kb.GainGreen, v => { Kb.GainGreen = v; Cc.ApplyKeyboard(); }, v => $"{v * 100:0} %", 0.01, Ui.Gradient(Colors.Black, Colors.Lime)));
        s.Children.Add(Ui.SliderRow(Loc.T("Blau", "Blue"), 0.3, 1, Kb.GainBlue, v => { Kb.GainBlue = v; Cc.ApplyKeyboard(); }, v => $"{v * 100:0} %", 0.01, Ui.Gradient(Colors.Black, Color.FromRgb(40, 120, 255))));
        s.Children.Add(Ui.Wrap(
            Ui.Button(Loc.T("Weiß testen", "Test white"), () => Cc.Lighting.Override(RgbColor.White, TimeSpan.FromSeconds(8))),
            Ui.Button(Loc.T("Empfohlen", "Recommended"), () => { Kb.GainRed = 0.71; Kb.GainGreen = 1; Kb.GainBlue = 0.78; Cc.ApplyKeyboard(); ((MainWindow)Application.Current.MainWindow!).Navigate("lighting"); }),
            Ui.Button(Loc.T("Ohne Korrektur", "No correction"), () => { Kb.GainRed = 1; Kb.GainGreen = 1; Kb.GainBlue = 1; Cc.ApplyKeyboard(); ((MainWindow)Application.Current.MainWindow!).Navigate("lighting"); })));
        var wbExpander = new Expander { Header = Ui.Text(Loc.T("Erweitert: Weißabgleich", "Advanced: white balance"), 14, true), Content = s, IsExpanded = false };
        s.Children.Insert(0, Ui.Text(Loc.T("Die LEDs sind ab Werk rot- und blaustichig. Stell die Regler so ein, dass „Weiß testen“ wirklich weiß aussieht – dann stimmen alle Farben.",
            "The LEDs are red/blue-heavy from the factory. Adjust until “Test white” looks truly white – then all colors are accurate."), 12.5, sub: true, bottom: 12));
        return Ui.Card(wbExpander);
    }
}
