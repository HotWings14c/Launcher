using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Launcher;

/// <summary>
/// The Customize page: colour scheme, accent, background, cards and icons, each set on its own,
/// with a live preview. Every change is applied straight away and saved.
/// </summary>
public partial class MainWindow
{
    bool loadingCustomize;

    /// <summary>One row of pill buttons, kept so the page can show the current choice and grey out what doesn't apply.</summary>
    sealed record ChoiceRow(Panel Pills, Func<string> Get, Func<string, bool>? Allowed);
    readonly List<ChoiceRow> choiceRows = new();
    readonly List<(CheckBox Box, Func<bool> Get)> switchRows = new();

    static readonly (string Name, Action<AppSettings> Apply)[] Presets =
    {
        ("Classic", s => SetLook(s, "Dark", "Color", "Flat", 14, 0, false, "None")),
        ("Midnight", s => SetLook(s, "Midnight", "Color", "Flat", 14, 0, false, "None")),
        ("Light", s => SetLook(s, "Light", "Color", "Flat", 14, 0, false, "None")),
        ("Glass", s => SetLook(s, "Dark", "Glow", "Glass", 16, 0, false, "Square")),
        ("Liquid glass", s => SetLook(s, "Dark", "Holo", "Liquid", 22, 0, true, "Bubble")),
        ("Clear", s => SetLook(s, "Dark", "Transparent", "Frosted", 14, 0, false, "Circle")),
    };

    static void SetLook(AppSettings s, string scheme, string background, string cards, int corners, int seeThrough, bool glow, string icons)
    {
        s.ColorScheme = scheme;
        s.BackgroundStyle = background;
        s.CardStyle = cards;
        s.CardCorners = corners;
        s.CardSeeThrough = seeThrough;
        s.CardGlow = glow;
        s.IconStyle = icons;
    }

    void BuildCustomizePage()
    {
        var s = data.Settings;

        foreach (var (name, apply) in Presets)
        {
            var button = new Button { Style = (Style)FindResource("ChipButton"), Content = name, Margin = new Thickness(0, 0, 8, 8) };
            button.Click += (_, _) =>
            {
                apply(data.Settings);
                LookChanged();
                ShowToast($"Switched to the {name} look.");
            };
            PresetButtons.Children.Add(button);
        }

        // ----- colours
        AddChoice(ColourRows, "Colour scheme", "Text, menus and the sidebar.",
            new[] { ("Dark", "Dark"), ("Midnight", "Midnight"), ("Light", "Light") },
            () => s.ColorScheme, v => s.ColorScheme = v,
            v => v != "Light" || !ThemeManager.NeedsDark(s.BackgroundStyle));

        // ----- background
        AddChoice(BackgroundRows, "Behind the board", "A plain colour, a soft glow made from your accent, your own picture, or your desktop.",
            new[] { ("Color", "Plain"), ("Glow", "Glow"), ("Holo", "Holographic"), ("Picture", "Picture"), ("Transparent", "Transparent") },
            () => s.BackgroundStyle, v =>
            {
                s.BackgroundStyle = v;
                if (ThemeManager.NeedsDark(v) && s.ColorScheme == "Light") s.ColorScheme = "Dark";
            });
        AddChoice(PictureDimRow, "Darken the picture", "Makes cards and text easier to read on a busy picture.",
            new[] { ("0", "None"), ("25", "Light"), ("45", "Medium"), ("65", "Strong") },
            () => NearestDim(s.BackgroundDim).ToString(), v => s.BackgroundDim = int.Parse(v), divider: false);
        AddChoice(TransparentRows, "Blur", "Frosted blurs your desktop behind the window. See-through shows it exactly as it is.",
            new[] { ("blur", "Frosted"), ("clear", "See-through") },
            () => s.ClearBlur ? "blur" : "clear", v => s.ClearBlur = v == "blur", divider: false);
        AddChoice(TransparentRows, "Darken what shows through", "Helps text stand out over a bright wallpaper.",
            new[] { ("0", "None"), ("25", "Light"), ("45", "Medium"), ("65", "Strong") },
            () => NearestDim(s.ClearTint).ToString(), v => s.ClearTint = int.Parse(v));

        // ----- cards
        AddChoice(CardRows, "Style", "Flat is solid. Glass is frosted. Liquid glass is glossy with light-catching rims and holographic buttons. Frosted is mostly solid, for busy backgrounds.",
            new[] { ("Flat", "Flat"), ("Glass", "Glass"), ("Liquid", "Liquid glass"), ("Frosted", "Frosted") },
            () => s.CardStyle, v => s.CardStyle = v, divider: false);
        AddChoice(CardRows, "Corners", "How rounded group and widget cards are.",
            new[] { ("4", "Square"), ("10", "Soft"), ("16", "Round"), ("24", "Extra round") },
            () => Nearest(s.CardCorners, 4, 10, 16, 24).ToString(), v => s.CardCorners = int.Parse(v));
        AddChoice(CardRows, "See-through", "How much of the background shows through cards.",
            new[] { ("0", "Solid"), ("25", "A little"), ("50", "Half"), ("75", "Mostly") },
            () => Nearest(s.CardSeeThrough, 0, 25, 50, 75).ToString(), v => s.CardSeeThrough = int.Parse(v));
        AddSwitch(CardRows, "Glow", "A soft glow around each card, in your accent colour (a light shadow in Light).",
            () => s.CardGlow, v => s.CardGlow = v);

        // ----- icons
        AddChoice(IconRows, "Behind each icon", "Nothing, a rounded square, a circle, or a glass bubble.",
            new[] { ("None", "Nothing"), ("Square", "Square"), ("Circle", "Circle"), ("Bubble", "Glass bubble") },
            () => s.IconStyle, v => s.IconStyle = v, divider: false);
        AddChoice(IconRows, "Icon size", "Also on the S, M and L buttons above the board.",
            new[] { ("S", "Small"), ("M", "Medium"), ("L", "Large") },
            () => s.TileSize, v =>
            {
                ApplyTileSize(v);
                foreach (var pill in new[] { SizeS, SizeM, SizeL }) pill.IsChecked = (pill.Tag as string) == v;
            });
        AddSwitch(IconRows, "Names under icons", "Turn off for a cleaner, icons-only board.",
            () => s.IconLabels, v => s.IconLabels = v);
        AddChoice(IconRows, "Name size", "",
            new[] { ("Small", "Small"), ("Normal", "Normal"), ("Large", "Large") },
            () => s.LabelSize, v => s.LabelSize = v);
    }

