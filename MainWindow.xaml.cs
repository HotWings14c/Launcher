using System.IO;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Launcher;

public partial class MainWindow : Window, IDashboardHost
{
    readonly AppData data;
    readonly ObservableCollection<AppEntry> apps;
    readonly ListCollectionView view;
    readonly AppComparer comparer = new();
    readonly ObservableCollection<NavItem> navItems = new();
    readonly ObservableCollection<NavItem> categoryItems = new();
    readonly DispatcherTimer clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly MediaService media = new();
    readonly HardwareMonitor hardware = new();
    readonly DispatcherTimer hardwareTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    bool hardwareBusy;
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    readonly DispatcherTimer sidebarTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    TrayIcon? tray;

    NavItem? current;
    string sortMode = "Name";
    bool ready;
    bool syncingSelection;
    Action? toastAction;

    public MainWindow()
    {
        data = Storage.Load();
        discord = new DiscordVoice(data.Settings, Save);
        InitCustomWidgets();
        discord.Changed += () => { foreach (var w in AllCards().OfType<DiscordWidget>()) w.Update(); };
        data.Settings.UpgradeLook();
        // See-through (no blur) needs a layered window, which Windows only allows before the window first appears.
        if (data.Settings.BackgroundStyle == "Transparent" && !data.Settings.ClearBlur)
        {
            WindowStyle = WindowStyle.None; // must already be None before turning transparency on
            AllowsTransparency = true;
            seeThroughWindow = true;
        }
        ApplyLook();
        InitializeComponent();

        foreach (var a in data.Apps) a.RefreshState();
        apps = new ObservableCollection<AppEntry>(data.Apps);
        view = new ListCollectionView(apps) { Filter = Matches, CustomSort = comparer };
        AppGrid.ItemsSource = view;
        clockTimer.Start();
        media.Changed += () => Dispatcher.InvokeAsync(() => { foreach (var w in AllCards().OfType<MediaWidget>()) w.Update(media); });
        _ = media.InitAsync();
        hardwareTimer.Tick += async (_, _) =>
        {
            var showing = AllCards().OfType<HardwareWidget>().Any() && (display != null || (IsVisible && WindowState != WindowState.Minimized));
            if (hardwareBusy || !showing) return;
            hardwareBusy = true;
            try
            {
                var snapshot = await Task.Run(hardware.Read);
                foreach (var w in AllCards().OfType<HardwareWidget>()) w.Update(snapshot);
            }
            catch { }
            finally { hardwareBusy = false; }
        };
        hardwareTimer.Start();

        navItems.Add(new NavItem { Kind = NavKind.All, Name = "All programs", Glyph = "" });
        navItems.Add(new NavItem { Kind = NavKind.Favorites, Name = "Favorites", Glyph = "" });
        navItems.Add(new NavItem { Kind = NavKind.Recent, Name = "Recent", Glyph = "" });
        NavList.ItemsSource = navItems;
        CategoryList.ItemsSource = categoryItems;
        BottomNav.ItemsSource = new[]
        {
            new NavItem { Kind = NavKind.Customize, Name = "Customize", Glyph = "\uE771" },
            new NavItem { Kind = NavKind.Settings, Name = "Settings", Glyph = "\uE713" }
        };

        foreach (var (name, hex) in ThemeManager.Accents)
        {
            var swatch = new RadioButton
            {
                Style = (Style)FindResource("Swatch"),
                GroupName = "Accent",
                Tag = hex,
                ToolTip = name,
                Background = new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex))
            };
            swatch.Checked += Accent_Checked;
            AccentSwatches.Children.Add(swatch);
        }

        toastTimer.Tick += (_, _) => HideToast();
        sidebarTimer.Tick += SidebarTimer_Tick;
        ApplySidebarPinned(data.Settings.SidebarPinned);
        tray = new TrayIcon(this);

        // Restore settings
        Width = Math.Max(MinWidth, data.Settings.Width);
        Height = Math.Max(MinHeight, data.Settings.Height);
        WindowStartupLocation = WindowStartupLocation.Manual; // placed in PlaceWindow()
        LocationChanged += (_, _) => RememberPlacement();
        Loaded += (_, _) => { if (data.Settings.WindowMaximized) WindowState = WindowState.Maximized; };
        if (Storage.RecoveredFrom is { } recovered)
            Loaded += (_, _) => ShowToast($"Your EDASH data file was damaged (usually by a sudden shutdown), so it was restored from {System.IO.Path.GetFileName(recovered)}.");
        sortMode = data.Settings.SortMode;
        ApplyTileSize(data.Settings.TileSize);
        (sortMode switch { "Used" => SortUsed, "Recent" => SortRecent, _ => SortName }).IsChecked = true;
        (data.Settings.TileSize switch { "S" => SizeS, "L" => SizeL, _ => SizeM }).IsChecked = true;

        InitAccentSpectrum();
        BuildCustomizePage();
        InitDashboard();
        InitUpdates();
        InitDropOverlay();
        if (data.Settings.ExplorerMenu) ExplorerMenu.Register(); // keeps it pointing at this copy
        if (data.Settings.BrowserButton) Browsers.RegisterProtocol();
        InitTutorial();
        Dispatcher.InvokeAsync(AutoBackup, DispatcherPriority.ApplicationIdle);
        (data.Settings.AllView == "List" ? ViewList : ViewBoard).IsChecked = true;
        ready = true;
        RebuildCategories();
        NavList.SelectedIndex = 0;
    }

    // ---------------------------------------------------------------- View

    bool Matches(object o)
    {
        if (o is not AppEntry a) return false;

        // Searching looks through everything, whatever is selected in the sidebar.
        var q = SearchBox.Text.Trim();
        if (q.Length > 0)
            return a.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || a.Category.Contains(q, StringComparison.OrdinalIgnoreCase)
                || System.IO.Path.GetFileName(a.Path).Contains(q, StringComparison.OrdinalIgnoreCase);

        return current?.Kind switch
        {
            NavKind.Favorites => a.IsFavorite,
            NavKind.Recent => a.LastLaunched != null,
            NavKind.Category => a.Category.Equals(current.Name, StringComparison.OrdinalIgnoreCase),
            _ => true
        };
    }

    void Refresh()
    {
        if (!ready) return;

        var q = SearchBox.Text.Trim();
        comparer.Mode = current?.Kind == NavKind.Recent ? "Recent" : sortMode;
        boardMode = current?.Kind == NavKind.All && q.Length == 0 && data.Settings.AllView == "Board";
        view.Refresh();
        RebuildBoards();

        navItems[0].Count = apps.Count;
        navItems[1].Count = apps.Count(a => a.IsFavorite);
        navItems[2].Count = apps.Count(a => a.LastLaunched != null);
        foreach (var c in categoryItems)
            c.Count = apps.Count(a => a.Category.Equals(c.Name, StringComparison.OrdinalIgnoreCase));
        NoCategoriesText.Visibility = categoryItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        ViewTitle.Text = q.Length > 0 ? $"Results for “{q}”" : current?.Name ?? "All programs";
        var shown = boardMode ? apps.Count : view.Count;
        ViewCount.Text = shown == 1 ? "1 program" : $"{shown} programs";

        var onCustomize = current?.Kind == NavKind.Customize;
        var onSettings = current?.Kind == NavKind.Settings || onCustomize;
        SettingsPanel.Visibility = current?.Kind == NavKind.Settings ? Visibility.Visible : Visibility.Collapsed;
        CustomizePanel.Visibility = onCustomize ? Visibility.Visible : Visibility.Collapsed;
        TilesScroller.Visibility = onSettings || boardMode ? Visibility.Collapsed : Visibility.Visible;
        Board.Visibility = boardMode && !onSettings ? Visibility.Visible : Visibility.Collapsed;
        BoardTools.Visibility = boardMode && !onSettings ? Visibility.Visible : Visibility.Collapsed;
        ViewToggle.Visibility = current?.Kind == NavKind.All && q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        HeaderTools.Visibility = onSettings ? Visibility.Collapsed : Visibility.Visible;
        ViewCount.Visibility = onSettings ? Visibility.Collapsed : Visibility.Visible;

        EmptyState.Visibility = !onSettings && (boardMode ? Board.Cards.Count == 0 : view.Count == 0)
            ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.IsHitTestVisible = !boardMode; // on the board, right-clicks go through to it
        (EmptyGlyph.Text, EmptyTitle.Text, EmptyText.Text) =
            q.Length > 0 ? ("", "No matches", "Try a different name, or press Esc to clear the search.")
            : boardMode && apps.Count > 0 ? ("\uE8A9", "This page is empty", "Right-click here to add a group or widget, or drag a card onto this page's tab.")
            : current?.Kind switch
            {
                NavKind.Favorites => ("", "No favorites yet", "Right-click a program and choose Add to favorites."),
                NavKind.Recent => ("", "Nothing launched yet", "Programs you open will show up here."),
                NavKind.Category => ("", "This group is empty", "Drop programs here, or right-click a program, choose Edit and pick this group."),
                _ => ("", "Nothing here yet", "Drag programs, shortcuts or folders onto this window, or click Add program.")
            };
    }

    void ApplyTileSize(string size)
    {
        var (w, h, icon) = size switch
        {
            "S" => (100.0, 100.0, 32.0),
            "L" => (156.0, 152.0, 64.0),
            _ => (124.0, 124.0, 48.0)
        };
        Resources["TileWidth"] = w;
        Resources["TileHeight"] = h;
        Resources["TileIconSize"] = icon;
        var (cell, miniIcon) = size switch { "S" => (80.0, 28.0), "L" => (112.0, 48.0), _ => (94.0, 36.0) };
        System.Windows.Application.Current.Resources["MiniCell"] = cell;
        System.Windows.Application.Current.Resources["MiniIcon"] = miniIcon;
        data.Settings.TileSize = size;
        if (ready) RecomputeBoards();
    }

    // ---------------------------------------------------------------- Sidebar

    void RebuildCategories(string? select = null)
    {
        var names = data.Categories
            .Concat(apps.Select(a => a.Category))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        data.Categories = names;

        select ??= current?.Kind == NavKind.Category ? current.Name : null;

        syncingSelection = true;
        categoryItems.Clear();
        foreach (var n in names)
            categoryItems.Add(new NavItem { Kind = NavKind.Category, Name = n, Glyph = "" });
        syncingSelection = false;

        if (select != null)
        {
            var match = categoryItems.FirstOrDefault(c => c.Name.Equals(select, StringComparison.OrdinalIgnoreCase));
            if (match != null) CategoryList.SelectedItem = match;
            else NavList.SelectedIndex = 0;
        }
        Refresh();
    }

    void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e) => SelectFrom(NavList);
    void CategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e) => SelectFrom(CategoryList);
    void BottomNav_SelectionChanged(object sender, SelectionChangedEventArgs e) => SelectFrom(BottomNav);

    // The sidebar has three lists; picking in one clears the others.
    void SelectFrom(ListBox source)
    {
        if (syncingSelection || source.SelectedItem is not NavItem item) return;
        syncingSelection = true;
        foreach (var list in new[] { NavList, CategoryList, BottomNav })
            if (list != source) list.SelectedItem = null;
        syncingSelection = false;

        current = item;
        if (item.Kind is NavKind.Settings or NavKind.Customize)
        {
            if (SearchBox.Text.Length > 0) SearchBox.Clear();
            if (item.Kind == NavKind.Settings) LoadSettingsPage();
            else LoadCustomizePage();
        }
        Refresh();
    }

    void NewCategory_Click(object sender, RoutedEventArgs e) => CreateGroup(CurrentPage);

    void RenameCategory_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is NavItem item) RenameGroup(item.Name);
    }

    void DeleteCategory_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is NavItem item) DeleteGroup(item.Name);
    }

    void RenameGroup(string oldName)
    {
        var name = InputDialog.Ask(this, "Rename group", "Group name", oldName)?.Trim();
        if (string.IsNullOrEmpty(name) || name == oldName) return;
        RenameGroupTo(oldName, name);
    }

    void RenameGroupTo(string oldName, string name)
    {
        foreach (var a in apps.Where(a => a.Category.Equals(oldName, StringComparison.OrdinalIgnoreCase)))
            a.Category = name;
        if (data.Islands.Remove(oldName.ToLowerInvariant(), out var size))
            data.Islands[name.ToLowerInvariant()] = size;
        var orderIndex = data.DashboardOrder.IndexOf(GroupIsland.KeyFor(oldName));
        if (orderIndex >= 0) data.DashboardOrder[orderIndex] = GroupIsland.KeyFor(name);
        data.Categories.RemoveAll(c => c.Equals(oldName, StringComparison.OrdinalIgnoreCase));
        data.Categories.Add(name);

        var wasOpen = current?.Kind == NavKind.Category && current.Name.Equals(oldName, StringComparison.OrdinalIgnoreCase);
        RebuildCategories(wasOpen ? name : null);
        Save();
    }

    void DeleteGroup(string name)
    {
        var moved = apps.Where(a => a.Category.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var a in moved) a.Category = "";
        data.Categories.RemoveAll(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
        var orderIndex = data.DashboardOrder.IndexOf(GroupIsland.KeyFor(name));
        if (orderIndex >= 0) data.DashboardOrder.RemoveAt(orderIndex);

        if (current?.Kind == NavKind.Category && current.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        {
            current = null;
            NavList.SelectedIndex = 0;
        }
        RebuildCategories();
        Save();

        ShowToast($"Deleted “{name}”. Its programs are still in All programs.", "Undo", () =>
        {
            foreach (var a in moved) a.Category = name;
            data.Categories.Add(name);
            if (orderIndex >= 0) data.DashboardOrder.Insert(Math.Min(orderIndex, data.DashboardOrder.Count), GroupIsland.KeyFor(name));
            RebuildCategories();
            Save();
        });
    }

    // ---------------------------------------------------------------- Dashboard (the main window hosts the boards)

    bool boardMode;  // All programs shown as a board of cards (vs. a plain list)
    DisplayWindow? display;
    readonly NetworkMonitor network = new();
    readonly Dictionary<string, WeatherResult?> weatherCache = new();
    readonly DispatcherTimer slowTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    IReadOnlyList<MixerRow> lastMixer = Array.Empty<MixerRow>();
    int slowTicks;
    readonly ObservableCollection<PageTab> pageTabs = new();

    IEnumerable<DashboardCard> AllCards() =>
        display == null ? Board.Cards : Board.Cards.Concat(display.Surface.Cards);

    public bool LayoutLocked => data.Settings.LockLayout;
    public IReadOnlyList<PageInfo> Pages => data.Pages;
    public MediaService Media => media;
    public AppEntry? FindApp(string id) => apps.FirstOrDefault(a => a.Id.ToString() == id);

    string PageOrHome(string id) => data.Pages.Any(p => p.Id == id) ? id : data.Pages[0].Id;
    string CurrentPage => PageOrHome(data.Settings.CurrentPage);

    void InitDashboard()
    {
        Board.Host = this;
        Board.Zoom = Math.Clamp(data.Settings.Zoom, DashboardSurface.MinZoom, DashboardSurface.MaxZoom);
        ZoomButton.Content = $"{Board.Zoom * 100:0}%";
        Board.ZoomChanged += z =>
        {
            data.Settings.Zoom = z;
            ZoomButton.Content = $"{z * 100:0}%";
            Save();
        };
        PagesBar.ItemsSource = pageTabs;
        ApplyLock();

        clockTimer.Tick += (_, _) =>
        {
            var cards = AllCards().ToList();
            foreach (var clock in cards.OfType<ClockWidget>()) clock.Tick();
            foreach (var cal in cards.OfType<CalendarWidget>()) cal.Tick();
            foreach (var t in cards.OfType<TimerWidget>().GroupBy(t => t.Info).Select(g => g.ToList()))
            {
                var finished = false;
                foreach (var copy in t) finished |= copy.Tick();
                if (finished) TimerFinished(t[0]);
            }
            if (cards.OfType<NetworkWidget>().Any())
            {
                network.Sample();
                foreach (var n in cards.OfType<NetworkWidget>()) n.Update(network);
            }
        };

        slowTimer.Tick += (_, _) =>
        {
            slowTicks++;
            var cards = AllCards().ToList();
            if (cards.OfType<MixerWidget>().Any())
            {
                lastMixer = AudioMixer.Read();
                foreach (var m in cards.OfType<MixerWidget>()) m.Update(lastMixer);
            }
            if (slowTicks % 30 == 0) foreach (var d in cards.OfType<DiskWidget>()) d.Refresh();
            if (slowTicks % 30 == 0) foreach (var w in cards.OfType<WeatherWidget>()) _ = UpdateWeatherAsync(w);
            if (slowTicks % 300 == 0) foreach (var w in cards.OfType<SitesWidget>().GroupBy(s => s.Info).Select(g => g.First())) _ = UpdateSitesAsync(w);
            if (slowTicks % 5 == 1)
            {
                // Keep the Discord call widget connected while one is on a board (Discord may be opened later).
                if (cards.OfType<DiscordWidget>().Any()) { if (!discord.Connected) _ = discord.ConnectAsync(interactive: false); }
                else if (discord.Connected) discord.Disconnect();
            }
            if (slowTicks % 30 == 0) foreach (var w in cards.OfType<SteamWidget>().GroupBy(s => s.Info).Select(g => g.First())) _ = UpdateSteamAsync(w);
            if (slowTicks % 2 == 0 && (quickSearch?.IsVisible == true || (IsVisible && WindowState != WindowState.Minimized) || display != null))
                _ = RefreshRunningAsync();
        };
        slowTimer.Start();

        if (data.Settings.DisplayEnabled) Dispatcher.InvokeAsync(OpenDisplay, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Builds the cards for one page: its groups, the "not in a group" island and its widgets.</summary>
    List<DashboardCard> BuildCards(string pageId)
    {
        var order = Comparer<AppEntry>.Create((x, y) => comparer.Compare(x, y));
        var byKey = new Dictionary<string, DashboardCard>();

        foreach (var c in categoryItems)
        {
            var members = apps.Where(a => a.Category.Equals(c.Name, StringComparison.OrdinalIgnoreCase)).OrderBy(a => a, order).ToList();
            var layout = GroupLayout(c.Name, members.Count);
            if (PageOrHome(layout.Page) != pageId) continue;
            var island = new GroupIsland(c.Name, members, layout);
            byKey[island.Key] = island;
        }

        // Programs placed on the board by themselves get their own card instead of sitting in "Not in a group".
        var placed = new HashSet<Guid>();
        foreach (var a in apps.Where(a => a.Category.Length == 0))
        {
            if (!data.Islands.TryGetValue(AppCard.LayoutKey(a), out var single)) continue;
            placed.Add(a.Id);
            if (PageOrHome(single.Page) != pageId) continue;
            var card = new AppCard(a, single);
            byKey[card.Key] = card;
        }

        var loose = apps.Where(a => a.Category.Length == 0 && !placed.Contains(a.Id)).OrderBy(a => a, order).ToList();
        if (loose.Count > 0)
        {
            var layout = GroupLayout(GroupIsland.UngroupedKey, loose.Count);
            if (PageOrHome(layout.Page) == pageId)
            {
                var island = new GroupIsland("", loose, layout, ungrouped: true);
                byKey[island.Key] = island;
            }
        }

        foreach (var w in data.Widgets.Where(w => PageOrHome(w.Page) == pageId))
        {
            var card = CreateWidget(w);
            byKey[card.Key] = card;
        }

        // Saved order decides which card is drawn on top.
        foreach (var key in byKey.Keys.Where(k => !data.DashboardOrder.Contains(k)).ToList()) data.DashboardOrder.Add(key);
        var result = byKey.Values.OrderBy(c => data.DashboardOrder.IndexOf(c.Key)).ToList();
        for (int i = 0; i < result.Count; i++) result[i].Z = i;
        return result;
    }

    IslandLayout GroupLayout(string name, int count)
    {
        var key = name.ToLowerInvariant();
        if (!data.Islands.TryGetValue(key, out var layout))
        {
            layout = new IslandLayout { Cols = Math.Clamp(count, 3, 4), Rows = count > 4 ? 2 : 1, Page = data.Pages[0].Id };
            data.Islands[key] = layout;
        }
        return layout;
    }

    WidgetCard CreateWidget(WidgetInfo w)
    {
        WidgetCard card = w.Type switch
        {
            "media" => new MediaWidget(w),
            "hardware" => new HardwareWidget(w),
            "weather" => new WeatherWidget(w),
            "notes" => new NotesWidget(w),
            "todo" => new TodoWidget(w),
            "disk" => new DiskWidget(w),
            "network" => new NetworkWidget(w),
            "mixer" => new MixerWidget(w),
            "calendar" => new CalendarWidget(w),
            "timer" => new TimerWidget(w),
            "clipboard" => new ClipboardWidget(w, clipHistory),
            "steam" => new SteamWidget(w),
            "discord" => new DiscordWidget(w, discord),
            "sites" => new SitesWidget(w),
            "custom" => new CustomWidget(w),
            _ => new ClockWidget(w)
        };
        switch (card)
        {
            case MediaWidget m: m.Update(media); break;
            case HardwareWidget h: h.Update(hardware.Last); break;
            case NetworkWidget n: n.Update(network); break;
            case MixerWidget x: x.Update(lastMixer); break;
            case SitesWidget sites:
                if (sitesCache.TryGetValue(w.Id, out var cachedSites)) sites.Show(cachedSites.Sites, cachedSites.Browser);
                else _ = UpdateSitesAsync(sites);
                break;
            case SteamWidget steam:
                steam.Show(steamCache.GetValueOrDefault(w.Id));
                if (!steamCache.ContainsKey(w.Id)) _ = UpdateSteamAsync(steam);
                break;
            case WeatherWidget weather:
                weather.Show(weatherCache.GetValueOrDefault(w.Id));
                if (!weatherCache.ContainsKey(w.Id)) _ = UpdateWeatherAsync(weather);
                break;
        }
        return card;
    }

    void RebuildBoards()
    {
        if (boardMode)
        {
            Board.PageId = CurrentPage;
            Board.SetCards(BuildCards(CurrentPage));
        }
        else Board.Cards.Clear();

        if (display != null)
        {
            display.Surface.PageId = PageOrHome(data.Settings.DisplayPage);
            display.Surface.SetCards(BuildCards(display.Surface.PageId));
        }
        RefreshPageTabs();
    }

    void RecomputeBoards()
    {
        Board.RecomputeAll();
        display?.Surface.RecomputeAll();
    }

    // ----- cards

    public void CardLayoutChanged(DashboardCard card)
    {
        // Whatever was moved last stays on top.
        data.DashboardOrder.Remove(card.Key);
        data.DashboardOrder.Add(card.Key);
        Save();
        // Keep the other screen in step if it shows the same page.
        var onBoard = Board.Cards.Contains(card);
        if (display != null && (onBoard ? display.Surface.PageId == Board.PageId : Board.PageId == display.Surface.PageId)) RebuildBoards();
        else foreach (var c in (onBoard ? Board.Cards : display!.Surface.Cards)) c.Z = data.DashboardOrder.IndexOf(c.Key);
    }

    public void SetCardColor(DashboardCard card, string hex)
    {
        card.Layout.Color = hex;
        card.LookChanged();
        Save();
    }

    public void ToggleLock()
    {
        data.Settings.LockLayout = !data.Settings.LockLayout;
        ApplyLock();
        Save();
        ShowToast(data.Settings.LockLayout ? "Layout locked. Cards can't be moved or resized." : "Layout unlocked.");
    }

    void ApplyLock()
    {
        var locked = data.Settings.LockLayout;
        System.Windows.Application.Current.Resources["GripVisibility"] = locked ? Visibility.Collapsed : Visibility.Visible;
        LockButton.Content = locked ? "" : "";
        LockButton.ToolTip = locked ? "Layout locked — click to unlock" : "Lock the layout";
        LockButton.Foreground = locked ? (System.Windows.Media.Brush)FindResource("AccentHoverBrush") : (System.Windows.Media.Brush)FindResource("SubTextBrush");
    }

    void Lock_Click(object sender, RoutedEventArgs e) => ToggleLock();
    void Zoom_Click(object sender, RoutedEventArgs e) => Board.Zoom = 1;

    void View_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string view } || !ready) return;
        data.Settings.AllView = view;
        Save();
        Refresh();
    }

    // ----- pages

    public class PageTab : System.ComponentModel.INotifyPropertyChanged
    {
        bool isCurrent, isDropHover;
        public required PageInfo Info { get; init; }
        public string Name => Info.Name;
        public bool IsCurrent { get => isCurrent; set { isCurrent = value; Changed(nameof(IsCurrent)); } }
        public bool IsDropHover { get => isDropHover; set { if (isDropHover == value) return; isDropHover = value; Changed(nameof(IsDropHover)); } }
        void Changed(string n) => PropertyChanged?.Invoke(this, new(n));
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }

    void RefreshPageTabs()
    {
        pageTabs.Clear();
        foreach (var p in data.Pages) pageTabs.Add(new PageTab { Info = p, IsCurrent = p.Id == CurrentPage });
    }

    void SwitchPage(string id)
    {
        data.Settings.CurrentPage = id;
        Save();
        if (current?.Kind != NavKind.All || SearchBox.Text.Length > 0) { SearchBox.Clear(); NavList.SelectedIndex = 0; }
        if (!boardMode && data.Settings.AllView != "Board") ViewBoard.IsChecked = true;
        Refresh();
    }

    void PageTab_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PageTab tab) SwitchPage(tab.Info.Id);
    }

    PageInfo? AskNewPage()
    {
        var name = InputDialog.Ask(this, "New page", "Page name", $"Page {data.Pages.Count + 1}")?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        var page = new PageInfo { Name = name };
        data.Pages.Add(page);
        return page;
    }

    void NewPage_Click(object sender, RoutedEventArgs e)
    {
        if (AskNewPage() is { } page) SwitchPage(page.Id);
    }

    void RenamePage_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PageTab tab) return;
        var name = InputDialog.Ask(this, "Rename page", "Page name", tab.Info.Name)?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        tab.Info.Name = name;
        Save();
        RefreshPageTabs();
    }

    void DeletePage_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PageTab tab) return;
        if (data.Pages.Count == 1) { ShowToast("You need at least one page."); return; }
        var page = tab.Info;
        data.Pages.Remove(page);
        var home = data.Pages[0].Id;
        // Its cards move to the first page rather than disappearing.
        foreach (var layout in data.Islands.Values.Cast<IslandLayout>().Concat(data.Widgets).Where(l => l.Page == page.Id))
        {
            layout.Page = home;
            layout.X = layout.Y = -1;
        }
        if (data.Settings.CurrentPage == page.Id) data.Settings.CurrentPage = home;
        if (data.Settings.DisplayPage == page.Id) data.Settings.DisplayPage = home;
        Save();
        Refresh();
        ShowToast($"Deleted page “{page.Name}”. Its cards moved to “{data.Pages[0].Name}”.");
    }

    public void MoveCardToPage(DashboardCard card, string pageId)
    {
        card.Layout.Page = pageId;
        card.Layout.X = card.Layout.Y = -1; // find a free spot on the new page
        Save();
        Refresh();
        ShowToast($"Moved to “{data.Pages.First(p => p.Id == pageId).Name}”.", "Go there", () => SwitchPage(pageId));
    }

    public void NewPageWithCard(DashboardCard card)
    {
        if (AskNewPage() is { } page) MoveCardToPage(card, page.Id);
    }

    PageTab? TabAt(Point screenPoint)
    {
        if (!BoardTools.IsVisible) return null;
        foreach (var tab in pageTabs)
        {
            if (PagesBar.ItemContainerGenerator.ContainerFromItem(tab) is not FrameworkElement el || !el.IsVisible) continue;
            var topLeft = el.PointToScreen(new Point(0, 0));
            var bottomRight = el.PointToScreen(new Point(el.ActualWidth, el.ActualHeight));
            if (screenPoint.X >= topLeft.X && screenPoint.X <= bottomRight.X && screenPoint.Y >= topLeft.Y - 6 && screenPoint.Y <= bottomRight.Y + 6)
                return tab;
        }
        return null;
    }

    public void CardMoving(DashboardCard card, Point screenPoint)
    {
        var hover = TabAt(screenPoint);
        foreach (var tab in pageTabs) tab.IsDropHover = tab == hover && tab.Info.Id != PageOrHome(card.Layout.Page);
    }

    public bool CardDropped(DashboardCard card, Point screenPoint)
    {
        var tab = TabAt(screenPoint);
        foreach (var t in pageTabs) t.IsDropHover = false;
        if (tab == null || tab.Info.Id == PageOrHome(card.Layout.Page)) return false;
        MoveCardToPage(card, tab.Info.Id);
        return true;
    }

    // ----- groups

    public void OpenGroup(GroupIsland island)
    {
        if (island.IsUngrouped)
        {
            ViewList.IsChecked = true; // shows every program as a list
            return;
        }
        var match = categoryItems.FirstOrDefault(c => c.Name.Equals(island.Name, StringComparison.OrdinalIgnoreCase));
        if (match != null) CategoryList.SelectedItem = match;
    }

    public void OpenAll(GroupIsland island)
    {
        var list = island.Apps.Where(a => !a.IsMissing).ToList();
        if (list.Count == 0) { ShowToast("There's nothing to open in this group."); return; }
        foreach (var a in list.Where(a => !a.IsRunning)) Launch(a);
        ShowToast(list.Count == 1 ? $"Opening {list[0].Name}." : $"Opening {list.Count} programs from “{island.Name}”.");
    }

    public void EditGroup(GroupIsland island)
    {
        var dlg = new GroupEditDialog(island.Name, island.Layout.Color, island.Layout.Glyph) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        island.Layout.Color = dlg.ColorHex;
        island.Layout.Glyph = dlg.Glyph;
        if (dlg.GroupName.Length > 0 && dlg.GroupName != island.Name) RenameGroupTo(island.Name, dlg.GroupName);
        Save();
        Refresh();
    }

    public void DeleteGroup(GroupIsland island) => DeleteGroup(island.Name);
    public void NewGroup(string pageId) => CreateGroup(pageId);
    public void AddProgram() => Add_Click(this, new RoutedEventArgs());
    public void AddFiles(string[] files, string? group) => AddPaths(files, group);

    // ----- single program cards

    public void PlaceOnBoard(AppEntry app, Point at, string pageId)
    {
        app.Category = "";
        data.Islands[AppCard.LayoutKey(app)] = new IslandLayout { Cols = 1, Rows = 1, X = at.X, Y = at.Y, Page = pageId };
        BringToFront("a:" + app.Id.ToString("N"));
        Save();
        Refresh();
    }

    public void AddFilesAt(string[] files, Point at, double step, string pageId)
    {
        var added = AddPaths(files, "", quiet: true);
        // Files that were already in the Launcher get placed too.
        var targets = files.Select(f => apps.FirstOrDefault(a => a.Path.Equals(f, StringComparison.OrdinalIgnoreCase)))
                           .OfType<AppEntry>().Distinct().ToList();
        for (int i = 0; i < targets.Count; i++)
        {
            targets[i].Category = "";
            data.Islands[AppCard.LayoutKey(targets[i])] = new IslandLayout
            {
                Cols = 1, Rows = 1, X = at.X + i * step, Y = at.Y, Page = pageId
            };
            BringToFront("a:" + targets[i].Id.ToString("N"));
        }
        Save();
        Refresh();
        if (added.Count > 0) ShowToast(added.Count == 1 ? $"Added {added[0].Name}." : $"Added {added.Count} programs.");
    }

    public void UnpinApp(AppEntry app)
    {
        var key = AppCard.LayoutKey(app);
        if (!data.Islands.Remove(key, out var layout)) return;
        Save();
        Refresh();
        ShowToast($"Moved {app.Name} back to “Not in a group”.", "Undo", () => { data.Islands[key] = layout; Save(); Refresh(); });
    }

    void BringToFront(string cardKey)
    {
        data.DashboardOrder.Remove(cardKey);
        data.DashboardOrder.Add(cardKey);
    }

    // ----- where new programs go

    public const string RecentlyAdded = "Recently Added";

    /// <summary>
    /// The group new programs go into when none was picked: the group being viewed, otherwise "Recently Added"
    /// (created on the current page the first time it's needed).
    /// </summary>
    string DefaultGroup()
    {
        if (current?.Kind == NavKind.Category) return current.Name;
        if (!data.Categories.Contains(RecentlyAdded, StringComparer.OrdinalIgnoreCase))
        {
            data.Categories.Add(RecentlyAdded);
            if (!data.Islands.ContainsKey(RecentlyAdded.ToLowerInvariant()))
                data.Islands[RecentlyAdded.ToLowerInvariant()] = new IslandLayout
                {
                    Cols = 4, Rows = 1, Page = PageOrHome(data.Settings.CurrentPage), Glyph = "\uE823"
                };
            RebuildCategories();
        }
        return data.Categories.First(c => c.Equals(RecentlyAdded, StringComparison.OrdinalIgnoreCase));
    }

    void CreateGroup(string pageId)
    {
        var name = InputDialog.Ask(this, "New group", "Group name", "")?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        var exists = data.Categories.Contains(name, StringComparer.OrdinalIgnoreCase);
        if (!exists)
        {
            data.Categories.Add(name);
            data.Islands[name.ToLowerInvariant()] = new IslandLayout { Cols = 4, Rows = 1, Page = pageId };
        }
        RebuildCategories(current?.Kind == NavKind.All ? null : name);
        Save();
        if (!exists) ShowToast($"Created “{name}”. Drag programs onto it to fill it.");
    }

    // ----- programs

    public void ToggleFavorite(AppEntry a) { a.IsFavorite = !a.IsFavorite; Save(); Refresh(); }

    public void EditApp(AppEntry a)
    {
        var dlg = new EditAppWindow(a, data.Categories) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var oldShortcut = (a.ShortcutModifiers, a.ShortcutKey);
        dlg.ApplyTo(a);
        a.RefreshState();
        if (a.Category.Length > 0 && !data.Categories.Contains(a.Category, StringComparer.OrdinalIgnoreCase))
            data.Categories.Add(a.Category);
        RebuildCategories();
        Save();
        if (oldShortcut != (a.ShortcutModifiers, a.ShortcutKey)) RefreshAppShortcuts(a.HasShortcut ? a : null);
    }

    public void OpenLocation(AppEntry a)
    {
        if (a.Path.Contains("://")) { Launch(a); return; }
        if (!File.Exists(a.Path) && !Directory.Exists(a.Path)) { ShowToast($"Can't find {a.Path}"); return; }
        Process.Start("explorer.exe", $"/select,\"{a.Path}\"")?.Dispose();
    }

    public void RemoveApp(AppEntry a)
    {
        var index = apps.IndexOf(a);
        apps.Remove(a);
        Save();
        Refresh();
        if (a.HasShortcut) RegisterAppShortcuts();
        ShowToast($"Removed {a.Name}.", "Undo", () =>
        {
            apps.Insert(Math.Min(index, apps.Count), a);
            Save();
            Refresh();
            if (a.HasShortcut) RegisterAppShortcuts();
        });
    }

    void IDashboardHost.Launch(AppEntry app, bool admin, bool newCopy) => Launch(app, admin, newCopy);

    public void MoveToGroup(AppEntry app, string group)
    {
        // A program placed on the board by itself leaves its spot when it joins a group (or the list).
        var key = AppCard.LayoutKey(app);
        data.Islands.Remove(key, out var placedAt);
        if (app.Category.Equals(group, StringComparison.OrdinalIgnoreCase) && placedAt == null) return;

        var old = app.Category;
        app.Category = group;
        Save();
        Refresh();
        ShowToast(group.Length > 0 ? $"Moved {app.Name} to “{group}”."
                : old.Length > 0 ? $"Took {app.Name} out of “{old}”." : $"Moved {app.Name} to “Not in a group”.",
            "Undo", () =>
            {
                app.Category = old;
                if (placedAt != null) data.Islands[key] = placedAt;
                Save();
                Refresh();
            });
    }

    // ----- websites


    public void AddWebsite(string group)
    {
        var dlg = new WebsiteDialog { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var url = dlg.Url;
        if (apps.Any(a => a.Path.Equals(url, StringComparison.OrdinalIgnoreCase))) { ShowToast("That website is already here."); return; }

        var entry = new AppEntry { Name = dlg.SiteName, Path = url, Category = group.Length > 0 ? group : DefaultGroup() };
        entry.RefreshState();
        apps.Add(entry);
        Save();
        Refresh();
        ShowToast($"Added {entry.Name}.");
        _ = FetchSiteIconAsync(entry);
    }

    /// <summary>Adds a website tile (with its icon) unless it's already there.</summary>
    AppEntry? AddWebsiteEntry(string url, string name, string group)
    {
        if (apps.FirstOrDefault(a => a.Path.Equals(url, StringComparison.OrdinalIgnoreCase)) is { } existing)
        {
            ShowToast($"{existing.Name} is already here.");
            return null;
        }
        if (group.Length > 0 && !data.Categories.Contains(group, StringComparer.OrdinalIgnoreCase))
        {
            data.Categories.Add(group);
            RebuildCategories();
        }
        var entry = new AppEntry { Name = name, Path = url, Category = group };
        entry.RefreshState();
        apps.Add(entry);
        Save();
        Refresh();
        ShowToast($"Added {entry.Name}.");
        _ = FetchSiteIconAsync(entry);
        return entry;
    }

    /// <summary>Opens a web address in the default browser.</summary>
    void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex)
        {
            Log.Error("Open " + url, ex);
            ShowToast("Couldn't open the browser: " + ex.Message);
        }
    }

    void AddWebsite_Click(object sender, RoutedEventArgs e) =>
        AddWebsite(current?.Kind == NavKind.Category ? current.Name : "");

    /// <summary>Downloads the site's icon so the tile looks like the website.</summary>
    async Task FetchSiteIconAsync(AppEntry entry)
    {
        try
        {
            if (await Browsers.SiteIconAsync(new Uri(entry.Path).Host) is not { } file) return;
            entry.IconPath = file;
            entry.RefreshState();
            Save();
            Refresh();
        }
        catch { /* keeps the browser icon */ }
    }

    // ----- widgets

    public void ShowWidgetGallery(string pageId)
    {
        if (WidgetGalleryWindow.Pick(this) is { } choice) AddWidget(choice.Type, pageId, choice.CustomId);
    }

    public void AddWidget(string type, string pageId, string? customId = null)
    {
        var custom = type == "custom" && customId != null ? CustomWidgetLibrary.Find(customId) : null;
        if (type == "custom" && custom == null) return;
        var info = custom != null ? new WidgetInfo { Cols = custom.Width, Rows = custom.Height, CustomId = custom.Id } : type switch
        {
            "media" => new WidgetInfo { Cols = 4, Rows = 1 },
            "hardware" => new WidgetInfo { Cols = 7, Rows = 3 },
            "weather" => new WidgetInfo { Cols = 5, Rows = 2 },
            "notes" => new WidgetInfo { Cols = 3, Rows = 2 },
            "todo" => new WidgetInfo { Cols = 3, Rows = 3 },
            "disk" => new WidgetInfo { Cols = 4, Rows = 2 },
            "network" => new WidgetInfo { Cols = 4, Rows = 1 },
            "mixer" => new WidgetInfo { Cols = 5, Rows = 3 },
            "calendar" => new WidgetInfo { Cols = 4, Rows = 3 },
            "timer" => new WidgetInfo { Cols = 3, Rows = 2 },
            "clipboard" => new WidgetInfo { Cols = 3, Rows = 3 },
            "steam" => new WidgetInfo { Cols = 3, Rows = 3 },
            "discord" => new WidgetInfo { Cols = 3, Rows = 3 },
            "sites" => new WidgetInfo { Cols = 5, Rows = 2 },
            _ => new WidgetInfo { Cols = 3, Rows = 1 }
        };
        info.Type = type;
        info.Page = pageId;
        if (type == "weather")
        {
            var city = InputDialog.Ask(this, "Weather", "City", "Chicago")?.Trim();
            if (string.IsNullOrEmpty(city)) return;
            info.City = city;
        }
        data.Widgets.Add(info);
        Save();
        if (Board.PageId == pageId && (current?.Kind != NavKind.All || SearchBox.Text.Length > 0 || !boardMode))
        {
            SearchBox.Clear();
            ViewBoard.IsChecked = true;
            NavList.SelectedIndex = 0;
        }
        Refresh();
        if (type == "weather") _ = LocateWeatherAsync(info);
        if (type == "clipboard") StartClipboardWatch();
        if (type == "steam") ConnectSteam(info);
        if (type == "discord") { if (discord.IsSetUp) _ = discord.ConnectAsync(interactive: true); else SetUpDiscord(); }
        if (type == "mixer") { lastMixer = AudioMixer.Read(); foreach (var m in AllCards().OfType<MixerWidget>()) m.Update(lastMixer); }
    }

    public void RemoveWidget(WidgetCard widget)
    {
        var info = widget.Info;
        var index = data.Widgets.IndexOf(info);
        data.Widgets.Remove(info);
        Save();
        Refresh();
        StopClipboardWatchIfUnused();
        ShowToast("Widget removed.", "Undo", () =>
        {
            data.Widgets.Insert(Math.Min(index, data.Widgets.Count), info);
            Save();
            Refresh();
            StartClipboardWatch();
        });
    }

    public void WidgetAction(WidgetCard widget, string action)
    {
        switch (widget, action)
        {
            case (ClockWidget clock, "seconds"):
                clock.Info.ShowSeconds = !clock.Info.ShowSeconds;
                foreach (var c in AllCards().OfType<ClockWidget>().Where(c => c.Info == clock.Info)) c.OptionsChanged();
                break;
            case (ClockWidget clock, "24h"):
                clock.Info.Use24Hour = !clock.Info.Use24Hour;
                foreach (var c in AllCards().OfType<ClockWidget>().Where(c => c.Info == clock.Info)) c.OptionsChanged();
                break;
            case (WeatherWidget weather, "location"):
                var city = InputDialog.Ask(this, "Weather", "City", weather.Info.City)?.Trim();
                if (string.IsNullOrEmpty(city)) return;
                weather.Info.City = city;
                weather.Info.Latitude = weather.Info.Longitude = 0;
                _ = LocateWeatherAsync(weather.Info);
                break;
            case (WeatherWidget weather, "units"):
                weather.Info.UseCelsius = !weather.Info.UseCelsius;
                _ = UpdateWeatherAsync(weather, force: true);
                break;
            case (WeatherWidget weather, "refresh"):
                _ = UpdateWeatherAsync(weather, force: true);
                break;
            case (TodoWidget todo, "clear"):
                foreach (var done in todo.Items.Where(i => i.Done).ToList()) todo.Remove(done);
                break;
            case (DiskWidget disk, "refresh"):
                disk.Refresh();
                break;
            case (MixerWidget, "settings"):
                Process.Start(new ProcessStartInfo("ms-settings:apps-volume") { UseShellExecute = true })?.Dispose();
                break;
            case (CalendarWidget cal, "today"):
                cal.GoToToday();
                break;
            case (CalendarWidget cal, "prev"):
                cal.Shift(-1);
                return;
            case (CalendarWidget cal, "next"):
                cal.Shift(1);
                return;
            case (TimerWidget t, "start"):
                t.StartPause();
                return;
            case (TimerWidget t, "reset"):
                t.Reset();
                return;
            case (TimerWidget t, _) when action.StartsWith("min:") && int.TryParse(action[4..], out var minutes):
                t.SetMinutes(minutes);
                break;
            case (TimerWidget t, "custom"):
                var text = InputDialog.Ask(this, "Timer", "Minutes", (t.Info.TimerSeconds / 60).ToString())?.Trim();
                if (double.TryParse(text, out var m) && m > 0 && m <= 24 * 60)
                {
                    t.Info.TimerSeconds = (int)Math.Round(m * 60);
                    t.Reset();
                }
                break;
            case (ClipboardWidget, "clear"):
                clipHistory.Clear();
                return;
            case (ClipboardWidget, _) when action.StartsWith("copy:") && int.TryParse(action[5..], out var index):
                if (index >= 0 && index < clipHistory.Count)
                {
                    var item = clipHistory[index];
                    try { Clipboard.SetText(item.Text); ShowToast("Copied."); } catch { ShowToast("Couldn't copy, the clipboard is busy."); }
                }
                return;
            case (SitesWidget sites, _) when action.StartsWith("open:"):
                OpenSite(sites.Info, action[5..]);
                return;
            case (SitesWidget sites, _) when action.StartsWith("browser:"):
                sites.Info.Browser = action[8..];
                sitesCache.Remove(sites.Info.Id);
                _ = UpdateSitesAsync(sites);
                break;
            case (SitesWidget sites, "refresh"):
                _ = UpdateSitesAsync(sites);
                return;
            case (SitesWidget sites, _) when action.StartsWith("pin:"):
                if (sitesCache.GetValueOrDefault(sites.Info.Id).Sites?.FirstOrDefault(t => t.Url == action[4..]) is { } site)
                    AddWebsiteEntry(site.Url, site.Name, DefaultGroup());
                return;
            case (CustomWidget custom, "reload"):
                foreach (var v in CustomWidgetView.For(custom.Info)) v.Reload();
                return;
            case (CustomWidget custom, "devtools"):
                foreach (var v in CustomWidgetView.For(custom.Info)) { v.DevTools(); break; }
                return;
            case (CustomWidget custom, "folder"):
                CustomWidgetLibrary.OpenFolder(custom.Info.CustomId);
                return;
            case (DiscordWidget, "connect"):
                if (discord.IsSetUp) _ = discord.ConnectAsync(interactive: true); else SetUpDiscord();
                return;
            case (DiscordWidget, "setup"):
                SetUpDiscord();
                return;
            case (DiscordWidget, "forget"):
                discord.Forget();
                break;
            case (DiscordWidget, "mute"):
                _ = discord.ToggleMuteAsync();
                return;
            case (DiscordWidget, "deafen"):
                _ = discord.ToggleDeafenAsync();
                return;
            case (DiscordWidget, "open"):
                discord.OpenCall();
                return;
            case (DiscordWidget, "leave"):
                _ = discord.LeaveAsync();
                return;
            case (SteamWidget steam, "connect"):
                ConnectSteam(steam.Info);
                break;
            case (SteamWidget steam, "refresh"):
                _ = UpdateSteamAsync(steam);
                return;
            case (SteamWidget steam, "disconnect"):
                steam.Info.SteamId = steam.Info.SteamKey = "";
                steamCache.Remove(steam.Info.Id);
                foreach (var s in AllCards().OfType<SteamWidget>().Where(s => s.Info == steam.Info)) s.Show(new());
                break;
        }
        Save();
    }

    // ----- clipboard history (kept in memory only, never saved)

    readonly ObservableCollection<ClipItem> clipHistory = new();
    bool clipboardWatching;
    const int WM_CLIPBOARDUPDATE = 0x031D;
    [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    void StartClipboardWatch()
    {
        if (clipboardWatching || !data.Widgets.Any(w => w.Type == "clipboard")) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        clipboardWatching = AddClipboardFormatListener(hwnd);
    }

    void StopClipboardWatchIfUnused()
    {
        if (!clipboardWatching || data.Widgets.Any(w => w.Type == "clipboard")) return;
        RemoveClipboardFormatListener(new WindowInteropHelper(this).Handle);
        clipboardWatching = false;
        clipHistory.Clear();
    }

    void ClipboardChanged()
    {
        string text;
        try
        {
            if (!Clipboard.ContainsText()) return;
            text = Clipboard.GetText();
        }
        catch { return; } // another program has the clipboard open
        if (string.IsNullOrWhiteSpace(text) || text.Length > 100_000) return;
        var existing = clipHistory.FirstOrDefault(c => c.Text == text);
        if (existing != null) clipHistory.Remove(existing);
        clipHistory.Insert(0, new ClipItem { Text = text });
        while (clipHistory.Count > 15) clipHistory.RemoveAt(clipHistory.Count - 1);
    }

    // ----- most visited sites

    readonly Dictionary<string, (List<SiteTile> Sites, string Browser)> sitesCache = new();

    public IReadOnlyList<BrowserInfo> InstalledBrowsers => Browsers.Installed();

    async Task UpdateSitesAsync(SitesWidget widget)
    {
        var info = widget.Info;
        var browser = Browsers.Find(info.Browser) ?? Browsers.Default();
        if (browser == null) { widget.Show(new(), "", "No web browser found."); return; }
        List<SiteVisit> visits;
        try { visits = await Task.Run(() => Browsers.MostVisited(browser, 12)); }
        catch (Exception ex)
        {
            Log.Warn($"Reading {browser.Name} history: {ex.Message}");
            foreach (var w in AllCards().OfType<SitesWidget>().Where(w => w.Info == info))
                w.Show(null, browser.Name, $"Couldn't read {browser.Name}'s history right now.");
            return;
        }

        var tiles = visits.Select(v => new SiteTile { Name = v.Name, Url = v.Url, Host = v.Host }).ToList();
        sitesCache[info.Id] = (tiles, browser.Name);
        foreach (var w in AllCards().OfType<SitesWidget>().Where(w => w.Info == info)) w.Show(tiles, browser.Name);

        // Icons arrive one by one (downloaded once, then kept in the Launcher folder).
        foreach (var t in tiles)
            if (await Browsers.SiteIconAsync(t.Host) is { } file) t.Icon = IconHelper.GetImage(file);
    }

    void OpenSite(WidgetInfo info, string url)
    {
        if ((Browsers.Find(info.Browser) ?? Browsers.Default()) is { } b)
        {
            try { Process.Start(Browsers.StartInfo(b, url, ""))?.Dispose(); return; }
            catch (Exception ex) { Log.Error("Open site", ex); }
        }
        OpenUrl(url);
    }

    // ----- custom widgets (HTML pages in the Widgets folder)

    void InitCustomWidgets()
    {
        CustomWidgetLibrary.Load();
        CustomWidgetView.Save = Save;
        CustomWidgetView.Open = target =>
        {
            if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                OpenUrl(target);
            else
                try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
                catch (Exception ex) { ShowToast($"Couldn't open {target}: {ex.Message}"); }
        };
        // Saving a widget's files reloads it on the board straight away.
        CustomWidgetLibrary.FilesChanged += ids =>
        {
            foreach (var c in AllCards().OfType<CustomWidget>()) c.DefinitionChanged();
            CustomWidgetView.ReloadChanged(ids);
        };
    }

    // ----- Discord call

    readonly DiscordVoice discord;

    /// <summary>Asks for the ID and secret of the user's own app from Discord's developer portal, then connects.</summary>
    void SetUpDiscord()
    {
        ShowToast("Make a free app at discord.com/developers, then copy its Client ID and Client Secret from the OAuth2 page.",
            "Open portal", () => OpenUrl("https://discord.com/developers/applications"));
        var s = data.Settings;
        var id = InputDialog.Ask(this, "Discord", "Client ID (Developer Portal → your app → OAuth2)", s.DiscordClientId)?.Trim();
        if (string.IsNullOrEmpty(id)) return;
        var secret = InputDialog.Ask(this, "Discord", "Client Secret (same page; click Reset Secret if it's hidden)", s.DiscordClientSecret)?.Trim();
        if (string.IsNullOrEmpty(secret)) return;
        if (id != s.DiscordClientId) { s.DiscordAccessToken = s.DiscordRefreshToken = ""; }
        s.DiscordClientId = id;
        s.DiscordClientSecret = secret;
        Save();
        discord.Disconnect();
        _ = discord.ConnectAsync(interactive: true);
    }

    // ----- Steam friends

    readonly Dictionary<string, List<SteamFriend>?> steamCache = new();

    void ConnectSteam(WidgetInfo info)
    {
        ShowToast("You need your Steam profile link and a free Web API key.", "Get a key", () =>
            Process.Start(new ProcessStartInfo("https://steamcommunity.com/dev/apikey") { UseShellExecute = true })?.Dispose());
        var key = InputDialog.Ask(this, "Steam friends", "Steam Web API key (from steamcommunity.com/dev/apikey)", info.SteamKey)?.Trim();
        if (string.IsNullOrEmpty(key)) return;
        var profile = InputDialog.Ask(this, "Steam friends", "Your Steam profile link or Steam ID", info.SteamId)?.Trim();
        if (string.IsNullOrEmpty(profile)) return;
        _ = ConnectSteamAsync(info, profile, key);
    }

    async Task ConnectSteamAsync(WidgetInfo info, string profile, string key)
    {
        try
        {
            var id = await SteamService.ResolveIdAsync(profile, key);
            if (id == null) { ShowToast("Couldn't find that Steam profile."); return; }
            info.SteamId = id;
            info.SteamKey = key;
            Save();
            foreach (var s in AllCards().OfType<SteamWidget>().Where(s => s.Info == info)) await UpdateSteamAsync(s);
        }
        catch (Exception ex)
        {
            Log.Error("Steam connect", ex);
            ShowToast("Couldn't reach Steam. Check the API key and try again.");
        }
    }

    async Task UpdateSteamAsync(SteamWidget widget)
    {
        var info = widget.Info;
        if (!widget.IsConnected) { widget.Show(new()); return; }
        List<SteamFriend>? list = null;
        var error = "";
        try { list = await SteamService.OnlineFriendsAsync(info.SteamId, info.SteamKey); }
        catch (System.Net.Http.HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            error = "Steam didn't accept the key, or your friends list is private.";
        }
        catch (Exception ex)
        {
            Log.Warn("Steam refresh: " + ex.Message);
            error = "Couldn't reach Steam.";
        }
        if (list != null) steamCache[info.Id] = list;
        foreach (var s in AllCards().OfType<SteamWidget>().Where(s => s.Info == info)) s.Show(list ?? steamCache.GetValueOrDefault(info.Id), error);
    }

    async Task LocateWeatherAsync(WidgetInfo info)
    {
        try
        {
            var found = await WeatherService.FindCityAsync(info.City);
            if (found is not { } f) { ShowToast($"Couldn't find “{info.City}”. Right-click the weather widget to try another city."); return; }
            info.City = f.Name;
            info.Latitude = f.Lat;
            info.Longitude = f.Lon;
            Save();
        }
        catch { ShowToast("Couldn't reach the weather service."); return; }
        foreach (var w in AllCards().OfType<WeatherWidget>().Where(w => w.Info == info)) await UpdateWeatherAsync(w, force: true);
    }

    async Task UpdateWeatherAsync(WeatherWidget widget, bool force = false)
    {
        var info = widget.Info;
        if (info.Latitude == 0 && info.Longitude == 0)
        {
            if (info.City.Length > 0 && !force) await LocateWeatherAsync(info);
            else widget.Show(null);
            return;
        }
        if (!force && DateTime.Now - widget.LastUpdate < TimeSpan.FromMinutes(15) && weatherCache.TryGetValue(info.Id, out var cached))
        {
            widget.Show(cached);
            return;
        }
        var result = await WeatherService.GetAsync(info.Latitude, info.Longitude, info.UseCelsius);
        weatherCache[info.Id] = result;
        foreach (var w in AllCards().OfType<WeatherWidget>().Where(w => w.Info == info))
        {
            w.LastUpdate = DateTime.Now;
            w.Show(result);
        }
    }

    // ----- second-screen display

    static Forms.Screen[] Screens() => Forms.Screen.AllScreens;

    Forms.Screen? DisplayScreen()
    {
        var screens = Screens();
        return screens.FirstOrDefault(s => s.DeviceName == data.Settings.DisplayScreen)
            ?? screens.FirstOrDefault(s => !s.Primary)
            ?? (screens.Length > 0 ? screens[0] : null);
    }

    void OpenDisplay()
    {
        CloseDisplayWindow();
        if (DisplayScreen() is not { } screen) return;
        data.Settings.DisplayScreen = screen.DeviceName;
        display = new DisplayWindow(screen);
        display.Surface.Host = this;
        display.Surface.IsDisplay = true;
        display.Surface.Zoom = Math.Clamp(data.Settings.DisplayZoom, DashboardSurface.MinZoom, DashboardSurface.MaxZoom);
        display.Surface.ZoomChanged += z => { data.Settings.DisplayZoom = z; Save(); };
        display.Show();
        RebuildBoards();
    }

    void CloseDisplayWindow()
    {
        if (display == null) return;
        var d = display;
        display = null;
        d.Close();
    }

    public void CloseDisplay()
    {
        data.Settings.DisplayEnabled = false;
        CloseDisplayWindow();
        Save();
        if (current?.Kind == NavKind.Settings) LoadSettingsPage();
    }

    void ApplyDisplaySetting()
    {
        if (data.Settings.DisplayEnabled) OpenDisplay();
        else CloseDisplayWindow();
    }

    // ---------------------------------------------------------------- Dragging programs (list view and sidebar)

    const string AppFormat = DashboardSurface.AppFormat;
    Point dragStart;
    AppEntry? dragCandidate;

    void Tile_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        dragStart = e.GetPosition(this);
        dragCandidate = (sender as FrameworkElement)?.DataContext as AppEntry;
    }

    void Tile_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (dragCandidate is not AppEntry app || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - dragStart.X) < 8 && Math.Abs(p.Y - dragStart.Y) < 8) return;
        dragCandidate = null;
        DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(AppFormat, app.Id.ToString()), DragDropEffects.Move);
    }

    void Window_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => dragCandidate = null;

    AppEntry? DraggedApp(DragEventArgs e) => e.Data.GetData(AppFormat) is string id ? FindApp(id) : null;

    void CategoryItem_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(AppFormat)) return;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    void CategoryItem_Drop(object sender, DragEventArgs e)
    {
        if (DraggedApp(e) is not { } app || (sender as FrameworkElement)?.DataContext is not NavItem item) return;
        e.Handled = true;
        MoveToGroup(app, item.Name);
    }

    // ---------------------------------------------------------------- Adding

    /// <summary>Opens the picker: installed apps, games and running programs (or browse for a file).</summary>
    void Add_Click(object sender, RoutedEventArgs e) => OpenAddPrograms("installed");

    void OpenAddPrograms(string startTab)
    {
        var group = current?.Kind == NavKind.Category ? current.Name : "";
        var dlg = new AddProgramsWindow(apps, data.Categories, group, startTab) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        var target = dlg.GroupName.Length > 0 ? dlg.GroupName : DefaultGroup();
        if (target.Length > 0 && !data.Categories.Contains(target, StringComparer.OrdinalIgnoreCase))
        {
            data.Categories.Add(target);
            RebuildCategories();
        }

        int added = 0;
        string lastName = "";
        foreach (var c in dlg.Selected)
        {
            if (apps.Any(c.Matches)) continue;
            lastName = c.Name;
            var entry = new AppEntry { Name = c.Name, Path = c.Path, Arguments = c.Arguments, IconPath = c.IconPath, Category = target };
            entry.RefreshState();
            apps.Add(entry);
            added++;
            if (Browsers.IsWebAddress(entry.Path)) _ = FetchSiteIconAsync(entry); // bookmarks
        }

        if (dlg.BrowsedFiles.Length > 0)
        {
            if (added > 0) { Save(); Refresh(); }
            AddPaths(dlg.BrowsedFiles, target);
            return;
        }
        if (added == 0) return;
        Save();
        Refresh();
        ShowToast(added == 1 ? $"Added {lastName}." : $"Added {added} programs.");
    }

    /// <summary>Adds anything sent from File Explorer's "Add to Launcher" menu.</summary>
    public void AddQueuedPaths()
    {
        var queued = ExplorerMenu.TakeQueued();
        // Pages sent by the browser's "Add to Launcher" button arrive as launcher://add?url=…&title=…
        var links = queued.Select(Browsers.ParseAddLink).Where(l => l != null).Select(l => l!.Value).ToList();
        var paths = queued.Where(q => Browsers.ParseAddLink(q) == null && !q.StartsWith(Browsers.Protocol + ":", StringComparison.OrdinalIgnoreCase))
                          .Where(AppEntry.TargetExists).ToArray();
        if (paths.Length == 0 && links.Count == 0) return;
        ShowFromTray();
        foreach (var (url, title) in links) AddWebsiteEntry(url.ToString(), title, DefaultGroup());
        if (paths.Length > 0) AddPaths(paths);
    }

    /// <summary>Ctrl+V: adds copied files and folders, or a copied web address.</summary>
    bool PasteToAdd()
    {
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList().Cast<string>().ToArray();
                if (files.Length == 0) return false;
                AddPaths(files);
                return true;
            }
            if (!Clipboard.ContainsText()) return false;
            var text = Clipboard.GetText().Trim().Trim('"');
            if (text.Length == 0 || text.Contains('\n')) return false;
            if (File.Exists(text) || Directory.Exists(text)) { AddPaths(new[] { text }); return true; }
            if (text.Contains(' ') || WebsiteDialog.Parse(text) is not { } uri) return false;

            AddWebsiteEntry(uri.ToString(), WebsiteDialog.NameFor(uri), DefaultGroup());
            return true;
        }
        catch { return false; }
    }

    /// <summary>Adds files and folders. group: null = the default ("Recently Added"), "" = no group.</summary>
    List<AppEntry> AddPaths(IEnumerable<string> paths, string? group = null, bool quiet = false)
    {
        var added = new List<AppEntry>();
        foreach (var p in paths)
        {
            if (apps.Any(a => a.Path.Equals(p, StringComparison.OrdinalIgnoreCase))) continue;

            var entry = new AppEntry { Name = DisplayNameFor(p), Path = p, Category = group ?? DefaultGroup() };
            if (current?.Kind == NavKind.Favorites) entry.IsFavorite = true;
            entry.RefreshState();
            apps.Add(entry);
            added.Add(entry);
        }
        if (quiet) return added;

        if (added.Count == 0) { ShowToast("Already in EDASH."); return added; }
        Save();
        Refresh();
        ShowToast(added.Count == 1 ? $"Added {added[0].Name}." : $"Added {added.Count} programs.");
        return added;
    }

    static string DisplayNameFor(string path)
    {
        if (Directory.Exists(path))
        {
            var name = new DirectoryInfo(path).Name;
            return string.IsNullOrEmpty(name) ? path : name;
        }
        return System.IO.Path.GetFileNameWithoutExtension(path);
    }

    // ---------------------------------------------------------------- Drag and drop

    void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            DropText.Text = current?.Kind == NavKind.Category ? $"Drop to add to “{current.Name}”" : "Drop to add";
            DropOverlay.Visibility = Visibility.Visible;
        }
        else e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>
    /// Keeps the "Drop to add" overlay honest. Parts of the window (the board, groups, the sidebar) handle their
    /// own drops, so the window's own Drop never ran and the overlay stayed stuck on screen.
    /// </summary>
    void InitDropOverlay()
    {
        // Every drag step starts hidden; Window_DragOver shows it again only where the window itself takes the drop.
        PreviewDragOver += (_, _) => DropOverlay.Visibility = Visibility.Collapsed;
        PreviewDragEnter += (_, _) => DropOverlay.Visibility = Visibility.Collapsed;
        // Wherever the drop lands, it's over.
        PreviewDrop += (_, _) => DropOverlay.Visibility = Visibility.Collapsed;
        AddHandler(DragLeaveEvent, new DragEventHandler(Window_DragLeave), handledEventsToo: true);
        // Mouse movement means no drag is going on any more (during a drag only drag events arrive).
        PreviewMouseMove += (_, _) => { if (DropOverlay.Visibility == Visibility.Visible) DropOverlay.Visibility = Visibility.Collapsed; };
        Deactivated += (_, _) => DropOverlay.Visibility = Visibility.Collapsed;
    }

    void Window_DragLeave(object sender, DragEventArgs e)
    {
        // DragLeave also fires when moving between child elements; only hide when really leaving.
        var p = e.GetPosition(this);
        if (p.X > 0 && p.Y > 0 && p.X < ActualWidth && p.Y < ActualHeight) return;
        DropOverlay.Visibility = Visibility.Collapsed;
    }

    void Window_Drop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddPaths(files);
    }

    // ---------------------------------------------------------------- Tiles

    static AppEntry? EntryOf(object sender) => (sender as FrameworkElement)?.DataContext as AppEntry;

    void Tile_Click(object sender, RoutedEventArgs e) { if (EntryOf(sender) is { } a) Launch(a); }
    void Open_Click(object sender, RoutedEventArgs e) { if (EntryOf(sender) is { } a) Launch(a); }
    void NewWindow_Click(object sender, RoutedEventArgs e) { if (EntryOf(sender) is { } a) Launch(a, newCopy: true); }
    void RunAdmin_Click(object sender, RoutedEventArgs e) { if (EntryOf(sender) is { } a) Launch(a, forceAdmin: true); }

    void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } a) return;
        a.IsFavorite = !a.IsFavorite;
        Save();
        Refresh();
    }

    void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } a) return;
        var dlg = new EditAppWindow(a, data.Categories) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        var oldShortcut = (a.ShortcutModifiers, a.ShortcutKey);
        dlg.ApplyTo(a);
        a.RefreshState();
        if (a.Category.Length > 0 && !data.Categories.Contains(a.Category, StringComparer.OrdinalIgnoreCase))
            data.Categories.Add(a.Category);
        RebuildCategories();
        Save();
        if (oldShortcut != (a.ShortcutModifiers, a.ShortcutKey)) RefreshAppShortcuts(a.HasShortcut ? a : null);
    }

    void Location_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } a) return;
        if (!File.Exists(a.Path) && !Directory.Exists(a.Path))
        {
            ShowToast($"Can't find {a.Path}");
            return;
        }
        Process.Start("explorer.exe", $"/select,\"{a.Path}\"")?.Dispose();
    }

    void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } a) return;
        var index = apps.IndexOf(a);
        apps.Remove(a);
        Save();
        Refresh();
        if (a.HasShortcut) RegisterAppShortcuts();
        ShowToast($"Removed {a.Name}.", "Undo", () =>
        {
            apps.Insert(Math.Min(index, apps.Count), a);
            Save();
            Refresh();
            if (a.HasShortcut) RegisterAppShortcuts();
        });
    }

    void Launch(AppEntry a, bool forceAdmin = false, bool newCopy = false)
    {
        // Ignore a second click that lands right after the first (double-clicking a tile).
        if (a.LastLaunched is { } last && (DateTime.Now - last).TotalSeconds < 1.5) return;
        // Already open? Switch to it instead of starting another copy (hold Shift for a new one).
        newCopy |= Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (a.IsRunning && !newCopy && !forceAdmin && running.SwitchTo(a))
        {
            if (data.Settings.HideAfterLaunch) HideToTray();
            return;
        }
        try
        {
            var psi = new ProcessStartInfo(a.Path) { UseShellExecute = true, Arguments = a.Arguments };
            // A website set to open in a particular browser, or in a private or app window.
            if (Browsers.IsWebAddress(a.Path) && (a.Browser.Length > 0 || a.BrowserMode.Length > 0)
                && (Browsers.Find(a.Browser) ?? Browsers.Default()) is { } browser)
            {
                Process.Start(Browsers.StartInfo(browser, a.Path, a.BrowserMode))?.Dispose();
                a.LaunchCount++;
                a.LastLaunched = DateTime.Now;
                Save();
                Refresh();
                if (data.Settings.HideAfterLaunch) HideToTray();
                return;
            }

            var workDir = a.WorkingDirectory;
            if (string.IsNullOrWhiteSpace(workDir) && a.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                workDir = System.IO.Path.GetDirectoryName(a.Path);
            if (!string.IsNullOrWhiteSpace(workDir) && Directory.Exists(workDir))
                psi.WorkingDirectory = workDir;

            if (forceAdmin || a.RunAsAdmin) psi.Verb = "runas";

            Process.Start(psi)?.Dispose();

            a.LaunchCount++;
            a.LastLaunched = DateTime.Now;
            Save();
            Refresh();
            if (data.Settings.HideAfterLaunch) HideToTray();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // The user said no to the administrator prompt.
        }
        catch (Exception ex)
        {
            Log.Error($"Launch {a.Path}", ex);
            ShowToast($"Couldn't open {a.Name}: {ex.Message}");
        }
    }

    // ----- running programs

    readonly RunningTracker running = new();
    bool runningBusy;

    async Task RefreshRunningAsync()
    {
        if (runningBusy) return;
        runningBusy = true;
        try { await running.RefreshAsync(apps.ToList()); }
        catch (Exception ex) { Log.Warn("Running check: " + ex.Message); }
        finally { runningBusy = false; }
    }

    // ----- quick search

    QuickSearchWindow? quickSearch;

    void ToggleQuickSearch()
    {
        if (quickSearch?.IsVisible == true) { quickSearch.Hide(); return; }
        quickSearch ??= new QuickSearchWindow(() => apps.Where(a => !a.IsMissing).ToList(),
            (a, newCopy) => Launch(a, newCopy: newCopy), ShowFromTray, OpenUrl, () => data.Settings.SearchEngine);
        _ = RefreshRunningAsync();
        quickSearch.Open();
    }

    // ----- keyboard shortcuts for single programs

    const int ShortcutIdBase = 0x6000;
    readonly Dictionary<int, AppEntry> shortcutIds = new();

    /// <summary>Registers every program's own shortcut. Returns the names whose keys another program already uses.</summary>
    List<string> RegisterAppShortcuts()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var failed = new List<string>();
        if (hwnd == IntPtr.Zero) return failed;
        foreach (var id in shortcutIds.Keys) UnregisterHotKey(hwnd, id);
        shortcutIds.Clear();
        var next = ShortcutIdBase;
        foreach (var a in apps.Where(a => a.HasShortcut))
        {
            // Same keys as the Launcher's own hotkey: that one wins.
            if (data.Settings.HotkeyEnabled && a.ShortcutModifiers == data.Settings.HotkeyModifiers && a.ShortcutKey == data.Settings.HotkeyKey)
            { failed.Add(a.Name); continue; }
            if (RegisterHotKey(hwnd, next, a.ShortcutModifiers | Hotkey.NoRepeat, a.ShortcutKey)) shortcutIds[next++] = a;
            else failed.Add(a.Name);
        }
        return failed;
    }

    void RefreshAppShortcuts(AppEntry? changed = null)
    {
        var failed = RegisterAppShortcuts();
        if (changed != null && failed.Contains(changed.Name))
            ShowToast($"{changed.ShortcutText} is already used by another program, so it won't open {changed.Name}.");
    }

    // ---------------------------------------------------------------- Search and keyboard

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (current?.Kind == NavKind.Settings && SearchBox.Text.Length > 0) NavList.SelectedIndex = 0;
        else Refresh();
    }

    void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (view.Cast<AppEntry>().FirstOrDefault() is { } first) Launch(first);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            // Esc clears the search; pressed again it tucks the Launcher away.
            if (SearchBox.Text.Length > 0) SearchBox.Clear();
            else HideToTray();
            e.Handled = true;
        }
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.F) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.V && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase) e.Handled = PasteToAdd();
        else if (e.Key == Key.N) { Add_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key is Key.D0 or Key.NumPad0 && Board.IsVisible) { Board.Zoom = 1; e.Handled = true; }
    }

    // Start typing anywhere to search.
    void Window_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox || string.IsNullOrWhiteSpace(e.Text) || char.IsControl(e.Text[0])) return;
        SearchBox.Focus();
        SearchBox.Text += e.Text;
        SearchBox.CaretIndex = SearchBox.Text.Length;
        e.Handled = true;
    }

    // ---------------------------------------------------------------- Toolbar

    void Sort_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string mode }) return;
        sortMode = mode;
        data.Settings.SortMode = mode;
        if (!ready) return;
        Refresh();
        Save();
    }

    void Size_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string size }) return;
        ApplyTileSize(size);
        if (ready) Save();
    }

    // ---------------------------------------------------------------- Toast

    public void ShowToast(string message, string? actionText = null, Action? action = null)
    {
        ToastText.Text = message;
        toastAction = action;
        ToastAction.Content = actionText ?? "";
        ToastAction.Visibility = action != null ? Visibility.Visible : Visibility.Collapsed;
        Toast.Visibility = Visibility.Visible;
        toastTimer.Stop();
        toastTimer.Start();
    }

    void HideToast()
    {
        toastTimer.Stop();
        toastAction = null;
        Toast.Visibility = Visibility.Collapsed;
    }

    void ToastAction_Click(object sender, RoutedEventArgs e)
    {
        var action = toastAction;
        HideToast();
        action?.Invoke();
    }

    // ---------------------------------------------------------------- Saving

    /// <summary>Set after restoring a backup, so the restored file isn't overwritten on the way out.</summary>
    bool saveBlocked;

    public void Save()
    {
        if (saveBlocked) return;
        data.Apps = apps.ToList();
        try { Storage.Save(data); }
        catch (Exception ex) { ShowToast("Couldn't save: " + ex.Message); }
    }

    // ---------------------------------------------------------------- Sidebar (auto-hide)

    const double SidebarWidth = 236;
    bool sidebarPinned;
    bool sidebarShown;
    int sidebarAwayTicks;

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out POINT point);

    void ApplySidebarPinned(bool pinned)
    {
        sidebarPinned = pinned;
        data.Settings.SidebarPinned = pinned;
        sidebarTimer.Stop();
        SidebarShift.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
        SidebarShift.X = pinned ? 0 : -SidebarWidth;
        sidebarShown = pinned;
        Sidebar.Effect = null;

        MainArea.Margin = new Thickness(pinned ? SidebarWidth : 0, 0, 0, 0);
        MenuButton.Visibility = pinned ? Visibility.Collapsed : Visibility.Visible;
        EdgeZone.Visibility = pinned ? Visibility.Collapsed : Visibility.Visible;
        SearchBox.Margin = new Thickness(pinned ? 24 : 58, 10, 0, 0);
        PinButton.Content = pinned ? "" : "";
        PinButton.ToolTip = pinned ? "Auto-hide the sidebar" : "Keep the sidebar open";
        AutoHideSwitch.IsChecked = !pinned;
    }

    void ShowSidebar()
    {
        if (sidebarPinned || sidebarShown) return;
        sidebarShown = true;
        sidebarAwayTicks = 0;
        Sidebar.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 30, ShadowDepth = 0, Opacity = 0.6 };
        AnimateSidebar(0, 150);
        sidebarTimer.Start();
    }

    void HideSidebar()
    {
        if (sidebarPinned || !sidebarShown) return;
        sidebarShown = false;
        sidebarTimer.Stop();
        AnimateSidebar(-SidebarWidth, 130);
    }

    void AnimateSidebar(double to, int ms)
    {
        var anim = new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new System.Windows.Media.Animation.CubicEase
            {
                EasingMode = to == 0 ? System.Windows.Media.Animation.EasingMode.EaseOut : System.Windows.Media.Animation.EasingMode.EaseIn
            }
        };
        anim.Completed += (_, _) => { if (!sidebarShown && !sidebarPinned) Sidebar.Effect = null; };
        SidebarShift.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, anim);
    }

    // Checks a few times a second whether the mouse has left the sidebar.
    void SidebarTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsVisible || WindowState == WindowState.Minimized) { HideSidebar(); return; }
        if (openMenus > 0 || OwnedWindows.Count > 0) return;

        if (CursorIsOver(Sidebar) || CursorIsOver(EdgeZone) || CursorIsOver(MenuButton))
        {
            sidebarAwayTicks = 0;
            return;
        }
        if (++sidebarAwayTicks >= 2) HideSidebar(); // about a tenth of a second of grace
    }

    static bool CursorIsOver(FrameworkElement element)
    {
        if (!element.IsVisible || PresentationSource.FromVisual(element) == null || !GetCursorPos(out var p)) return false;
        var topLeft = element.PointToScreen(new Point(0, 0));
        var bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
        return p.X >= topLeft.X && p.X <= bottomRight.X && p.Y >= topLeft.Y && p.Y <= bottomRight.Y;
    }

    void Reveal_MouseEnter(object sender, MouseEventArgs e) => ShowSidebar();
    void MenuButton_Click(object sender, RoutedEventArgs e) => ShowSidebar();

    void Pin_Click(object sender, RoutedEventArgs e)
    {
        ApplySidebarPinned(!sidebarPinned);
        Save();
    }

    // Keep the sidebar out while one of its right-click menus is open. This counts menus that really opened:
    // a right-click on a part of the sidebar with no menu used to leave it stuck open for good.
    static int openMenus;

    static MainWindow()
    {
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
            new RoutedEventHandler((_, _) => openMenus++));
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.ClosedEvent,
            new RoutedEventHandler((_, _) => openMenus = Math.Max(0, openMenus - 1)));
    }

    // ---------------------------------------------------------------- Tray, hotkey and visibility

    const int HotkeyId = 0x4C41;
    const int WM_HOTKEY = 0x0312;

    [DllImport("user32.dll")]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    bool exiting;
    bool hotkeyRegistered;

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            if (data.Settings.HotkeyOpens == "Search") ToggleQuickSearch();
            else ToggleVisibility();
            handled = true;
        }
        else if (msg == WM_HOTKEY && shortcutIds.TryGetValue(wParam.ToInt32(), out var shortcutApp))
        {
            Launch(shortcutApp);
            handled = true;
        }
        else if (msg == WM_CLIPBOARDUPDATE)
        {
            ClipboardChanged();
        }
        else if (msg == WM_GETMINMAXINFO)
        {
            // Maximize to the monitor's work area so the taskbar stays visible.
            var monitor = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
            {
                var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                mmi.ptMaxPosition.X = info.rcWork.Left - info.rcMonitor.Left;
                mmi.ptMaxPosition.Y = info.rcWork.Top - info.rcMonitor.Top;
                mmi.ptMaxSize.X = info.rcWork.Right - info.rcWork.Left;
                mmi.ptMaxSize.Y = info.rcWork.Bottom - info.rcWork.Top;
                // With an auto-hiding taskbar the work area is the whole screen; leave a 2px strip
                // so Windows doesn't treat us as full-screen and the taskbar can still slide up.
                if (info.rcWork.Bottom == info.rcMonitor.Bottom) mmi.ptMaxSize.Y -= 2;
                Marshal.StructureToPtr(mmi, lParam, true);
            }
        }
        return IntPtr.Zero;
    }

    const int WM_GETMINMAXINFO = 0x0024;

    [StructLayout(LayoutKind.Sequential)] struct POINTI { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECTI { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct MINMAXINFO { public POINTI ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }
    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO { public int cbSize; public RECTI rcMonitor, rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    /// <summary>Brings the window to the front with the search box ready.</summary>
    public void ShowFromTray()
    {
        _ = RefreshRunningAsync();
        // Check for a new version each time EDASH is opened (at most every 10 minutes).
        if (updates.IsInstalled && DateTime.Now - updates.LastChecked > TimeSpan.FromMinutes(10)) _ = updates.CheckAsync(manual: false);
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        // Nudge Windows into putting us in front of whatever is focused.
        Topmost = true;
        Topmost = false;
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>Shows the window, or hides it if it's already in front.</summary>
    public void ToggleVisibility()
    {
        if (IsVisible && IsActive && WindowState != WindowState.Minimized) HideToTray();
        else ShowFromTray();
    }

    void HideToTray()
    {
        HideSidebar();
        Hide();
        Save(); // keeps where the window was
        // A downloaded update installs while the window is out of the way.
        if (updates.UpdateReady) { Dispatcher.InvokeAsync(() => ApplyUpdate(hidden: true), DispatcherPriority.ApplicationIdle); return; }
        if (!data.Settings.TrayHintShown)
        {
            data.Settings.TrayHintShown = true;
            Save();
            tray?.ShowHint("EDASH is still running",
                hotkeyRegistered ? $"Press {HotkeyText} or click the tray icon to open it." : "Click the tray icon to open it.");
        }
    }

    public string HotkeyText => Hotkey.Format(data.Settings.HotkeyModifiers, data.Settings.HotkeyKey);

    void RegisterCurrentHotkey()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (hotkeyRegistered) UnregisterHotKey(hwnd, HotkeyId);
        hotkeyRegistered = false;
        if (!data.Settings.HotkeyEnabled) { tray?.SetTooltip("EDASH"); return; }
        hotkeyRegistered = RegisterHotKey(hwnd, HotkeyId, data.Settings.HotkeyModifiers | Hotkey.NoRepeat, data.Settings.HotkeyKey);
        tray?.SetTooltip(hotkeyRegistered ? $"EDASH ({HotkeyText})" : "EDASH");
    }

    /// <summary>Lets you record a different global hotkey.</summary>
    public void ChangeHotkey()
    {
        ShowFromTray();
        var hwnd = new WindowInteropHelper(this).Handle;
        // Release the current one so it can be pressed in the dialog.
        if (hotkeyRegistered) { UnregisterHotKey(hwnd, HotkeyId); hotkeyRegistered = false; }

        var oldMods = data.Settings.HotkeyModifiers;
        var oldKey = data.Settings.HotkeyKey;
        var dlg = new HotkeyDialog(oldMods, oldKey) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            data.Settings.HotkeyModifiers = dlg.Modifiers;
            data.Settings.HotkeyKey = dlg.VirtualKey;
            data.Settings.HotkeyEnabled = true;
        }
        RegisterCurrentHotkey();

        if (!hotkeyRegistered && (oldMods != data.Settings.HotkeyModifiers || oldKey != data.Settings.HotkeyKey))
        {
            var taken = HotkeyText;
            data.Settings.HotkeyModifiers = oldMods;
            data.Settings.HotkeyKey = oldKey;
            RegisterCurrentHotkey();
            ShowToast($"{taken} is already used by another program, so the hotkey wasn't changed.");
        }
        else if (hotkeyRegistered) ShowToast($"Hotkey: {HotkeyText}");
        Save();
    }

    public IEnumerable<AppEntry> FavoriteEntries() =>
        apps.Where(a => a.IsFavorite).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase);

    public void LaunchEntry(AppEntry entry) => Launch(entry);

    /// <summary>Really quits (the close button only hides to the tray).</summary>
    public void ExitApp()
    {
        exiting = true;
        // Installs a downloaded update once we've quit. If we're restarting, the updater does the restart.
        if (updates.ApplyAfterExit(restart: App.RestartAfterExit)) App.RestartAfterExit = false;
        Log.Info($"Exiting (restart: {App.RestartAfterExit})");
        CloseDisplayWindow();
        Close();
        System.Windows.Application.Current.Shutdown();
    }

    // ---------------------------------------------------------------- Settings page

    bool loadingSettings;

    public bool StartHiddenAtLogin => data.Settings.StartHidden;

    /// <summary>Starts without showing the window (used when Windows starts the Launcher).</summary>
    public void StartInTray() => new WindowInteropHelper(this).EnsureHandle();

    void LoadSettingsPage()
    {
        loadingSettings = true;
        var s = data.Settings;

        var startup = StartupManager.IsEnabled;
        StartupSwitch.IsChecked = startup;
        StartupDesc.Text = startup && !StartupManager.PointsAtThisCopy
            ? $"Windows starts {StartupManager.RegisteredPath}. Turn this off and on again to use this copy instead."
            : "Open EDASH automatically when you sign in.";
        StartHiddenSwitch.IsChecked = s.StartHidden;
        StartHiddenSwitch.IsEnabled = startup;
        CloseToTraySwitch.IsChecked = s.CloseToTray;
        HideAfterLaunchSwitch.IsChecked = s.HideAfterLaunch;
        AutoHideSwitch.IsChecked = !sidebarPinned;
        ExplorerMenuSwitch.IsChecked = s.ExplorerMenu;
        LockSwitch.IsChecked = s.LockLayout;
        DisplaySwitch.IsChecked = s.DisplayEnabled;
        FillDisplayChoices();
        FillOpenOnChoices();

        HotkeySwitch.IsChecked = s.HotkeyEnabled;
        HotkeyLabel.Text = HotkeyText;
        HotkeyDesc.Text = !s.HotkeyEnabled ? "The hotkey is off."
            : hotkeyRegistered ? "Press these keys together from any app."
            : "Another program is already using these keys. Choose different ones.";
        (s.HotkeyOpens == "Search" ? HotkeyOpensSearch : HotkeyOpensWindow).IsChecked = true;

        AutoBackupSwitch.IsChecked = s.AutoBackup;
        foreach (var pill in EnginePills.Children.OfType<RadioButton>()) pill.IsChecked = (pill.Tag as string) == s.SearchEngine;
        BrowserButtonSwitch.IsChecked = s.BrowserButton;
        BrowserButtonSteps.Visibility = s.BrowserButton ? Visibility.Visible : Visibility.Collapsed;
        var browsers = Browsers.Installed();
        BrowsersFoundText.Text = browsers.Count == 0 ? "No browsers found."
            : $"Add bookmarked sites as tiles. Found: {string.Join(", ", browsers.Select(b => b.Name))}.";
        BackupDesc.Text = $"Keeps the last 20 copies in {Backup.Folder}. With OneDrive they follow you to a new PC.";
        LastBackupText.Text = s.LastBackup is { } lb ? $"Last backup: {lb:g}" : "No backups yet.";

        DataPathText.Text = Storage.Folder;
        VersionText.Text = $"EDASH {updates.Version}  ·  .NET {Environment.Version.ToString(2)}";
        ShowUpdateStatus();
        loadingSettings = false;
    }

    // ---------------------------------------------------------------- Tutorial

    /// <summary>Walks a new user through the basics the first time the window appears.</summary>
    void InitTutorial()
    {
        if (data.Settings.TutorialShown) return;
        DependencyPropertyChangedEventHandler? handler = null;
        handler = (_, e) =>
        {
            if (e.NewValue is not true || data.Settings.TutorialShown) return;
            IsVisibleChanged -= handler;
            Dispatcher.InvokeAsync(ShowTutorial, DispatcherPriority.ApplicationIdle);
        };
        IsVisibleChanged += handler;
    }

    void ShowTutorial()
    {
        if (!IsVisible) return;
        data.Settings.TutorialShown = true;
        Save();
        var hotkey = data.Settings.HotkeyEnabled && hotkeyRegistered ? HotkeyText : "your hotkey (set it in Settings)";
        new TutorialWindow(hotkey) { Owner = this }.ShowDialog();
    }

    void ShowTutorial_Click(object sender, RoutedEventArgs e) => ShowTutorial();

    // ---------------------------------------------------------------- Updates

    readonly UpdateService updates = new();
    readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(3) };
    bool updateAnnounced;

    void InitUpdates()
    {
        updates.Changed += () =>
        {
            ShowUpdateStatus();
            if (!updates.UpdateReady || updateAnnounced) return;
            updateAnnounced = true;

            // Nobody's looking: install straight away and come back hidden in the tray.
            if (!IsVisible) { ApplyUpdate(hidden: true); return; }
            StartUpdateCountdown();
        };
        if (!updates.IsInstalled) return;

        updateTimer.Tick += (_, _) => _ = updates.CheckAsync(manual: false);
        updateTimer.Start();
        // First check as soon as EDASH has started.
        var first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        first.Tick += (_, _) => { first.Stop(); _ = updates.CheckAsync(manual: false); };
        first.Start();
    }

    DispatcherTimer? updateCountdown;

    /// <summary>Restarts to install the update after a few seconds, unless Not now is clicked
    /// (then it installs the next time the window is hidden).</summary>
    void StartUpdateCountdown()
    {
        updateCountdown?.Stop();
        var seconds = 10;
        void Tell() => ShowToast($"Restarting in {seconds} s to install EDASH {updates.ReadyVersion}…", "Not now", () =>
        {
            updateCountdown?.Stop();
            updateCountdown = null;
            ShowToast("OK. The update installs the next time EDASH is hidden or restarted.");
        });
        Tell();
        updateCountdown = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        updateCountdown.Tick += (_, _) =>
        {
            if (--seconds > 0) { Tell(); return; }
            updateCountdown?.Stop();
            updateCountdown = null;
            HideToast();
            ApplyUpdate(hidden: !IsVisible);
        };
        updateCountdown.Start();
    }

    void ShowUpdateStatus()
    {
        UpdateStatusText.Text = updates.Status;
        CheckUpdatesButton.IsEnabled = updates.IsInstalled && !updates.Busy && !updates.UpdateReady;
        RestartUpdateButton.Visibility = updates.UpdateReady ? Visibility.Visible : Visibility.Collapsed;
    }

    void CheckUpdates_Click(object sender, RoutedEventArgs e) => _ = updates.CheckAsync(manual: true);

    void RestartUpdate_Click(object sender, RoutedEventArgs e) => ApplyUpdate(hidden: false);

    /// <summary>Saves everything, then lets Velopack swap in the new version and restart.</summary>
    void ApplyUpdate(bool hidden)
    {
        if (!updates.UpdateReady) return;
        Save();
        CloseDisplayWindow();
        tray?.Dispose();
        tray = null;
        updates.ApplyAndRestart(hidden);
    }

    void SettingSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox box) return;
        var on = box.IsChecked == true;
        var s = data.Settings;

        if (box == StartupSwitch)
        {
            try
            {
                if (on) StartupManager.Enable(); else StartupManager.Disable();
                ShowToast(on ? "EDASH will start with Windows." : "EDASH won't start with Windows.");
            }
            catch (Exception ex) { ShowToast("Couldn't change start-up: " + ex.Message); }
        }
        else if (box == StartHiddenSwitch) s.StartHidden = on;
        else if (box == CloseToTraySwitch) s.CloseToTray = on;
        else if (box == HideAfterLaunchSwitch) s.HideAfterLaunch = on;
        else if (box == AutoHideSwitch) ApplySidebarPinned(!on);
        else if (box == ExplorerMenuSwitch)
        {
            s.ExplorerMenu = on;
            if (on) ExplorerMenu.Register(); else ExplorerMenu.Unregister();
        }
        else if (box == HotkeySwitch) { s.HotkeyEnabled = on; RegisterCurrentHotkey(); }
        else if (box == AutoBackupSwitch) { s.AutoBackup = on; if (on) AutoBackup(); }
        else if (box == BrowserButtonSwitch)
        {
            s.BrowserButton = on;
            if (on) Browsers.RegisterProtocol(); else Browsers.UnregisterProtocol();
        }
        else if (box == LockSwitch) { if (on != s.LockLayout) ToggleLock(); }
        else if (box == DisplaySwitch) { s.DisplayEnabled = on; ApplyDisplaySetting(); }

        Save();
        LoadSettingsPage();
    }

    // ----- where the window opens

    /// <summary>Puts the window on the chosen monitor, or back where it was left. Runs before it's first shown.</summary>
    void PlaceWindow()
    {
        var s = data.Settings;
        var screens = Screens();
        if (screens.Length == 0) return;
        var spot = new Point((s.WindowLeft ?? 0) + 40, (s.WindowTop ?? 0) + 20); // a point on the title bar
        var haveSpot = s.WindowLeft.HasValue && s.WindowTop.HasValue;

        var pinned = s.OpenOn.Length > 0 ? screens.FirstOrDefault(x => x.DeviceName == s.OpenOn) : null;
        if (pinned != null)
        {
            if (haveSpot && WorkArea(pinned).Contains(spot)) { Left = s.WindowLeft!.Value; Top = s.WindowTop!.Value; }
            else CenterOn(pinned);
        }
        else if (haveSpot && screens.Any(x => WorkArea(x).Contains(spot))) { Left = s.WindowLeft!.Value; Top = s.WindowTop!.Value; }
        else CenterOn(screens.FirstOrDefault(x => x.Primary) ?? screens[0]);
    }

    /// <summary>A monitor's usable area in the units WPF positions windows in.</summary>
    Rect WorkArea(Forms.Screen screen)
    {
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var r = screen.WorkingArea;
        return new Rect(r.Left / dpi.DpiScaleX, r.Top / dpi.DpiScaleY, r.Width / dpi.DpiScaleX, r.Height / dpi.DpiScaleY);
    }

    void CenterOn(Forms.Screen screen)
    {
        var area = WorkArea(screen);
        if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + (area.Height - Height) / 2;
    }

    void RememberPlacement()
    {
        if (WindowState == WindowState.Minimized || !IsVisible) return;
        data.Settings.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState != WindowState.Normal) return;
        data.Settings.WindowLeft = Left;
        data.Settings.WindowTop = Top;
    }

    void FillOpenOnChoices()
    {
        OpenOnPills.Children.Clear();
        var screens = Screens();
        var current = screens.Any(x => x.DeviceName == data.Settings.OpenOn) ? data.Settings.OpenOn : "";

        void Add(string label, string device, Forms.Screen? screen)
        {
            var pill = new RadioButton
            {
                Style = (Style)FindResource("Pill"), GroupName = "OpenOn", Content = label, IsChecked = device == current
            };
            pill.Checked += (_, _) =>
            {
                if (loadingSettings) return;
                data.Settings.OpenOn = device;
                Save();
                if (screen != null) { CenterOn(screen); RememberPlacement(); Save(); }
            };
            OpenOnPills.Children.Add(new Border { Style = (Style)FindResource("PillGroup"), Margin = new Thickness(0, 0, 6, 6), Child = pill });
        }

        Add("Where I left it", "", null);
        for (int i = 0; i < screens.Length; i++)
        {
            var sc = screens[i];
            Add($"Screen {i + 1}{(sc.Primary ? " (main)" : "")} · {sc.Bounds.Width}×{sc.Bounds.Height}", sc.DeviceName, sc);
        }
    }

    void FillDisplayChoices()
    {
        ScreenPills.Children.Clear();
        var screens = Screens();
        var chosen = DisplayScreen();
        for (int i = 0; i < screens.Length; i++)
        {
            var sc = screens[i];
            var pill = new RadioButton
            {
                Style = (Style)FindResource("Pill"), GroupName = "DisplayScreen", Margin = new Thickness(0, 0, 6, 6),
                Content = $"Screen {i + 1}{(sc.Primary ? " (main)" : "")} · {sc.Bounds.Width}×{sc.Bounds.Height}",
                IsChecked = sc.DeviceName == chosen?.DeviceName
            };
            var device = sc.DeviceName;
            pill.Checked += (_, _) =>
            {
                if (loadingSettings) return;
                data.Settings.DisplayScreen = device;
                Save();
                if (display != null) OpenDisplay();
            };
            ScreenPills.Children.Add(new Border { Style = (Style)FindResource("PillGroup"), Margin = new Thickness(0, 0, 6, 6), Child = pill });
        }

        DisplayPagePills.Children.Clear();
        foreach (var page in data.Pages)
        {
            var id = page.Id;
            var pill = new RadioButton
            {
                Style = (Style)FindResource("Pill"), GroupName = "DisplayPage", Content = page.Name,
                IsChecked = PageOrHome(data.Settings.DisplayPage) == id
            };
            pill.Checked += (_, _) =>
            {
                if (loadingSettings) return;
                data.Settings.DisplayPage = id;
                Save();
                RebuildBoards();
            };
            DisplayPagePills.Children.Add(new Border { Style = (Style)FindResource("PillGroup"), Margin = new Thickness(0, 0, 6, 6), Child = pill });
        }
    }

    void ChangeHotkey_Click(object sender, RoutedEventArgs e)
    {
        ChangeHotkey();
        LoadSettingsPage();
    }

    void Accent_Checked(object sender, RoutedEventArgs e)
    {
        if (loadingCustomize || sender is not RadioButton { Tag: string hex }) return;
        SetAccent(hex);
    }

    void AccentHexBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ApplyCustomAccent();
        e.Handled = true;
    }

    void AccentHexBox_LostFocus(object sender, RoutedEventArgs e) => ApplyCustomAccent();

    void ApplyCustomAccent()
    {
        if (loadingCustomize) return;
        var text = AccentHexBox.Text.Trim();
        if (string.Equals(text, data.Settings.Accent, StringComparison.OrdinalIgnoreCase)) return;
        if (!ThemeManager.TryParse(text, out var color))
        {
            ShowToast("Type a color like #22C55E.");
            AccentHexBox.Text = data.Settings.Accent;
            return;
        }
        SetAccent($"#{color.R:X2}{color.G:X2}{color.B:X2}");
    }

    // ----- accent gradient picker

    readonly DispatcherTimer spectrumTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    System.Windows.Media.Color? pendingAccent;

    void InitAccentSpectrum()
    {
        // While dragging, the colour updates live (a few times a second, so the backdrop doesn't stutter).
        spectrumTimer.Tick += (_, _) =>
        {
            spectrumTimer.Stop();
            if (pendingAccent is not { } c) return;
            data.Settings.Accent = Hex(c);
            ApplyLook();
        };
        AccentSpectrum.ColorChanging += c =>
        {
            pendingAccent = c;
            AccentHexBox.Text = Hex(c);
            if (!spectrumTimer.IsEnabled) spectrumTimer.Start();
        };
        AccentSpectrum.ColorCommitted += c =>
        {
            spectrumTimer.Stop();
            pendingAccent = null;
            SetAccent(Hex(c));
        };
    }

    static string Hex(System.Windows.Media.Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    void SetAccent(string hex)
    {
        data.Settings.Accent = hex;
        ApplyLook();
        Save();
        LoadCustomizePage();
    }

    // ----- look: theme, accent and background picture

    void ApplyLook()
    {
        var s = data.Settings;
        ThemeManager.Apply(s);
        CustomWidgetView.ThemeChanged();
        if (s.BackgroundStyle == "Transparent")
        {
            // A dark tint over whatever shows through. Never fully clear: Windows lets clicks fall through
            // completely transparent pixels of a see-through window.
            var alpha = (byte)Math.Clamp(s.ClearTint * 255 / 100, 2, 255);
            var tint = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, 0, 0, 0));
            tint.Freeze();
            System.Windows.Application.Current.Resources["BgBrush"] = tint;
        }
        else if (s.BackgroundStyle == "Picture" && s.BackgroundImage.Length > 0
                 && BackgroundPicture.Make(s.BackgroundImage, s.BackgroundDim) is { } picture)
            System.Windows.Application.Current.Resources["BgBrush"] = picture;
        UpdateBackdrop();
    }

    // ----- Clear theme: see-through window

    /// <summary>Started as a layered (fully see-through) window; fixed for the life of the window.</summary>
    readonly bool seeThroughWindow;

    [StructLayout(LayoutKind.Sequential)]
    struct Margins { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [StructLayout(LayoutKind.Sequential)]
    struct AccentPolicy { public int State, Flags, Color, Animation; }
    [StructLayout(LayoutKind.Sequential)]
    struct CompositionData { public int Attribute; public IntPtr Data; public int Size; }
    [DllImport("user32.dll")] static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref CompositionData data);

    /// <summary>
    /// Frosted Clear theme: Windows draws a blurred copy of what's behind the window (acrylic on Windows 11,
    /// blur-behind on Windows 10) and the app paints on top of it. Every other theme turns it back off.
    /// </summary>
    void UpdateBackdrop()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || HwndSource.FromHwnd(hwnd) is not { CompositionTarget: { } target }) return;
        if (seeThroughWindow)
        {
            // See-through draws its own transparency. Remove any backdrop another app (like Mica For Everyone,
            // which adds Mica or blur to every window) has put behind it, or it shows as black or blurred.
            int noBackdrop = 1;
            DwmSetWindowAttribute(hwnd, 38, ref noBackdrop, sizeof(int));
            SetBlurBehind(hwnd, false);
            var noFrame = new Margins();
            DwmExtendFrameIntoClientArea(hwnd, ref noFrame);
            return;
        }
        var frosted = data.Settings.BackgroundStyle == "Transparent" && data.Settings.ClearBlur;
        var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(this);

        if (frosted)
        {
            target.BackgroundColor = System.Windows.Media.Colors.Transparent;
            if (chrome != null) chrome.GlassFrameThickness = new Thickness(-1);
            var all = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref all);
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)); // dark acrylic
            int acrylic = 3;                                        // DWMSBT_TRANSIENTWINDOW
            if (DwmSetWindowAttribute(hwnd, 38, ref acrylic, sizeof(int)) != 0) SetBlurBehind(hwnd, true); // Windows 10
        }
        else
        {
            int none = 1;
            DwmSetWindowAttribute(hwnd, 38, ref none, sizeof(int));
            SetBlurBehind(hwnd, false);
            if (chrome != null) chrome.GlassFrameThickness = new Thickness(0);
            var zero = new Margins();
            DwmExtendFrameIntoClientArea(hwnd, ref zero);
            target.BackgroundColor = System.Windows.SystemColors.WindowColor;
        }
    }

    DispatcherTimer? backdropTimer;
    int backdropPasses;

    /// <summary>Re-applies the backdrop a few times over the next couple of seconds (other apps restyle with a delay).</summary>
    void ReassertBackdropSoon()
    {
        if (data.Settings.BackgroundStyle != "Transparent" && !seeThroughWindow) return;
        backdropPasses = 0;
        backdropTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) =>
        {
            UpdateBackdrop();
            if (++backdropPasses >= 5) backdropTimer!.Stop();
        }, Dispatcher);
        backdropTimer.Start();
    }

    static void SetBlurBehind(IntPtr hwnd, bool on)
    {
        var policy = new AccentPolicy { State = on ? 3 : 0 }; // ACCENT_ENABLE_BLURBEHIND / DISABLED
        var size = Marshal.SizeOf(policy);
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(policy, ptr, false);
            var composition = new CompositionData { Attribute = 19, Data = ptr, Size = size }; // WCA_ACCENT_POLICY
            SetWindowCompositionAttribute(hwnd, ref composition);
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }


    static int NearestDim(int dim) => new[] { 0, 25, 45, 65 }.OrderBy(d => Math.Abs(d - dim)).First();

    void ChooseBackground_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose a background picture",
            Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp|All files|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var full = System.IO.Path.GetFullPath(dlg.FileName);
            if (!string.Equals(full, data.Settings.BackgroundImage, StringComparison.OrdinalIgnoreCase))
                data.Settings.BackgroundImage = BackgroundPicture.Import(full);
            if (BackgroundPicture.Make(data.Settings.BackgroundImage, data.Settings.BackgroundDim) == null)
            {
                BackgroundPicture.Remove();
                data.Settings.BackgroundImage = "";
                ShowToast("Couldn't open that picture. Try a JPG or PNG.");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Background picture", ex);
            ShowToast("Couldn't use that picture: " + ex.Message);
        }
        if (data.Settings.BackgroundImage.Length > 0) data.Settings.BackgroundStyle = "Picture";
        ApplyLook();
        Save();
        LoadCustomizePage();
    }

    void RemoveBackground_Click(object sender, RoutedEventArgs e)
    {
        BackgroundPicture.Remove();
        data.Settings.BackgroundImage = "";
        if (data.Settings.BackgroundStyle == "Picture") data.Settings.BackgroundStyle = "Color";
        ApplyLook();
        Save();
        LoadCustomizePage();
    }


    void HotkeyOpens_Checked(object sender, RoutedEventArgs e)
    {
        if (loadingSettings || sender is not RadioButton { Tag: string mode }) return;
        data.Settings.HotkeyOpens = mode;
        Save();
    }

    // ----- browser

    void Engine_Checked(object sender, RoutedEventArgs e)
    {
        if (loadingSettings || sender is not RadioButton { Tag: string engine }) return;
        data.Settings.SearchEngine = engine;
        Save();
    }

    void ImportBookmarks_Click(object sender, RoutedEventArgs e) => OpenAddPrograms("bookmarks");

    void CopyBookmarklet_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(Browsers.Bookmarklet);
            ShowToast("Copied. Now paste it as a new bookmark in your browser.");
        }
        catch { ShowToast("Couldn't copy, the clipboard is busy. Try again."); }
    }

    // ----- backups and problem reports

    /// <summary>Backs up once a day (called at start-up and when the setting is turned on).</summary>
    void AutoBackup()
    {
        var s = data.Settings;
        if (!s.AutoBackup || (s.LastBackup is { } last && DateTime.Now - last < TimeSpan.FromHours(24))) return;
        if (apps.Count == 0) return; // nothing worth keeping yet
        try
        {
            s.LastBackup = DateTime.Now;
            Save();
            Backup.Create();
        }
        catch (Exception ex) { Log.Error("Automatic backup", ex); }
    }

    void BackupNow_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            data.Settings.LastBackup = DateTime.Now;
            Save();
            var file = Backup.Create();
            LoadSettingsPage();
            ShowToast("Backup saved.", "Show", () => Process.Start("explorer.exe", $"/select,\"{file}\"")?.Dispose());
        }
        catch (Exception ex)
        {
            Log.Error("Backup", ex);
            ShowToast("Couldn't save a backup: " + ex.Message);
        }
    }

    void OpenBackups_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Backup.Folder);
        Process.Start(new ProcessStartInfo(Backup.Folder) { UseShellExecute = true })?.Dispose();
    }

    void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Backup.Folder);
        var dlg = new OpenFileDialog
        {
            Title = "Choose a backup to restore",
            InitialDirectory = Backup.Folder,
            Filter = "EDASH backups|*.json"
        };
        if (dlg.ShowDialog(this) != true) return;
        if (!Backup.IsValid(dlg.FileName)) { ShowToast("That file isn't an EDASH backup."); return; }

        var answer = MessageBox.Show(this,
            "Replace your current programs, groups, board and settings with this backup?\n\n" +
            "Your current setup is backed up first, so you can go back. EDASH will restart.",
            "Restore backup", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK) return;

        try
        {
            Save();
            Backup.Restore(dlg.FileName);
        }
        catch (Exception ex)
        {
            Log.Error("Restore", ex);
            ShowToast("Couldn't restore that backup: " + ex.Message);
            return;
        }
        // Restart into the restored setup without saving the old one over it.
        saveBlocked = true;
        App.RestartAfterExit = true;
        ExitApp();
    }

    void ReportProblem_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var s = data.Settings;
            var summary = string.Join(Environment.NewLine, new[]
            {
                $"Programs: {apps.Count} ({apps.Count(a => a.IsMissing)} missing, {apps.Count(a => a.HasShortcut)} with shortcuts)",
                $"Groups: {data.Categories.Count}  Pages: {data.Pages.Count}",
                $"Widgets: {string.Join(", ", data.Widgets.GroupBy(w => w.Type).Select(g => $"{g.Key} x{g.Count()}"))}",
                $"Look: {s.ColorScheme}, background {s.BackgroundStyle}{(s.BackgroundStyle == "Transparent" ? (s.ClearBlur ? " (frosted" : " (see-through") + $", darken {s.ClearTint}%)" : "")}, cards {s.CardStyle} r{s.CardCorners} see-through {s.CardSeeThrough}% glow {s.CardGlow}, icons {s.IconStyle} {s.TileSize} labels {s.IconLabels}, accent {s.Accent}",
                $"Hotkey: {(s.HotkeyEnabled ? HotkeyText : "off")} ({(hotkeyRegistered ? "working" : "not registered")}), opens {s.HotkeyOpens}",
                $"Second screen: {(s.DisplayEnabled ? "on" : "off")}  Locked: {s.LockLayout}  Start with Windows: {StartupManager.IsEnabled}",
                $"Installed: {updates.IsInstalled}  Update status: {updates.Status}"
            });
            var file = Log.WriteReport(summary);
            Process.Start("explorer.exe", $"/select,\"{file}\"")?.Dispose();
            ShowToast("Report saved to your desktop.");
        }
        catch (Exception ex)
        {
            ShowToast("Couldn't write the report: " + ex.Message);
        }
    }

    // ----- timer widget

    void TimerFinished(TimerWidget timer)
    {
        System.Media.SystemSounds.Exclamation.Play();
        var minutes = timer.Info.TimerSeconds / 60.0;
        var text = minutes >= 1 && minutes == Math.Floor(minutes) ? $"Your {minutes:0}-minute timer is done." : "Your timer is done.";
        if (IsVisible && IsActive) ShowToast(text, "Again", () => { foreach (var t in AllCards().OfType<TimerWidget>().Where(t => t.Info == timer.Info)) t.StartPause(); });
        else tray?.ShowHint("Time's up", text);
    }

    void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Storage.Folder);
        Process.Start(new ProcessStartInfo(Storage.Folder) { UseShellExecute = true })?.Dispose();
    }

    void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        var saved = apps.Select(a => (a, a.LaunchCount, a.LastLaunched)).ToList();
        foreach (var a in apps) { a.LaunchCount = 0; a.LastLaunched = null; }
        Save();
        Refresh();
        ShowToast("Launch history cleared.", "Undo", () =>
        {
            foreach (var (a, count, last) in saved) { a.LaunchCount = count; a.LastLaunched = last; }
            Save();
            Refresh();
        });
    }

    // ---------------------------------------------------------------- Window chrome

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    void Window_SourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        PlaceWindow();

        // Rounded corners on Windows 11 (ignored on Windows 10).
        int round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
        // Apps that restyle every window (Mica For Everyone and the like) act when a window appears or is focused,
        // so put our own backdrop back just after they do.
        Activated += (_, _) => ReassertBackdropSoon();
        IsVisibleChanged += (_, _) => { if (IsVisible) ReassertBackdropSoon(); };
        ReassertBackdropSoon();
        UpdateBackdrop(); // Clear theme (frosted)

        // Global hotkey (Alt+Shift+Space unless changed) shows or hides the Launcher from anywhere.
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        RegisterCurrentHotkey();
        StartClipboardWatch();
        var taken = RegisterAppShortcuts();
        if (taken.Count > 0)
            Dispatcher.InvokeAsync(() => ShowToast(taken.Count == 1
                ? $"The shortcut for {taken[0]} is already used by another program."
                : $"{taken.Count} program shortcuts are already used by other programs."), DispatcherPriority.ApplicationIdle);
        if (!hotkeyRegistered && data.Settings.HotkeyEnabled)
            Dispatcher.InvokeAsync(() => ShowToast(
                $"{HotkeyText} is already used by another program. Right-click the tray icon and choose Change hotkey."),
                DispatcherPriority.ApplicationIdle);
    }

    void Window_StateChanged(object? sender, EventArgs e)
    {
        var max = WindowState == WindowState.Maximized;
        RememberPlacement();
        MaxButton.Content = max ? "" : "";
        RootBorder.Margin = new Thickness(0);
        RootBorder.BorderThickness = max ? new Thickness(0) : new Thickness(1);
    }

    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void Close_Click(object sender, RoutedEventArgs e)
    {
        if (data.Settings.CloseToTray) HideToTray();
        else ExitApp();
    }

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (bounds.Width > 0 && bounds.Height > 0)
        {
            data.Settings.Width = bounds.Width;
            data.Settings.Height = bounds.Height;
        }
        Save();

        // Alt+F4 and the taskbar's Close button hide to the tray too; Exit in the tray menu really quits.
        if (!exiting)
        {
            e.Cancel = true;
            Dispatcher.InvokeAsync(() => { if (data.Settings.CloseToTray) HideToTray(); else ExitApp(); });
            return;
        }

        if (hotkeyRegistered) UnregisterHotKey(new WindowInteropHelper(this).Handle, HotkeyId);
        tray?.Dispose();
        tray = null;
    }
}
