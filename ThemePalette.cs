using System.IO;
using System.Windows;
using System.Windows.Media;

namespace VisualControlsBinder;

public sealed class ThemePalette
{
    private static readonly Dictionary<string, (int Dark, int Light)> Colors = new()
    {
        ["WindowBackground"] = (0x1B1A18, 0xF4ECE2),
        ["PanelBackground"] = (0x23221F, 0xF5EEE4),
        ["CanvasBackground"] = (0x1F1D1A, 0xECE4DC),
        ["ControlBackground"] = (0x2D2B27, 0xF1E8DD),
        ["FieldBackground"] = (0x2D2B27, 0xF5EDE3),
        ["PanelBorder"] = (0x46413A, 0xC5B8AB),
        ["ControlOutline"] = (0x877B6A, 0x8F8177),
        ["ButtonBorder"] = (0x46413A, 0x95877D),
        ["TextPrimary"] = (0xF3F0E9, 0x24211E),
        ["TextSecondary"] = (0xBDB5A8, 0x5A5049),
        ["Accent"] = (0xDECEA6, 0xA32D1F),
        ["ShiftAccent"] = (0xF1B6A0, 0x98271C),
        ["GremlinShiftAccent"] = (0xA9D9D1, 0x805016),
        ["PrimaryBackground"] = (0x66583C, 0xF2D2C5),
        ["PrimaryButtonBackground"] = (0x66583C, 0xC34428),
        ["PrimaryButtonHover"] = (0x66583C, 0xAA351E),
        ["PrimaryButtonForeground"] = (0xF3F0E9, 0xFFFAF4),
        ["PrimaryButtonBorder"] = (0xDECEA6, 0xB95140),
        ["HoverBackground"] = (0x3C3730, 0xE6DBCD),
        ["SelectionBackground"] = (0x4F4335, 0xF2D2C5),
        ["ShiftBackground"] = (0x68493B, 0xF2D2C5),
    };
    private static readonly string PathName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VisualControlsBinder", "theme.txt");
    public bool Light { get; private set; }
    public ThemePalette()
    {
        try { Light = File.Exists(PathName) && File.ReadAllText(PathName) == "light"; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
    public Color this[string name]
    {
        get
        {
            var pair = Colors[name];
            int rgb = Light ? pair.Light : pair.Dark;
            return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }
    }
    internal void Toggle(bool persist)
    {
        if (persist)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
            File.WriteAllText(PathName, Light ? "dark" : "light");
        }
        Light = !Light;
    }

    internal void Apply(ResourceDictionary resources)
    {
        foreach (string key in Colors.Keys)
        {
            var brush = new SolidColorBrush(this[key]);
            brush.Freeze();
            resources[key] = brush;
        }
        resources["AccentColor"] = this["Accent"];
        resources["ShiftAccentColor"] = this["ShiftAccent"];
    }
}

public partial class MainWindow
{
    private void ChangeTheme(object sender, RoutedEventArgs e)
    {
        if (TryFindResource("Palette") is not ThemePalette palette) return;
        try
        {
            palette.Toggle(true);
            RefreshTheme();
            UpdateControl();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Notify(error.Message); }
    }

    private void RefreshTheme()
    {
        if (TryFindResource("Palette") is not ThemePalette palette) return;
        palette.Apply(Application.Current.Resources);
        foreach (var menu in new[] { PlanMenuButton.ContextMenu, ControllerToolsButton.ContextMenu })
        {
            if (menu == null) continue;
            menu.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "PanelBackground");
            menu.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "PanelBorder");
            foreach (var item in menu.Items.OfType<System.Windows.Controls.MenuItem>())
                item.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextPrimary");
        }
        ThemeButton.Content = palette.Light ? "☾" : "☀";
        ThemeButton.ToolTip = palette.Light ? "Switch to dark theme" : "Switch to light theme";
        System.Windows.Automation.AutomationProperties.SetName(ThemeButton, (string)ThemeButton.ToolTip);
        BrandTitle.Opacity = palette.Light ? 0 : 1;
        RenderOptions.SetBitmapScalingMode(BrandBacking, BitmapScalingMode.HighQuality);
        BrandBacking.Background = palette.Light ? Brush("TextPrimary") : Brushes.Transparent;
        BrandBacking.MaxHeight = palette.Light ? BrandTitle.Height : double.PositiveInfinity;
        BrandBacking.OpacityMask = palette.Light
            ? new ImageBrush(BrandTitle.Source) { Stretch = Stretch.Uniform, AlignmentX = AlignmentX.Left }
            : null;
    }
}
