using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;

namespace Launcher;

public partial class EditAppWindow : Window
{
    string iconPath, tileColor;
    uint shortcutMods, shortcutKey;
    string browser, browserMode;

    public EditAppWindow(AppEntry entry, IEnumerable<string> categories)
    {
        InitializeComponent();

        NameBox.Text = entry.Name;
        PathBox.Text = entry.Path;
        ArgsBox.Text = entry.Arguments;
        WorkDirBox.Text = entry.WorkingDirectory;
        CategoryBox.Text = entry.Category;
        AdminSwitch.IsChecked = entry.RunAsAdmin;
        CategoryChips.ItemsSource = categories.ToList();
        iconPath = entry.IconPath;
        tileColor = entry.TileColor;
        AddColor("", "Default", (System.Windows.Media.Brush)FindResource("SurfaceHoverBrush"));
        foreach (var (label, hex) in ThemeManager.Accents)
            AddColor(hex, label, new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex)));

        HeaderSub.Text = entry.LaunchCount switch
        {
            0 => "Not opened yet",
            1 => $"Opened once · last {entry.LastLaunched:g}",
            _ => $"Opened {entry.LaunchCount} times · last {entry.LastLaunched:g}"
        };
        UpdateIcon();
        browser = entry.Browser;
        browserMode = entry.BrowserMode;
        BuildBrowserChoices();
        shortcutMods = entry.ShortcutModifiers;
        shortcutKey = entry.ShortcutKey;
        UpdateShortcut();

        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    /// <summary>Copies the edited values back onto the entry.</summary>
    public void ApplyTo(AppEntry entry)
    {
        entry.Name = NameBox.Text.Trim();
        entry.Path = CleanPath(PathBox.Text);
        entry.Arguments = ArgsBox.Text.Trim();
        entry.WorkingDirectory = CleanPath(WorkDirBox.Text);
        entry.Category = CategoryBox.Text.Trim();
        entry.RunAsAdmin = AdminSwitch.IsChecked == true;
        entry.IconPath = iconPath;
        entry.TileColor = tileColor;
        var web = Browsers.IsWebAddress(entry.Path);
        entry.Browser = web ? browser : "";
        entry.BrowserMode = web ? browserMode : "";
        entry.ShortcutModifiers = shortcutKey == 0 ? 0 : shortcutMods;
        entry.ShortcutKey = shortcutKey;
    }

    void UpdateShortcut()
    {
        ShortcutLabel.Text = shortcutKey == 0 ? "None" : Hotkey.Format(shortcutMods, shortcutKey);
        ClearShortcutButton.IsEnabled = shortcutKey != 0;
    }

    void SetShortcut_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim().Length > 0 ? NameBox.Text.Trim() : "this program";
        var dlg = new HotkeyDialog(shortcutMods, shortcutKey, "Keyboard shortcut",
            $"Press the keys that should open {name} from anywhere. Include Ctrl, Alt or the Windows key.") { Owner = this };
        if (dlg.ShowDialog() != true) return;
        shortcutMods = dlg.Modifiers;
        shortcutKey = dlg.VirtualKey;
        UpdateShortcut();
    }

    void ClearShortcut_Click(object sender, RoutedEventArgs e)
    {
        shortcutMods = shortcutKey = 0;
        UpdateShortcut();
    }

    static string CleanPath(string text) => text.Trim().Trim('"');

    void AddColor(string hex, string label, System.Windows.Media.Brush brush)
    {
        var swatch = new System.Windows.Controls.RadioButton
        {
            Style = (Style)FindResource("Swatch"), GroupName = "TileColor", ToolTip = label, Background = brush,
            IsChecked = string.Equals(hex, tileColor, StringComparison.OrdinalIgnoreCase)
        };
        swatch.Checked += (_, _) => tileColor = hex;
        TileColors.Children.Add(swatch);
    }

    void ChooseIcon_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose a picture for this tile",
            Filter = "Pictures and icons|*.png;*.jpg;*.jpeg;*.bmp;*.ico;*.exe|All files|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        iconPath = dlg.FileName;
        UpdateIcon();
    }

    void ResetIcon_Click(object sender, RoutedEventArgs e)
    {
        iconPath = "";
        UpdateIcon();
    }

    void UpdateIcon()
    {
        ResetIconButton.IsEnabled = iconPath.Length > 0;
        var icon = (iconPath.Length > 0 ? IconHelper.GetImage(iconPath) : null) ?? IconHelper.GetIcon(CleanPath(PathBox.Text));
        IconPreview.Source = icon;
        IconFallback.Visibility = icon == null ? Visibility.Visible : Visibility.Collapsed;
    }

    void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => DragMove();

    void PathBox_LostFocus(object sender, RoutedEventArgs e)
    {
        UpdateIcon();
        UpdateBrowserSection();
    }

    // ----- browser choice for websites

    void BuildBrowserChoices()
    {
        var defaultName = Browsers.Default()?.Name;
        AddPill(BrowserPills, "Browser", "", defaultName != null ? $"Default ({defaultName})" : "Default", browser.Length == 0, v => browser = v);
        foreach (var b in Browsers.Installed())
            AddPill(BrowserPills, "Browser", b.Key, b.Name, b.Key.Equals(browser, StringComparison.OrdinalIgnoreCase), v => browser = v);
        foreach (var (mode, label) in new[] { ("", "Normal"), ("window", "New window"), ("private", "Private"), ("app", "App window") })
            AddPill(ModePills, "BrowserMode", mode, label, mode == browserMode, v => browserMode = v);
        UpdateBrowserSection();
    }

    void AddPill(System.Windows.Controls.Panel panel, string group, string value, string label, bool isChecked, Action<string> set)
    {
        var pill = new System.Windows.Controls.RadioButton
        {
            Style = (Style)FindResource("Pill"), GroupName = group, Content = label, IsChecked = isChecked
        };
        pill.Checked += (_, _) => { set(value); UpdateBrowserSection(); };
        panel.Children.Add(new System.Windows.Controls.Border
        {
            Style = (Style)FindResource("PillGroup"), Margin = new Thickness(0, 0, 6, 6), Child = pill
        });
    }

    void UpdateBrowserSection()
    {
        BrowserSection.Visibility = Browsers.IsWebAddress(CleanPath(PathBox.Text)) ? Visibility.Visible : Visibility.Collapsed;
        var chosen = Browsers.Find(browser) ?? Browsers.Default();
        ModeNote.Visibility = browserMode == "app" && chosen is { CanOpenAsApp: false } ? Visibility.Visible : Visibility.Collapsed;
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose a program",
            Filter = "Programs and shortcuts|*.exe;*.lnk;*.url;*.bat;*.cmd;*.appref-ms|All files|*.*",
            DereferenceLinks = false
        };
        if (dlg.ShowDialog(this) != true) return;
        PathBox.Text = dlg.FileName;
        if (string.IsNullOrWhiteSpace(NameBox.Text))
            NameBox.Text = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
        UpdateIcon();
    }

    void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Choose the folder the program starts in" };
        if (dlg.ShowDialog(this) == true) WorkDirBox.Text = dlg.FolderName;
    }

    void Chip_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is string name) CategoryBox.Text = name;
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        string? error =
            string.IsNullOrWhiteSpace(NameBox.Text) ? "Give the program a name." :
            string.IsNullOrWhiteSpace(PathBox.Text) ? "Choose what this tile should open." :
            WorkDirBox.Text.Trim().Length > 0 && !Directory.Exists(CleanPath(WorkDirBox.Text)) ? "The Start in folder doesn't exist." :
            null;

        if (error != null)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        DialogResult = true;
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
