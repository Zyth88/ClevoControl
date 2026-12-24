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
        root.Children.Add(Ui.PageTitle("Lighting"));
        root.Children.Add(Ui.PageSubtitle("One fixed keyboard color, with brightness and idle controls."));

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
            Ui.Switch("Light on", Kb.Enabled, on => { Kb.Enabled = on; Cc.ApplyKeyboard(); }),
            Ui.SliderRow("Brightness", 0, 100, Kb.Brightness, v => { Kb.Brightness = (int)v; Cc.ApplyKeyboard(); }, v => $"{v:0} %"),
            Ui.Row("Off when idle",
                Ui.Combo(new[] { 0, 1, 2, 5, 10, 15, 30, 60 }.Select(m => (m, m == 0 ? "never" : $"{m} min")), Kb.IdleTimeoutMinutes,
                    m => { Kb.IdleTimeoutMinutes = m; Cc.ApplyKeyboard(); }, 120),
                "Turns back on with the next key press", 0)
        ), "General", icon: Icons.Brightness));

        root.Children.Add(BuildWhiteBalance());
        return root;
    }

    public override void OnLeave() => Cc.Lighting.ColorChanged -= OnLightingColorChanged;

    private void OnLightingColorChanged(RgbColor color) => Application.Current.Dispatcher.BeginInvoke(() =>
    {
        if (_preview is null || _glow is null) return;
        _preview.Background = color.ToBrush();
        _glow.Color = color.ToWpf();
    });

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
                    col.ToHex() + " · Delete or right-click: remove");
                var item = new MenuItem { Header = "Remove from favourites", Icon = Ui.Icon(Icons.Delete, 14) };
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
            var add = Ui.IconButton(Icons.Add, "Save current color", () =>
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
            Ui.ShowUndo(left, $"{col.ToHex()} removed from favourites.", () =>
            {
                if (!Kb.Favorites.Contains(col)) Kb.Favorites.Insert(Math.Min(index, Kb.Favorites.Count), col);
                Cc.ApplyKeyboard();
                FillFavorites(index);
            });
        }
        FillFavorites();
        left.Children.Add(picker);
        left.Children.Add(favorites);

        return Ui.Card(left, "Fixed color", icon: Icons.Color, indent: false);
    }

    private Border BuildWhiteBalance()
    {
        var s = new StackPanel();
        s.Children.Add(Ui.SliderRow("Red", 0.3, 1, Kb.GainRed, v => { Kb.GainRed = v; Cc.ApplyKeyboard(); }, v => $"{v * 100:0} %", 0.01, Ui.Gradient(Colors.Black, Colors.Red)));
        s.Children.Add(Ui.SliderRow("Green", 0.3, 1, Kb.GainGreen, v => { Kb.GainGreen = v; Cc.ApplyKeyboard(); }, v => $"{v * 100:0} %", 0.01, Ui.Gradient(Colors.Black, Colors.Lime)));
        s.Children.Add(Ui.SliderRow("Blue", 0.3, 1, Kb.GainBlue, v => { Kb.GainBlue = v; Cc.ApplyKeyboard(); }, v => $"{v * 100:0} %", 0.01, Ui.Gradient(Colors.Black, Color.FromRgb(40, 120, 255))));
        s.Children.Add(Ui.Wrap(
            Ui.Button("Test white", () => Cc.Lighting.Override(RgbColor.White, TimeSpan.FromSeconds(8))),
            Ui.Button("Recommended", () => { Kb.GainRed = 0.71; Kb.GainGreen = 1; Kb.GainBlue = 0.78; Cc.ApplyKeyboard(); ((MainWindow)Application.Current.MainWindow!).Navigate("lighting"); }),
            Ui.Button("No correction", () => { Kb.GainRed = 1; Kb.GainGreen = 1; Kb.GainBlue = 1; Cc.ApplyKeyboard(); ((MainWindow)Application.Current.MainWindow!).Navigate("lighting"); })));
        var wbExpander = new Expander { Header = Ui.Text("Advanced: white balance", 14, true), Content = s, IsExpanded = false };
        s.Children.Insert(0, Ui.Text("The LEDs are red/blue-heavy from the factory. Adjust until “Test white” looks truly white – then all colors are accurate.", 12.5, sub: true, bottom: 12));
        return Ui.Card(wbExpander);
    }
}
