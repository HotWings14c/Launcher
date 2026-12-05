using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;

namespace Launcher;

/// <summary>
/// Picks programs to add from the apps installed on this PC, installed games (Steam, Epic, Riot)
/// or whatever is open right now, instead of hunting for .exe files.
/// </summary>
public partial class AddProgramsWindow : Window
{
    readonly IReadOnlyList<AppEntry> existing;
    readonly Dictionary<string, List<Candidate>?> lists = new();
    readonly HashSet<string> loading = new();
    string tab = "installed";

    /// <summary>What to add (ticked items from every tab).</summary>
    public List<Candidate> Selected { get; } = new();
    /// <summary>Files picked with "Browse for a file…".</summary>
    public string[] BrowsedFiles { get; private set; } = Array.Empty<string>();
    public string GroupName => GroupBox.Text.Trim();

    public AddProgramsWindow(IReadOnlyList<AppEntry> existing, IEnumerable<string> groups, string group, string startTab = "installed")
    {
        InitializeComponent();
        this.existing = existing;
        GroupChips.ItemsSource = groups.ToList();
        GroupBox.Text = group;
        Loaded += (_, _) =>
        {
            FilterBox.Focus();
            if (startTab == "bookmarks") TabBookmarks.IsChecked = true; // its Checked handler shows the tab
            else ShowTab(startTab);
        };
    }

    // ------------------------------------------------------------ Tabs and loading

    void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        ShowTab(sender == TabGames ? "games" : sender == TabRunning ? "running" : sender == TabBookmarks ? "bookmarks" : "installed");
    }

    void ShowTab(string name)
    {
        tab = name;
        if (lists.TryGetValue(name, out var list) && list != null) { Bind(list); return; }

        AppList.ItemsSource = null;
        SetMessage(name switch
        {
            "games" => "Looking for your games…",
            "running" => "Checking what's open…",
            "bookmarks" => "Reading your browsers' bookmarks…",
            _ => "Looking for your apps…"
        }, "");
        if (loading.Add(name)) _ = LoadAsync(name);
    }

    async Task LoadAsync(string name)
    {
        // The shell lookups want a single-threaded (STA) thread, so give them one.
        var result = await RunOnSta(() => name switch
        {
            "games" => AppDiscovery.Games(),
            "running" => AppDiscovery.Running(),
            "bookmarks" => Browsers.Bookmarks(),
            _ => AppDiscovery.InstalledApps()
        });

        foreach (var c in result) c.AlreadyAdded = existing.Any(c.Matches);
        lists[name] = result;
        loading.Remove(name);
        if (tab == name) Bind(result);

        // Fetch icons in the background, then show them as they arrive.
        await RunOnSta(() =>
        {
            foreach (var c in result)
            {
                var icon = c.LoadIcon();
                Dispatcher.InvokeAsync(() => c.Icon = icon);
            }
            return 0;
        });
    }

    static Task<T> RunOnSta<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>();
        var thread = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    void Bind(List<Candidate> list)
    {
        var view = CollectionViewSource.GetDefaultView(list);
        view.Filter = o => o is Candidate c && Matches(c);
        AppList.ItemsSource = view;
        UpdateMessage();
    }

    bool Matches(Candidate c)
    {
        var q = FilterBox.Text.Trim();
        return q.Length == 0 || c.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                             || c.Detail.Contains(q, StringComparison.CurrentCultureIgnoreCase);
    }

    void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (AppList.ItemsSource is ICollectionView view) view.Refresh();
        UpdateMessage();
    }

    void UpdateMessage()
    {
        if (!lists.TryGetValue(tab, out var list) || list == null) return;
        if (list.Count == 0)
            SetMessage(tab switch
            {
                "games" => "No games found",
                "running" => "Nothing to add is open",
                "bookmarks" => "No bookmarks found",
                _ => "No apps found"
            }, tab switch
            {
                "games" => "Steam, Epic Games and Riot games show up here. Xbox and Microsoft Store games are under Installed apps.",
                "running" => "Open the program you want to add, then come back to this tab.",
                "bookmarks" => "Bookmarks from Zen, Firefox, Chrome, Edge, Brave, Vivaldi and Opera show up here.",
                _ => "Try Browse for a file instead."
            });
        else if (AppList.ItemsSource is ICollectionView view && view.IsEmpty)
            SetMessage("No matches", "Try a different name.");
        else
            Message.Visibility = Visibility.Collapsed;
    }

    void SetMessage(string title, string text)
    {
        MessageTitle.Text = title;
        MessageText.Text = text;
        MessageText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Message.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------ Picking

    void Row_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not Candidate c || c.AlreadyAdded) return;
        c.IsChecked = !c.IsChecked;
        UpdateAddButton();
    }

    IEnumerable<Candidate> Ticked() =>
        lists.Values.Where(l => l != null).SelectMany(l => l!).Where(c => c.IsChecked);

    void UpdateAddButton()
    {
        var count = Ticked().Count();
        AddButton.IsEnabled = count > 0;
        AddButton.Content = count switch { 0 => "Add", 1 => "Add 1 program", _ => $"Add {count} programs" };
    }

    void GroupChip_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is string name) GroupBox.Text = name;
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        Selected.AddRange(Ticked());
        if (Selected.Count > 0) DialogResult = true;
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Add programs",
            Filter = "Programs and shortcuts|*.exe;*.lnk;*.url;*.bat;*.cmd;*.appref-ms|All files|*.*",
            Multiselect = true,
            DereferenceLinks = false
        };
        if (dlg.ShowDialog(this) != true) return;
        BrowsedFiles = dlg.FileNames;
        Selected.AddRange(Ticked());
        DialogResult = true;
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { DialogResult = false; e.Handled = true; }
    }

    void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
