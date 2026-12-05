using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Launcher;

/// <summary>Rename a group and pick its color and icon.</summary>
public partial class GroupEditDialog : Window
{
    static readonly string[] Glyphs =
    {
        "", "", "", "", "", "", "", "",
        "", "", "", "", "", "", "", ""
    };

    public string GroupName => NameBox.Text.Trim();
    public string ColorHex { get; private set; }
    public string Glyph { get; private set; }

    public GroupEditDialog(string name, string color, string glyph)
    {
        InitializeComponent();
        NameBox.Text = name;
        ColorHex = color;
        Glyph = glyph;

        // "No color" plus the accent presets.
        AddColor("", "Default", (Brush)FindResource("SurfaceHoverBrush"));
        foreach (var (label, hex) in ThemeManager.Accents)
            AddColor(hex, label, new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)));

        foreach (var g in Glyphs)
        {
            var b = new RadioButton
            {
                Style = (Style)FindResource("Pill"), GroupName = "Icon", Tag = g, Content = g,
                FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 16, Margin = new Thickness(0, 0, 4, 4),
                IsChecked = g == glyph || (glyph.Length == 0 && g == "")
            };
            b.Checked += (_, _) => Glyph = g == "" ? "" : g;
            IconPanel.Children.Add(b);
        }
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    void AddColor(string hex, string label, Brush brush)
    {
        var swatch = new RadioButton
        {
            Style = (Style)FindResource("Swatch"), GroupName = "Color", Tag = hex, ToolTip = label, Background = brush,
            IsChecked = string.Equals(hex, ColorHex, StringComparison.OrdinalIgnoreCase)
        };
        swatch.Checked += (_, _) => ColorHex = hex;
        ColorPanel.Children.Add(swatch);
    }

    void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not TextBox) DragMove();
    }

    void Save_Click(object sender, RoutedEventArgs e) => DialogResult = GroupName.Length > 0;
    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
