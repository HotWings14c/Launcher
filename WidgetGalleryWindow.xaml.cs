using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Launcher;

/// <summary>One kind of widget that can be added: built in, or made by someone (a folder in Widgets).</summary>
public sealed record WidgetChoice(string Type, string Name, string Glyph, string Description, string? CustomId = null, string? Error = null);

/// <summary>Every widget EDASH has, for the gallery.</summary>
public static class WidgetCatalog
{
    public static readonly WidgetChoice[] BuiltIn =
    {
        new("clock", "Clock", "", "The time and date, with seconds or 24-hour time if you like."),
        new("weather", "Weather", "", "Today's weather and the next few days for a city."),
        new("media", "Media controls", "", "What's playing in Spotify, a browser or any player, with play and skip."),
        new("hardware", "Hardware monitor", "", "CPU, GPU and memory use, plus temperatures."),
        new("network", "Network speed", "", "How fast you're downloading and uploading right now."),
        new("disk", "Disk space", "", "How full each drive is."),
        new("mixer", "Volume mixer", "", "The volume of each app that's playing sound."),
        new("notes", "Notes", "", "A quick place to jot things down."),
        new("todo", "To-do list", "", "Tasks to tick off."),
        new("calendar", "Calendar", "", "This month at a glance."),
        new("timer", "Timer", "", "A countdown timer with an alarm."),
        new("clipboard", "Clipboard history", "", "The last things you copied, ready to copy again."),
        new("steam", "Steam friends", "", "Which Steam friends are online and what they're playing."),
        new("discord", "Discord call", "", "Who's in your Discord voice call, who's talking, and mute, deafen and leave."),
        new("sites", "Most visited sites", "", "Your most visited websites from your browser history.")
    };

    public static IEnumerable<WidgetChoice> Custom() =>
        CustomWidgetLibrary.All.Select(d => new WidgetChoice("custom", d.Name, d.Glyph,
            d.Description.Length > 0 ? d.Description : "Your own widget.", d.Id, d.Error));
}

/// <summary>Pick a widget to add: built-in ones and the ones in the Widgets folder.</summary>
public partial class WidgetGalleryWindow : Window
{
    public WidgetChoice? Chosen { get; private set; }

    WidgetGalleryWindow()
    {
        InitializeComponent();
        CustomWidgetLibrary.Load();
        Build();
        Loaded += (_, _) => Search.Focus();
        CustomWidgetLibrary.FilesChanged += Rebuild;
        Closed += (_, _) => CustomWidgetLibrary.FilesChanged -= Rebuild;
    }

    void Rebuild(IReadOnlyCollection<string> _) => Build();

    /// <summary>Shows the gallery and returns the picked widget, or null.</summary>
    public static WidgetChoice? Pick(Window owner)
    {
        var w = new WidgetGalleryWindow { Owner = owner };
        return w.ShowDialog() == true ? w.Chosen : null;
    }

    void Build()
    {
        Sections.Children.Clear();
        var q = Search.Text.Trim();
        bool Matches(WidgetChoice c) => q.Length == 0
            || c.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || c.Description.Contains(q, StringComparison.CurrentCultureIgnoreCase);

        var custom = WidgetCatalog.Custom().Where(Matches).ToList();
        AddSection("YOUR WIDGETS", custom,
            q.Length == 0 ? "None yet. Click Make your own to see how." : null);
        AddSection("BUILT-IN", WidgetCatalog.BuiltIn.Where(Matches).ToList(), null);
        if (q.Length > 0 && Sections.Children.Count == 0)
            Sections.Children.Add(new TextBlock { Text = $"No widgets match \"{q}\".", Foreground = Sub, Margin = new Thickness(2, 8, 0, 0) });
    }

    Brush Sub => (Brush)FindResource("SubTextBrush");

    void AddSection(string title, List<WidgetChoice> items, string? emptyText)
    {
        if (items.Count == 0 && emptyText == null) return;
        Sections.Children.Add(new TextBlock
        {
            Text = title, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Sub, Margin = new Thickness(2, 6, 0, 8)
        });
        if (items.Count == 0)
        {
            Sections.Children.Add(new TextBlock { Text = emptyText, Foreground = Sub, Margin = new Thickness(2, 0, 0, 12) });
            return;
        }
        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var c in items) wrap.Children.Add(Tile(c));
        Sections.Children.Add(wrap);
    }

    Button Tile(WidgetChoice c)
    {
        var icon = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = (Brush)FindResource("SurfaceHoverBrush"),
            Child = new TextBlock
            {
                Text = c.Glyph, FontSize = 17, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new FontFamily("Segoe MDL2 Assets, Segoe UI Emoji, Segoe UI"),
                Foreground = (Brush)FindResource("TextBrush")
            }
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = c.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock
        {
            Text = c.Error ?? c.Description, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, MaxHeight = 32,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0),
            Foreground = c.Error != null ? (Brush)FindResource("DangerBrush") : Sub
        });
        var row = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(text);

        var button = new Button { Style = (Style)FindResource("GalleryTile"), Content = row, ToolTip = c.Description };
        button.Click += (_, _) =>
        {
            if (c.Error != null) { CustomWidgetLibrary.OpenFolder(c.CustomId); return; }
            Chosen = c;
            DialogResult = true;
        };
        return button;
    }

    void Search_TextChanged(object sender, TextChangedEventArgs e) => Build();

    void OpenFolder_Click(object sender, RoutedEventArgs e) => CustomWidgetLibrary.OpenFolder();

    void MakeOwn_Click(object sender, RoutedEventArgs e)
    {
        CustomWidgetLibrary.OpenFolder();
        var guide = Path.Combine(CustomWidgetLibrary.Folder, "HOW TO MAKE A WIDGET.md");
        try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{guide}\"") { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Log.Warn("Open widget guide: " + ex.Message); }
    }

    void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not TextBox && e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
