using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Launcher;

/// <summary>
/// The small search box the hotkey opens: type a few letters, press Enter, and the program opens.
/// </summary>
public partial class QuickSearchWindow : Window
{
    public sealed class Hit : INotifyPropertyChanged
    {
        bool selected;
        /// <summary>A program, or null for a web search / web address row.</summary>
        public AppEntry? Entry { get; init; }
        public string Url { get; init; } = "";
        public required string Title { get; init; }
        public System.Windows.Media.ImageSource? Icon => Entry?.Icon;
        public bool IsWeb => Entry == null;
        public bool IsShortcut { get; init; }
        public string Detail { get; init; } = "";
        public bool IsSelected { get => selected; set { selected = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); } }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    readonly Func<IReadOnlyList<AppEntry>> apps;
    readonly Action<AppEntry, bool> launch;
    readonly Action openLauncher;
    readonly Action<string> openUrl;
    readonly Func<string> engine;
    List<Hit> hits = new();
    int selected;

    public QuickSearchWindow(Func<IReadOnlyList<AppEntry>> apps, Action<AppEntry, bool> launch, Action openLauncher,
                             Action<string> openUrl, Func<string> engine)
    {
        InitializeComponent();
        this.apps = apps;
        this.launch = launch;
        this.openLauncher = openLauncher;
        this.openUrl = openUrl;
        this.engine = engine;
    }

    // Type one of these, a space, then what to look for: "yt lofi", "gh launcher".
    static readonly (string Prefix, string Site, string Url)[] Shortcuts =
    {
        ("g", "Google", "https://www.google.com/search?q="),
        ("yt", "YouTube", "https://www.youtube.com/results?search_query="),
        ("gh", "GitHub", "https://github.com/search?q="),
        ("w", "Wikipedia", "https://en.wikipedia.org/w/index.php?search="),
        ("r", "Reddit", "https://www.reddit.com/search/?q="),
        ("a", "Amazon", "https://www.amazon.com/s?k="),
        ("maps", "Google Maps", "https://www.google.com/maps/search/"),
    };

    static string EngineUrl(string engine) => engine switch
    {
        "Bing" => "https://www.bing.com/search?q=",
        "DuckDuckGo" => "https://duckduckgo.com/?q=",
        "Brave" => "https://search.brave.com/search?q=",
        _ => "https://www.google.com/search?q="
    };

    /// <summary>The web rows shown under the programs: a shortcut search, a web address, or a plain web search.</summary>
    List<Hit> WebHits(string q)
    {
        var list = new List<Hit>();
        var space = q.IndexOf(' ');
        if (space > 0 && Shortcuts.FirstOrDefault(s => s.Prefix.Equals(q[..space], StringComparison.OrdinalIgnoreCase)) is { Site: not null } sc
            && q[(space + 1)..].Trim() is { Length: > 0 } term)
        {
            list.Add(new Hit { Title = $"Search {sc.Site} for “{term}”", Url = sc.Url + Uri.EscapeDataString(term), Detail = sc.Site, IsShortcut = true });
            return list;
        }
        if (!q.Contains(' ') && q.Contains('.') && WebsiteDialog.Parse(q) is { } uri)
            list.Add(new Hit { Title = $"Go to {uri.Host}", Url = uri.ToString(), Detail = "Web address" });
        var name = engine();
        list.Add(new Hit { Title = $"Search {name} for “{q}”", Url = EngineUrl(name) + Uri.EscapeDataString(q), Detail = "Tip: yt, gh, w, r, a or maps before your words searches that site" });
        return list;
    }

    /// <summary>Shows the box near the top of the screen the mouse is on, ready to type.</summary>
    public void Open()
    {
        Query.Clear();
        Search();
        var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        Show();
        UpdateLayout();
        Left = screen.Left / dpi.DpiScaleX + (screen.Width / dpi.DpiScaleX - ActualWidth) / 2;
        Top = screen.Top / dpi.DpiScaleY + screen.Height / dpi.DpiScaleY * 0.18;
        Activate();
        Topmost = true;
        Query.Focus();
    }

    void Query_TextChanged(object sender, TextChangedEventArgs e) => Search();

    /// <summary>Best matches first: names that start with the text, then words that do, then anywhere.
    /// Ties go to the programs you open most.</summary>
    void Search()
    {
        var q = Query.Text.Trim();
        IEnumerable<AppEntry> found;
        if (q.Length == 0)
        {
            found = apps().Where(a => a.LastLaunched != null).OrderByDescending(a => a.LastLaunched);
        }
        else
        {
            found = apps()
                .Select(a => (a, score: Score(a.Name, q)))
                .Where(x => x.score > 0)
                .OrderByDescending(x => x.score).ThenByDescending(x => x.a.LaunchCount).ThenBy(x => x.a.Name)
                .Select(x => x.a);
        }

        hits = found.Take(q.Length == 0 ? 8 : 6).Select(a => new Hit
        {
            Entry = a,
            Title = a.Name,
            Detail = a.Category.Length > 0 ? a.Category : q.Length == 0 ? "Recently opened" : ""
        }).ToList();
        if (q.Length > 0)
        {
            // A shortcut search ("yt …") goes first, since that's clearly what was meant.
            var web = WebHits(q);
            if (web[0].IsShortcut) hits.Insert(0, web[0]);
            else hits.AddRange(web);
        }
        selected = 0;
        if (hits.Count > 0) hits[0].IsSelected = true;
        Results.ItemsSource = hits;
        NoResults.Visibility = Visibility.Collapsed;
    }

    static int Score(string name, string q)
    {
        if (name.StartsWith(q, StringComparison.CurrentCultureIgnoreCase)) return 3;
        if (name.Split(' ', '-', '_', '.').Any(w => w.StartsWith(q, StringComparison.CurrentCultureIgnoreCase))) return 2;
        if (name.Contains(q, StringComparison.CurrentCultureIgnoreCase)) return 1;
        // Initials, e.g. "vs" for Visual Studio.
        var initials = new string(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w[0]).ToArray());
        return q.Length > 1 && initials.StartsWith(q, StringComparison.CurrentCultureIgnoreCase) ? 1 : 0;
    }

    void Select(int index)
    {
        if (hits.Count == 0) return;
        hits[selected].IsSelected = false;
        selected = (index + hits.Count) % hits.Count;
        hits[selected].IsSelected = true;
    }

    void Open(Hit hit, bool newCopy)
    {
        Hide();
        if (hit.Entry != null) launch(hit.Entry, newCopy);
        else openUrl(hit.Url);
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Hide();
                e.Handled = true;
                break;
            case Key.Down:
                Select(selected + 1);
                e.Handled = true;
                break;
            case Key.Up:
                Select(selected - 1);
                e.Handled = true;
                break;
            case Key.Enter when Keyboard.Modifiers == ModifierKeys.Control:
                Hide();
                openLauncher();
                e.Handled = true;
                break;
            case Key.Enter:
                if (hits.Count > 0) Open(hits[selected], Keyboard.Modifiers == ModifierKeys.Shift);
                e.Handled = true;
                break;
        }
    }

    void Row_MouseEnter(object sender, MouseEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Hit h) Select(hits.IndexOf(h));
    }

    void Row_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Hit h) Open(h, Keyboard.Modifiers == ModifierKeys.Shift);
    }

    void OpenLauncher_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        openLauncher();
    }

    // Clicking anywhere else closes it, like the Start menu.
    void Window_Deactivated(object sender, EventArgs e) => Hide();
}