    static int Nearest(int value, params int[] options) => options.OrderBy(o => Math.Abs(o - value)).First();

    void AddChoice(Panel host, string title, string desc, (string Value, string Label)[] options,
                   Func<string> get, Action<string> set, Func<string, bool>? allowed = null, bool divider = true)
    {
        if (divider && host.Children.Count > 0) host.Children.Add(new Border { Style = (Style)FindResource("RowDivider") });
        var pills = new WrapPanel();
        var group = "Customize." + title + host.Name;
        foreach (var (value, label) in options)
        {
            var pill = new RadioButton { Style = (Style)FindResource("Pill"), GroupName = group, Content = label, Tag = value };
            pill.Checked += (_, _) =>
            {
                if (loadingCustomize) return;
                set(value);
                LookChanged();
            };
            pills.Children.Add(pill);
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        text.Children.Add(new TextBlock { Style = (Style)FindResource("SettingTitle"), Text = title });
        if (desc.Length > 0)
            text.Children.Add(new TextBlock { Style = (Style)FindResource("SettingDesc"), Text = desc, TextWrapping = TextWrapping.Wrap });

        // Title above the choices: long pill rows don't squeeze the description, and it fits narrow windows.
        var row = new StackPanel { Margin = new Thickness(0, 12, 0, 12) };
        row.Children.Add(text);
        var pillBox = new Border { Style = (Style)FindResource("PillGroup"), HorizontalAlignment = HorizontalAlignment.Left,
                                   Margin = new Thickness(0, 10, 0, 0), Child = pills };
        row.Children.Add(pillBox);
        host.Children.Add(row);
        choiceRows.Add(new ChoiceRow(pills, get, allowed));
    }

    void AddSwitch(Panel host, string title, string desc, Func<bool> get, Action<bool> set)
    {
        if (host.Children.Count > 0) host.Children.Add(new Border { Style = (Style)FindResource("RowDivider") });
        var box = new CheckBox { Style = (Style)FindResource("Switch"), VerticalAlignment = VerticalAlignment.Center };
        box.Click += (_, _) =>
        {
            set(box.IsChecked == true);
            LookChanged();
        };
        DockPanel.SetDock(box, Dock.Right);
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Style = (Style)FindResource("SettingTitle"), Text = title });
        text.Children.Add(new TextBlock { Style = (Style)FindResource("SettingDesc"), Text = desc, TextWrapping = TextWrapping.Wrap });
        var row = new DockPanel { Style = (Style)FindResource("SettingRow") };
        row.Children.Add(box);
        row.Children.Add(text);
        host.Children.Add(row);
        switchRows.Add((box, get));
    }

    /// <summary>Applies the look everywhere, saves it, and refreshes the page.</summary>
    void LookChanged()
    {
        ApplyLook();
        Save();
        LoadCustomizePage();
    }

    void LoadCustomizePage()
    {
        if (CustomizePanel == null) return;
        loadingCustomize = true;
        var s = data.Settings;

        foreach (var row in choiceRows)
        {
            var currentValue = row.Get();
            foreach (var pill in row.Pills.Children.OfType<RadioButton>())
            {
                var value = pill.Tag as string ?? "";
                pill.IsChecked = value == currentValue;
                var ok = row.Allowed?.Invoke(value) ?? true;
                pill.IsEnabled = ok;
                pill.ToolTip = ok ? null : "Light needs a Plain or Picture background";
            }
        }
        foreach (var (box, get) in switchRows) box.IsChecked = get();

        // Only the options for the chosen background.
        var hasPicture = s.BackgroundImage.Length > 0 && System.IO.File.Exists(s.BackgroundImage);
        PictureOptions.Visibility = s.BackgroundStyle == "Picture" ? Visibility.Visible : Visibility.Collapsed;
        BackgroundDesc.Text = hasPicture ? "Your picture is shown behind the board." : "Choose a picture to show behind the board.";
        RemoveBackgroundButton.Visibility = hasPicture ? Visibility.Visible : Visibility.Collapsed;
        PictureDimRow.Visibility = hasPicture ? Visibility.Visible : Visibility.Collapsed;

        TransparentOptions.Visibility = s.BackgroundStyle == "Transparent" ? Visibility.Visible : Visibility.Collapsed;
        SeeThroughRestartRow.Visibility = !s.ClearBlur && !seeThroughWindow ? Visibility.Visible : Visibility.Collapsed;
        TransparencyTip.Text = s.ClearBlur
            ? "Frosted needs Windows 11's transparency effects (Settings → Personalization → Colors). Apps that add Mica to every window, like Mica For Everyone, can replace the blur: add EDASH as an exception there."
            : "With a dark wallpaper, see-through looks dark too. That's your wallpaper showing through.";

        foreach (var swatch in AccentSwatches.Children.OfType<RadioButton>())
            swatch.IsChecked = string.Equals(swatch.Tag as string, s.Accent, StringComparison.OrdinalIgnoreCase);
        AccentHexBox.Text = s.Accent;
        if (ThemeManager.TryParse(s.Accent, out var accentColor)) AccentSpectrum.SetColor(accentColor);

        // The preview uses your real programs.
        PreviewTiles.ItemsSource = apps.Where(a => a.Icon != null).OrderByDescending(a => a.LaunchCount).Take(6).ToList();
        PreviewClock.Text = DateTime.Now.ToString("t");

        loadingCustomize = false;
    }

    void OpenCustomize_Click(object sender, RoutedEventArgs e) =>
        BottomNav.SelectedItem = BottomNav.Items.OfType<NavItem>().First(i => i.Kind == NavKind.Customize);

    void ResetLook_Click(object sender, RoutedEventArgs e)
    {
        var s = data.Settings;
        var before = (s.ColorScheme, s.BackgroundStyle, s.CardStyle, s.CardCorners, s.CardSeeThrough, s.CardGlow, s.IconStyle, s.IconLabels, s.LabelSize, s.Accent);
        SetLook(s, "Dark", "Color", "Flat", 14, 0, false, "None");
        s.IconLabels = true;
        s.LabelSize = "Normal";
        s.Accent = "#7C5CFF";
        LookChanged();
        ShowToast("Back to the default look.", "Undo", () =>
        {
            (s.ColorScheme, s.BackgroundStyle, s.CardStyle, s.CardCorners, s.CardSeeThrough, s.CardGlow, s.IconStyle, s.IconLabels, s.LabelSize, s.Accent) = before;
            LookChanged();
        });
    }

    void RestartForSeeThrough_Click(object sender, RoutedEventArgs e)
    {
        Save();
        App.RestartAfterExit = true;
        ExitApp();
    }

    /// <summary>Preview beside the options on wide windows, above them on narrow ones.</summary>
    void CustomizePanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var wide = e.NewSize.Width >= 1000;
        Grid.SetColumn(PreviewHost, wide ? 1 : 0);
        Grid.SetRow(PreviewHost, wide ? 1 : 0);
        PreviewHost.Width = wide ? 360 : double.NaN;
        PreviewHost.Margin = wide ? new Thickness(0, 30, 24, 24) : new Thickness(30, 10, 24, 0);
        PreviewHost.MaxWidth = wide ? double.PositiveInfinity : 680;
        PreviewHost.HorizontalAlignment = wide ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
    }
}
