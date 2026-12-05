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
        public required AppEntry Entry { get; init; }
        public string Detail { get; init; } = "";
        public bool IsSelected { get => selected; set { selected = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); } }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    readonly Func<IReadOnlyList<AppEntry>> apps;
    readonly Action<AppEntry, bool> launch;
    readonly Action openLauncher;
    List<Hit> hits = new();
    int selected;

    public QuickSearchWindow(Func<IReadOnlyList<AppEntry>> apps, Action<AppEntry, bool> launch, Action openLauncher)
    {
        InitializeComponent();
        this.apps = apps;
        this.launch = launch;
        this.openLauncher = openLauncher;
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

        hits = found.Take(8).Select(a => new Hit
        {
            Entry = a,
            Detail = a.Category.Length > 0 ? a.Category : q.Length == 0 ? "Recently opened" : ""
        }).ToList();
        selected = 0;
        if (hits.Count > 0) hits[0].IsSelected = true;
        Results.ItemsSource = hits;
        NoResults.Visibility = hits.Count == 0 && q.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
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
        launch(hit.Entry, newCopy);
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
