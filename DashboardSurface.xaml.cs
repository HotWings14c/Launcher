using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Launcher;

/// <summary>What the dashboard asks the app to do. The main window implements it.</summary>
public interface IDashboardHost
{
    bool LayoutLocked { get; }
    IReadOnlyList<PageInfo> Pages { get; }
    MediaService Media { get; }
    IReadOnlyList<BrowserInfo> InstalledBrowsers { get; }
    AppEntry? FindApp(string id);

    void Launch(AppEntry app, bool admin = false, bool newCopy = false);
    void ToggleFavorite(AppEntry app);
    void EditApp(AppEntry app);
    void OpenLocation(AppEntry app);
    void RemoveApp(AppEntry app);

    void OpenGroup(GroupIsland island);
    void OpenAll(GroupIsland island);
    void EditGroup(GroupIsland island);
    void DeleteGroup(GroupIsland island);
    void MoveToGroup(AppEntry app, string group);
    /// <summary>Adds files to a group; null means the default ("Recently Added"), "" means no group.</summary>
    void AddFiles(string[] files, string? group);
    /// <summary>Puts a program on the board by itself (top-left corner at the given point).</summary>
    void PlaceOnBoard(AppEntry app, Point at, string pageId);
    /// <summary>Adds files dropped on empty board space as single program cards, side by side.</summary>
    void AddFilesAt(string[] files, Point at, double step, string pageId);
    /// <summary>Takes a single program card off the board and back into the list.</summary>
    void UnpinApp(AppEntry app);

    void NewGroup(string pageId);
    void AddProgram();
    void AddWebsite(string group);
    void AddWidget(string type, string pageId);
    void RemoveWidget(WidgetCard widget);
    void WidgetAction(WidgetCard widget, string action);

    void SetCardColor(DashboardCard card, string hex);
    void MoveCardToPage(DashboardCard card, string pageId);
    void NewPageWithCard(DashboardCard card);
    void ToggleLock();

    /// <summary>A card was moved or resized; save and refresh any other screen showing it.</summary>
    void CardLayoutChanged(DashboardCard card);
    /// <summary>Lets the main window react when a carried card hovers or lands on a page tab.</summary>
    void CardMoving(DashboardCard card, Point screenPoint);
    bool CardDropped(DashboardCard card, Point screenPoint);
    void Save();
    void CloseDisplay();
}

public partial class DashboardSurface : UserControl
{
    public const double MinZoom = 0.4, MaxZoom = 2.0;
    const double CardGap = 16;

    double zoom = 1;

    public DashboardSurface()
    {
        InitializeComponent();
        CardsHost.ItemsSource = Cards;
    }

    public IDashboardHost? Host { get; set; }
    public ObservableCollection<DashboardCard> Cards { get; } = new();
    public string PageId { get; set; } = "home";
    /// <summary>True on the second-screen display.</summary>
    public bool IsDisplay { get; set; }

    public event Action<double>? ZoomChanged;

    double Cell => Application.Current.Resources["MiniCell"] is double d ? d : 94;

    // ================================================================= Cards

    public void SetCards(IEnumerable<DashboardCard> cards)
    {
        Cards.Clear();
        foreach (var c in cards)
        {
            c.Recompute(Cell);
            Cards.Add(c);
        }
        PlaceNewCards();
        UpdateCanvasSize();
    }

    public void RecomputeAll()
    {
        foreach (var c in Cards) c.Recompute(Cell);
        UpdateCanvasSize();
    }

    double ViewWidth()
    {
        var w = (Scroller.ViewportWidth > 0 ? Scroller.ViewportWidth : Scroller.ActualWidth - 42) / zoom - 12;
        return w > 200 ? w : 1000;
    }

    /// <summary>Puts cards that have no position yet into the first free spot, reading left to right.</summary>
    void PlaceNewCards()
    {
        var placed = Cards.Where(c => c.X >= 0 && c.Y >= 0).Select(Bounds).ToList();
        foreach (var card in Cards.Where(c => c.X < 0 || c.Y < 0))
        {
            (card.X, card.Y) = FindSpot(card.PixelWidth, card.PixelHeight, placed, ViewWidth());
            placed.Add(Bounds(card));
        }
    }

    static Rect Bounds(DashboardCard c) => new(c.X, c.Y, c.PixelWidth, c.PixelHeight);

    static (double, double) FindSpot(double w, double h, List<Rect> placed, double width)
    {
        const double step = 16;
        for (double y = 0; y < 50000; y += step)
            for (double x = 0; x == 0 || x + w <= width; x += step)
                if (placed.All(p => x >= p.Right + CardGap || x + w + CardGap <= p.X || y >= p.Bottom + CardGap || y + h + CardGap <= p.Y))
                    return (x, y);
        return (0, placed.Count == 0 ? 0 : placed.Max(p => p.Bottom) + CardGap);
    }

    /// <summary>The canvas fits every card plus open space to the right and below, so you can pan into it.</summary>
    void UpdateCanvasSize()
    {
        var width = ViewWidth();
        if (Cards.Count == 0) { CardsHost.Width = width; CardsHost.Height = 200; }
        else
        {
            CardsHost.Width = Math.Max(width, Cards.Max(c => c.X + c.PixelWidth) + Math.Max(300, width * 0.6));
            CardsHost.Height = Cards.Max(c => c.Y + c.PixelHeight) + 240;
        }
    }

    void Scroller_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateCanvasSize();

    // ================================================================= Zoom

    public double Zoom
    {
        get => zoom;
        set => SetZoom(value, null);
    }

    /// <summary>Zooms, keeping the point under the mouse (or the middle of the view) where it is.</summary>
    void SetZoom(double value, Point? anchor)
    {
        value = Math.Round(Math.Clamp(value, MinZoom, MaxZoom), 2);
        if (Math.Abs(value - zoom) < 0.001) return;
        var p = anchor ?? new Point(Scroller.ViewportWidth / 2, Scroller.ViewportHeight / 2);
        double cx = (Scroller.HorizontalOffset + p.X) / zoom, cy = (Scroller.VerticalOffset + p.Y) / zoom;

        zoom = value;
        ZoomTransform.ScaleX = ZoomTransform.ScaleY = value;
        UpdateCanvasSize();
        Scroller.UpdateLayout();
        Scroller.ScrollToHorizontalOffset(cx * zoom - p.X);
        Scroller.ScrollToVerticalOffset(cy * zoom - p.Y);
        ZoomChanged?.Invoke(zoom);
    }

    void Scroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            SetZoom(zoom * (e.Delta > 0 ? 1.1 : 1 / 1.1), e.GetPosition(Scroller));
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Shift)
        {
            Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset - e.Delta);
            e.Handled = true;
        }
    }

    // ================================================================= Helpers

    static T? Context<T>(object sender) where T : class => (sender as FrameworkElement)?.DataContext as T;

    static DependencyObject? ParentOf(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    static bool IsInside<T>(object? source) where T : DependencyObject
    {
        for (var d = source as DependencyObject; d != null; d = ParentOf(d))
            if (d is T) return true;
        return false;
    }

    /// <summary>The card a control inside a widget belongs to.</summary>
    static T? CardOf<T>(object sender) where T : DashboardCard
    {
        for (var d = sender as DependencyObject; d != null; d = ParentOf(d))
            if (d is FrameworkElement { DataContext: T card }) return card;
        return null;
    }

    bool Locked => Host?.LayoutLocked == true;

    // ================================================================= Program tiles

    static AppEntry? EntryOf(object sender) => Context<AppEntry>(sender);

    void Tile_Click(object sender, RoutedEventArgs e) { if (EntryOf(sender) is { } a) Host?.Launch(a); }
    void Open_Click(object sender, RoutedEventArgs e) { if (EntryOf(sender) is { } a) Host?.Launch(a); }
    void NewWindow_Click(object sender, RoutedEventArgs e) { if (EntryOf(sender) is { } a) Host?.Launch(a, newCopy: true); }
    void RunAdmin_Click(object sender, RoutedEventArgs e) { if (EntryOf(sender) is { } a) Host?.Launch(a, true); }
    void Favorite_Click(object sender, RoutedEventArgs e) { if (EntryOf(sender) is { } a) Host?.ToggleFavorite(a); }
    void Edit_Click(object sender, RoutedEventArgs e) { if (EntryOf(sender) is { } a) Host?.EditApp(a); }
    void Location_Click(object sender, RoutedEventArgs e) { if (EntryOf(sender) is { } a) Host?.OpenLocation(a); }
    void Remove_Click(object sender, RoutedEventArgs e) { if (EntryOf(sender) is { } a) Host?.RemoveApp(a); }

    // ================================================================= Islands

    void Island_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && Context<GroupIsland>(sender) is { } island)
        {
            Host?.OpenGroup(island);
            e.Handled = true;
        }
    }

    void IslandOpen_Click(object sender, RoutedEventArgs e) { if (Context<GroupIsland>(sender) is { } i) Host?.OpenGroup(i); }
    void IslandOpenAll_Click(object sender, RoutedEventArgs e) { if (Context<GroupIsland>(sender) is { } i) Host?.OpenAll(i); }
    void MoreTile_Click(object sender, RoutedEventArgs e) { if (Context<MoreTile>(sender) is { } m) Host?.OpenGroup(m.Island); }

    // ================================================================= Widgets

    async void MediaPrev_Click(object sender, RoutedEventArgs e) { if (Host != null) await Host.Media.PreviousAsync(); }
    async void MediaPlay_Click(object sender, RoutedEventArgs e) { if (Host != null) await Host.Media.PlayPauseAsync(); }
    async void MediaNext_Click(object sender, RoutedEventArgs e) { if (Host != null) await Host.Media.NextAsync(); }

    void Notes_LostFocus(object sender, RoutedEventArgs e) => Host?.Save();

    void TodoAdd_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox box || CardOf<TodoWidget>(box) is not { } todo) return;
        var text = box.Text.Trim();
        if (text.Length > 0)
        {
            todo.Add(text);
            box.Clear();
            Host?.Save();
        }
        e.Handled = true;
    }

    void TodoCheck_Click(object sender, RoutedEventArgs e)
    {
        CardOf<TodoWidget>(sender)?.Changed();
        Host?.Save();
    }

    void TodoRemove_Click(object sender, RoutedEventArgs e)
    {
        if (Context<TodoItem>(sender) is { } item && CardOf<TodoWidget>(sender) is { } todo)
        {
            todo.Remove(item);
            Host?.Save();
        }
    }

    /// <summary>Buttons inside widgets carry their action in Tag (e.g. "start", "min:5", "next").</summary>
    void WidgetButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string action } && CardOf<WidgetCard>(sender) is { } widget)
            Host?.WidgetAction(widget, action);
    }

    void SiteOpen_Click(object sender, RoutedEventArgs e)
    {
        if (Context<SiteTile>(sender) is { } site && CardOf<SitesWidget>(sender) is { } widget)
            Host?.WidgetAction(widget, "open:" + site.Url);
    }

    void ClipCopy_Click(object sender, RoutedEventArgs e)
    {
        if (Context<ClipItem>(sender) is { } item && CardOf<ClipboardWidget>(sender) is { } clip)
            Host?.WidgetAction(clip, "copy:" + clip.History.IndexOf(item));
    }

    void MixerMute_Click(object sender, RoutedEventArgs e)
    {
        if (Context<MixerRow>(sender) is { } row) row.Muted = !row.Muted;
    }

    // ================================================================= Right-click menus (built when they open)

    static MenuItem Item(string header, string glyph, Action click, bool bold = false, bool danger = false)
    {
        var item = new MenuItem { Header = header, Tag = glyph };
        if (bold) item.FontWeight = FontWeights.SemiBold;
        if (danger) item.SetResourceReference(ForegroundProperty, "DangerBrush");
        item.Click += (_, _) => click();
        return item;
    }

    static MenuItem SubMenu(string header, string glyph) => new() { Header = header, Tag = glyph };

    static Separator Separator() => new() { Style = (Style)Application.Current.FindResource("MenuSeparator") };

    void AddWidgetItems(ItemsControl menu)
    {
        var widgets = SubMenu("Add widget", "");
        foreach (var (type, name, glyph) in new[]
        {
            ("clock", "Clock", ""), ("weather", "Weather", ""), ("media", "Media controls", ""),
            ("hardware", "Hardware monitor", ""), ("network", "Network speed", ""), ("disk", "Disk space", ""),
            ("mixer", "Volume mixer", ""), ("notes", "Notes", ""), ("todo", "To-do list", ""),
            ("calendar", "Calendar", "\uE787"), ("timer", "Timer", "\uE916"), ("clipboard", "Clipboard history", "\uE77F"),
            ("steam", "Steam friends", "\uE7FC"), ("discord", "Discord call", "\uE767"), ("sites", "Most visited sites", "\uE774")
        })
            widgets.Items.Add(Item(name, glyph, () => Host?.AddWidget(type, PageId)));
        menu.Items.Add(widgets);
    }

    void AddColorItems(ItemsControl menu, DashboardCard card)
    {
        var colors = SubMenu("Color", "");
        colors.Items.Add(Item("Default", "", () => Host?.SetCardColor(card, "")));
        foreach (var (name, hex) in ThemeManager.Accents)
        {
            var swatch = new System.Windows.Shapes.Ellipse
            {
                Width = 12, Height = 12, Margin = new Thickness(0, 0, 8, 0),
                Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex))
            };
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(swatch);
            header.Children.Add(new TextBlock { Text = name });
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => Host?.SetCardColor(card, hex);
            colors.Items.Add(item);
        }
        menu.Items.Add(colors);
    }

    void AddPageItems(ItemsControl menu, DashboardCard card)
    {
        if (Host == null) return;
        var pages = SubMenu("Move to page", "");
        foreach (var page in Host.Pages.Where(p => p.Id != card.Layout.Page))
            pages.Items.Add(Item(page.Name, "", () => Host.MoveCardToPage(card, page.Id)));
        pages.Items.Add(Item("New page…", "", () => Host.NewPageWithCard(card)));
        menu.Items.Add(pages);
    }

    void AddLayoutItems(ItemsControl menu)
    {
        menu.Items.Add(Item(Locked ? "Unlock layout" : "Lock layout", Locked ? "" : "", () => Host?.ToggleLock()));
        if (Math.Abs(zoom - 1) > 0.01) menu.Items.Add(Item("Reset zoom (100%)", "", () => Zoom = 1));
    }

    void Card_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: ContextMenu menu } el || el.DataContext is not DashboardCard card) return;
        // Program tiles inside an island have their own menu.
        for (var d = e.OriginalSource as DependencyObject; d != null && d != el; d = ParentOf(d))
            if (d is FrameworkElement { DataContext: AppEntry or TodoItem or MixerRow }) return;

        menu.Items.Clear();
        switch (card)
        {
            case GroupIsland { IsUngrouped: true } island:
                menu.Items.Add(Item("Show as a list", "", () => Host?.OpenGroup(island), bold: true));
                menu.Items.Add(Item("Add program…", "", () => Host?.AddProgram()));
                menu.Items.Add(Item("Add website…", "", () => Host?.AddWebsite("")));
                break;
            case GroupIsland island:
                menu.Items.Add(Item("Open group", "", () => Host?.OpenGroup(island), bold: true));
                menu.Items.Add(Item("Open all programs", "", () => Host?.OpenAll(island)));
                menu.Items.Add(Item("Edit group…", "", () => Host?.EditGroup(island)));
                menu.Items.Add(Item("Add website here…", "", () => Host?.AddWebsite(island.Name)));
                break;
            case AppCard single:
                menu.Items.Add(Item(single.App.IsRunning ? "Switch to it" : "Open", "\uE8A7", () => Host?.Launch(single.App), bold: true));
                if (single.App.IsRunning)
                    menu.Items.Add(Item("Open a new window", "\uE8A7", () => Host?.Launch(single.App, newCopy: true)));
                menu.Items.Add(Item("Run as administrator", "\uE7EF", () => Host?.Launch(single.App, true)));
                menu.Items.Add(Item(single.App.IsFavorite ? "Remove from favorites" : "Add to favorites", "\uE734",
                    () => Host?.ToggleFavorite(single.App)));
                menu.Items.Add(Item("Edit…", "\uE70F", () => Host?.EditApp(single.App)));
                menu.Items.Add(Item("Open file location", "\uE838", () => Host?.OpenLocation(single.App)));
                menu.Items.Add(Item("Take off the board", "\uE8FD", () => Host?.UnpinApp(single.App)));
                break;
            case ClockWidget clock:
                menu.Items.Add(Item(clock.SecondsMenuText, "", () => Host?.WidgetAction(clock, "seconds")));
                menu.Items.Add(Item(clock.HourMenuText, "", () => Host?.WidgetAction(clock, "24h")));
                break;
            case WeatherWidget weather:
                menu.Items.Add(Item("Change location…", "", () => Host?.WidgetAction(weather, "location"), bold: true));
                menu.Items.Add(Item(weather.UnitMenuText, "", () => Host?.WidgetAction(weather, "units")));
                menu.Items.Add(Item("Refresh", "", () => Host?.WidgetAction(weather, "refresh")));
                break;
            case TodoWidget todo:
                menu.Items.Add(Item("Clear completed", "", () => Host?.WidgetAction(todo, "clear")));
                break;
            case DiskWidget disk:
                menu.Items.Add(Item("Refresh", "", () => Host?.WidgetAction(disk, "refresh")));
                break;
            case MixerWidget mixer:
                menu.Items.Add(Item("Windows sound settings", "", () => Host?.WidgetAction(mixer, "settings")));
                break;
            case CalendarWidget cal:
                menu.Items.Add(Item("Go to today", "\uE8D1", () => Host?.WidgetAction(cal, "today")));
                break;
            case TimerWidget timer:
                menu.Items.Add(Item(timer.StartText, "\uE768", () => Host?.WidgetAction(timer, "start"), bold: true));
                menu.Items.Add(Item("Reset", "\uE72C", () => Host?.WidgetAction(timer, "reset")));
                menu.Items.Add(Item("Set minutes…", "\uE916", () => Host?.WidgetAction(timer, "custom")));
                break;
            case ClipboardWidget clip:
                menu.Items.Add(Item("Clear history", "\uE74D", () => Host?.WidgetAction(clip, "clear")));
                break;
            case SitesWidget sites:
                if (Host != null)
                {
                    var fromMenu = SubMenu("Show sites from", "\uE774");
                    var chosenBrowser = sites.Info.Browser;
                    fromMenu.Items.Add(Item((chosenBrowser.Length == 0 ? "✓ " : "") + "Default browser", "", () => Host?.WidgetAction(sites, "browser:")));
                    foreach (var br in Host.InstalledBrowsers)
                    {
                        var browserKey = br.Key;
                        fromMenu.Items.Add(Item((browserKey == chosenBrowser ? "✓ " : "") + br.Name, "", () => Host?.WidgetAction(sites, "browser:" + browserKey)));
                    }
                    menu.Items.Add(fromMenu);
                }
                if (sites.Sites.Count > 0)
                {
                    var pinMenu = SubMenu("Add a site as a tile", "\uE718");
                    foreach (var topSite in sites.Sites)
                    {
                        var siteUrl = topSite.Url;
                        pinMenu.Items.Add(Item(topSite.Name, "", () => Host?.WidgetAction(sites, "pin:" + siteUrl)));
                    }
                    menu.Items.Add(pinMenu);
                }
                menu.Items.Add(Item("Refresh", "\uE72C", () => Host?.WidgetAction(sites, "refresh")));
                break;
            case SteamWidget steam:
                if (steam.IsConnected)
                {
                    menu.Items.Add(Item("Refresh", "\uE72C", () => Host?.WidgetAction(steam, "refresh")));
                    menu.Items.Add(Item("Change Steam account…", "\uE77B", () => Host?.WidgetAction(steam, "connect")));
                    menu.Items.Add(Item("Disconnect", "\uE8D8", () => Host?.WidgetAction(steam, "disconnect")));
                }
                else menu.Items.Add(Item("Connect Steam account…", "\uE77B", () => Host?.WidgetAction(steam, "connect"), bold: true));
                break;
            case DiscordWidget discord:
                if (discord.ButtonText == "Set up")
                    menu.Items.Add(Item("Set up Discord…", "\uE713", () => Host?.WidgetAction(discord, "setup"), bold: true));
                else
                {
                    menu.Items.Add(Item("Reconnect", "\uE72C", () => Host?.WidgetAction(discord, "connect")));
                    menu.Items.Add(Item("Change Discord app…", "\uE713", () => Host?.WidgetAction(discord, "setup")));
                    menu.Items.Add(Item("Disconnect Discord", "\uE8D8", () => Host?.WidgetAction(discord, "forget")));
                }
                break;
        }
        if (menu.Items.Count > 0) menu.Items.Add(Separator());

        if (card is WidgetCard or AppCard) AddColorItems(menu, card);
        AddPageItems(menu, card);
        AddLayoutItems(menu);

        if (card is GroupIsland { IsGroup: true } g)
        {
            menu.Items.Add(Separator());
            menu.Items.Add(Item("Delete group", "", () => Host?.DeleteGroup(g), danger: true));
        }
        else if (card is WidgetCard w)
        {
            menu.Items.Add(Separator());
            menu.Items.Add(Item("Remove widget", "", () => Host?.RemoveWidget(w), danger: true));
        }
        else if (card is AppCard single)
        {
            menu.Items.Add(Separator());
            menu.Items.Add(Item("Remove from EDASH", "\uE74D", () => Host?.RemoveApp(single.App), danger: true));
        }
    }

    void Blank_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (Scroller.ContextMenu is not ContextMenu menu) return;
        if (!IsBlank(e.OriginalSource)) { e.Handled = !HasOwnMenu(e.OriginalSource); return; }

        menu.Items.Clear();
        menu.Items.Add(Item("New group…", "", () => Host?.NewGroup(PageId)));
        menu.Items.Add(Item("Add program…", "", () => Host?.AddProgram()));
        menu.Items.Add(Item("Add website…", "", () => Host?.AddWebsite("")));
        AddWidgetItems(menu);
        menu.Items.Add(Separator());
        AddLayoutItems(menu);
        if (IsDisplay)
        {
            menu.Items.Add(Separator());
            menu.Items.Add(Item("Close display mode", "", () => Host?.CloseDisplay()));
        }
    }

    // Right-clicking a card or tile should show its own menu, never the background one.
    bool HasOwnMenu(object? source)
    {
        for (var d = source as DependencyObject; d != null && d != Scroller; d = ParentOf(d))
            if (d is FrameworkElement { ContextMenu: not null } fe && fe != Scroller) return true;
        return false;
    }

    // ================================================================= Moving cards (with alignment guides)

    Point dragStart;
    object? dragCandidate;
    DashboardCard? moving;
    FrameworkElement? moveHandle;
    Point grabOffset;

    bool MovedFarEnough(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        return Math.Abs(p.X - dragStart.X) > SystemParameters.MinimumHorizontalDragDistance * 2
            || Math.Abs(p.Y - dragStart.Y) > SystemParameters.MinimumVerticalDragDistance * 2;
    }

    static T? AncestorOf<T>(object? source) where T : DependencyObject
    {
        for (var d = source as DependencyObject; d != null; d = ParentOf(d))
            if (d is T t) return t;
        return null;
    }

    void Card_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
#if DEBUG
        System.Diagnostics.Debug.WriteLine($"[Card] down on {e.OriginalSource?.GetType().Name}, focus={Keyboard.FocusedElement?.GetType().Name}");
#endif
        // A click in a widget's text box puts the cursor there, even if the search box had focus.
        if (AncestorOf<TextBoxBase>(e.OriginalSource) is { IsKeyboardFocusWithin: false } box)
            Dispatcher.BeginInvoke(() =>
            {
                box.Focus();
#if DEBUG
                System.Diagnostics.Debug.WriteLine($"[Card] focus now {Keyboard.FocusedElement?.GetType().Name}");
#endif
            }, System.Windows.Threading.DispatcherPriority.Input);

        // Controls inside a card (buttons, text boxes, sliders, the resize grip) keep working normally.
        // A locked layout can't be moved, but a single program card can still be clicked to open it.
        if (e.ClickCount > 1 || (Locked && Context<DashboardCard>(sender) is not AppCard) ||
            IsInside<Thumb>(e.OriginalSource) || IsInside<ButtonBase>(e.OriginalSource) ||
            IsInside<TextBoxBase>(e.OriginalSource) || IsInside<Slider>(e.OriginalSource))
        {
            dragCandidate = null;
            return;
        }
        dragStart = e.GetPosition(this);
        dragCandidate = Context<DashboardCard>(sender);
    }

    void Card_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (moving != null)
        {
            if (sender == moveHandle) { FollowMouse(e); e.Handled = true; }
            return;
        }
        if (dragCandidate is not DashboardCard card || e.LeftButton != MouseButtonState.Pressed || !MovedFarEnough(e)) return;
        if (Locked) { dragCandidate = null; return; }

        dragCandidate = null;
        moving = card;
        moveHandle = (FrameworkElement)sender;
        var p = e.GetPosition(CardsHost);
        grabOffset = new Point(p.X - card.X, p.Y - card.Y);
        card.Z = 100000;
        card.IsLifted = true;
        moveHandle.CaptureMouse();
        FollowMouse(e);
    }

    void FollowMouse(MouseEventArgs e)
    {
        if (moving == null) return;
        var p = e.GetPosition(CardsHost);
        double x = Math.Max(0, p.X - grabOffset.X), y = Math.Max(0, p.Y - grabOffset.Y);

        if (Keyboard.Modifiers != ModifierKeys.Alt) (x, y) = Snap(moving, x, y); // hold Alt to place freely

        moving.X = x;
        moving.Y = y;
        UpdateCanvasSize();

        // Scroll when carrying a card near an edge.
        var inView = e.GetPosition(Scroller);
        if (inView.Y > Scroller.ActualHeight - 30) Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + 12);
        else if (inView.Y < 30) Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - 12);
        if (inView.X > Scroller.ActualWidth - 30) Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset + 12);
        else if (inView.X < 30) Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset - 12);

        if (moving is AppCard) { var over = IslandNear(e.GetPosition(CardsHost), Bounds(moving)); foreach (var c in Cards) c.IsDropTarget = c == over; }

        Host?.CardMoving(moving, PointToScreen(e.GetPosition(this)));
    }

    /// <summary>Nudges the card so its edges or centre line up with nearby cards (or sit a neat gap apart).</summary>
    (double, double) Snap(DashboardCard card, double x, double y)
    {
        double w = card.PixelWidth, h = card.PixelHeight, range = 8 / zoom;
        double bestDx = range + 1, bestDy = range + 1;

        void TryX(double mine, double target) { var d = target - mine; if (Math.Abs(d) < Math.Abs(bestDx)) bestDx = d; }
        void TryY(double mine, double target) { var d = target - mine; if (Math.Abs(d) < Math.Abs(bestDy)) bestDy = d; }

        foreach (var o in Cards.Where(c => c != card).Select(Bounds))
        {
            TryX(x, o.Left); TryX(x + w, o.Right); TryX(x + w / 2, o.Left + o.Width / 2);
            TryX(x, o.Right + CardGap); TryX(x + w, o.Left - CardGap);
            TryY(y, o.Top); TryY(y + h, o.Bottom); TryY(y + h / 2, o.Top + o.Height / 2);
            TryY(y, o.Bottom + CardGap); TryY(y + h, o.Top - CardGap);
        }

        if (Math.Abs(bestDx) <= range) x += bestDx;
        if (Math.Abs(bestDy) <= range) y += bestDy;
        return (Math.Max(0, x), Math.Max(0, y));
    }

    void Card_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // A single program card that was clicked (not carried) opens its program.
        if (moving == null && dragCandidate is AppCard single && Context<DashboardCard>(sender) == single)
            Host?.Launch(single.App);
        dragCandidate = null;
        if (moving != null && sender == moveHandle) moveHandle.ReleaseMouseCapture(); // ends the move via LostMouseCapture
    }

    void Card_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (moving == null || sender != moveHandle) return;
        var card = moving;
        moving = null;
        moveHandle = null;
        card.IsLifted = false; // plays the drop animation

        // A single program card dropped on a group joins it.
        if (card is AppCard single)
        {
            ClearTargets();
            if (IslandNear(Mouse.GetPosition(CardsHost), Bounds(single)) is { } island)
            {
                Host?.MoveToGroup(single.App, island.IsUngrouped ? "" : island.Name);
                return;
            }
        }

        var screen = PointToScreen(Mouse.GetPosition(this));
        if (Host?.CardDropped(card, screen) == true) return; // dropped on a page tab
        Host?.CardLayoutChanged(card);
    }

    // ================================================================= Resizing (snaps to whole tiles)

    DashboardCard? resizing;
    Point resizeStart;
    int resizeCols, resizeRows;

    void IslandGrip_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (Locked || Context<DashboardCard>(sender) is not { } card) return;
        dragCandidate = null;
        resizing = card;
        resizeStart = Mouse.GetPosition(CardsHost);
        resizeCols = card.DisplayCols;
        resizeRows = card.DisplayRows;
    }

    void IslandGrip_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (resizing == null) return;
        var p = Mouse.GetPosition(CardsHost);
        var cols = Math.Clamp(resizeCols + (int)Math.Round((p.X - resizeStart.X) / Cell), resizing.MinCols, DashboardCard.MaxCols);
        var rows = Math.Clamp(resizeRows + (int)Math.Round((p.Y - resizeStart.Y) / Cell), resizing.MinRows, DashboardCard.MaxRows);
        if (cols == resizing.Layout.Cols && rows == resizing.Layout.Rows) return;
        resizing.Layout.Cols = cols;
        resizing.Layout.Rows = rows;
        resizing.Recompute(Cell);
        UpdateCanvasSize();
    }

    void IslandGrip_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (resizing == null) return;
        var card = resizing;
        resizing = null;
        Host?.CardLayoutChanged(card);
    }

    // ================================================================= Dragging programs between groups

    public const string AppFormat = "Launcher.App";

    void Tile_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        dragStart = e.GetPosition(this);
        dragCandidate = Context<AppEntry>(sender);
    }

    void Tile_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (dragCandidate is not AppEntry app || e.LeftButton != MouseButtonState.Pressed || !MovedFarEnough(e)) return;
        dragCandidate = null;
        try { DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(AppFormat, app.Id.ToString()), DragDropEffects.Move); }
        finally
        {
            foreach (var c in Cards) c.IsDropTarget = false;
        }
    }

    AppEntry? DraggedApp(DragEventArgs e) => e.Data.GetData(AppFormat) is string id ? Host?.FindApp(id) : null;

    void Card_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        // Over a widget or a single program card: a group just beside it still counts.
        var island = Context<DashboardCard>(sender) as GroupIsland ?? IslandNear(e.GetPosition(CardsHost));
        if (island == null) { ClearTargets(); return; }

        if (e.Data.GetDataPresent(AppFormat)) e.Effects = DragDropEffects.Move;
        else if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effects = DragDropEffects.Copy;
        foreach (var c in Cards) c.IsDropTarget = c == island && e.Effects != DragDropEffects.None;
    }

    void ClearTargets() { foreach (var c in Cards) c.IsDropTarget = false; }

    /// <summary>Clears the highlight when a drag leaves the board altogether (not just moves onto a card).</summary>
    void Scroller_DragLeave(object sender, DragEventArgs e)
    {
        var p = e.GetPosition(Scroller);
        if (p.X < 0 || p.Y < 0 || p.X >= Scroller.ActualWidth || p.Y >= Scroller.ActualHeight) ClearTargets();
    }

    void Card_DragLeave(object sender, DragEventArgs e)
    {
        // Leaving one card usually means entering the gap or a neighbour, whose DragOver sets the highlight again.
    }

    void Card_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        ClearTargets();
        var island = Context<DashboardCard>(sender) as GroupIsland ?? IslandNear(e.GetPosition(CardsHost));
        if (island == null) return;
        var group = island.IsUngrouped ? "" : island.Name;
        if (DraggedApp(e) is { } app) Host?.MoveToGroup(app, group);
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] files) Host?.AddFiles(files, group);
    }

    GroupIsland? IslandAt(Point p) =>
        Cards.OfType<GroupIsland>().Where(i => Bounds(i).Contains(p)).OrderByDescending(i => i.Z).FirstOrDefault();

    /// <summary>How far outside a group (in screen pixels) a drop still lands in it.</summary>
    const double DropSlack = 32;

    /// <summary>
    /// The group a program would join if dropped here. Forgiving on purpose: the pointer can be on the group,
    /// just outside its edge, or the carried card can simply overlap it.
    /// </summary>
    GroupIsland? IslandNear(Point p, Rect? carried = null)
    {
        if (IslandAt(p) is { } direct) return direct;
        var islands = Cards.OfType<GroupIsland>().ToList();

        // A carried card covering a good part of a group (biggest overlap wins).
        if (carried is { } r && r.Width > 0)
        {
            var best = islands
                .Select(i => (Island: i, Overlap: Overlap(r, Bounds(i))))
                .Where(x => x.Overlap > 0.25 * r.Width * r.Height)
                .OrderByDescending(x => x.Overlap)
                .FirstOrDefault();
            // A card being placed beside a group shouldn't be pulled in, so the pointer rule below is for tiles only.
            return best.Island;
        }

        // The pointer just outside a group's edge (the nearest one).
        var slack = DropSlack / zoom;
        return islands
            .Select(i => (Island: i, Distance: DistanceTo(Bounds(i), p)))
            .Where(x => x.Distance <= slack)
            .OrderBy(x => x.Distance)
            .Select(x => x.Island)
            .FirstOrDefault();
    }

    static double Overlap(Rect a, Rect b)
    {
        a.Intersect(b);
        return a.IsEmpty ? 0 : a.Width * a.Height;
    }

    static double DistanceTo(Rect r, Point p)
    {
        var dx = Math.Max(0, Math.Max(r.Left - p.X, p.X - r.Right));
        var dy = Math.Max(0, Math.Max(r.Top - p.Y, p.Y - r.Bottom));
        return Math.Sqrt(dx * dx + dy * dy);
    }

    // ----- dropping programs on empty board space places them there as single cards

    void Scroller_DragOver(object sender, DragEventArgs e)
    {
        // In the gap right next to a group: that group lights up and takes the drop.
        if ((e.Data.GetDataPresent(AppFormat) || e.Data.GetDataPresent(DataFormats.FileDrop))
            && IslandNear(e.GetPosition(CardsHost)) is { } near)
        {
            foreach (var c in Cards) c.IsDropTarget = c == near;
            e.Effects = e.Data.GetDataPresent(AppFormat) ? DragDropEffects.Move : DragDropEffects.Copy;
            e.Handled = true;
            return;
        }
        ClearTargets();
        e.Effects = e.Data.GetDataPresent(AppFormat) ? (Locked ? DragDropEffects.None : DragDropEffects.Move)
                  : e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy
                  : DragDropEffects.None;
        e.Handled = true;
    }

    void Scroller_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        ClearTargets();
        var files = e.Data.GetData(DataFormats.FileDrop) as string[];
        if (IslandNear(e.GetPosition(CardsHost)) is { } near)
        {
            var group = near.IsUngrouped ? "" : near.Name;
            if (DraggedApp(e) is { } dragged) Host?.MoveToGroup(dragged, group);
            else if (files != null) Host?.AddFiles(files, group);
            return;
        }
        if (Locked)
        {
            // Nothing moves on a locked board, but new programs are still added (to Recently Added).
            if (files != null) Host?.AddFiles(files, null);
            return;
        }

        var p = e.GetPosition(CardsHost);
        double w = Cell + DashboardCard.Chrome, h = Cell + DashboardCard.HeaderHeight + 22;
        var at = new Point(Math.Max(0, p.X - w / 2), Math.Max(0, p.Y - h / 2));
        if (DraggedApp(e) is { } app) Host?.PlaceOnBoard(app, at, PageId);
        else if (files != null) Host?.AddFilesAt(files, at, w + CardGap, PageId);
    }

    // ================================================================= Panning (drag empty space, or hold the middle button)

    bool panning;
    Point panStart;
    double panStartH, panStartV;

    bool IsBlank(object? source)
    {
        for (var d = source as DependencyObject; d != null && d != Scroller; d = ParentOf(d))
        {
            if (d is ScrollBar or ButtonBase or TextBoxBase) return false;
            if (d is FrameworkElement { DataContext: AppEntry or DashboardCard or MoreTile }) return false;
        }
        return true;
    }

    void Scroller_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
#if DEBUG
        System.Diagnostics.Debug.WriteLine($"[Scroller] down on {e.OriginalSource?.GetType().Name}, blank={IsBlank(e.OriginalSource)}");
#endif
        var middle = e.ChangedButton == MouseButton.Middle;
        if (!middle && (e.ChangedButton != MouseButton.Left || !IsBlank(e.OriginalSource))) return;

        panning = true;
        panStart = e.GetPosition(Scroller);
        panStartH = Scroller.HorizontalOffset;
        panStartV = Scroller.VerticalOffset;
        Scroller.Cursor = Cursors.SizeAll;
        Scroller.CaptureMouse();
        e.Handled = true;
    }

    void Scroller_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!panning) return;
        var p = e.GetPosition(Scroller);
        Scroller.ScrollToHorizontalOffset(panStartH - (p.X - panStart.X));
        Scroller.ScrollToVerticalOffset(panStartV - (p.Y - panStart.Y));
        e.Handled = true;
    }

    void Scroller_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (panning) Scroller.ReleaseMouseCapture();
    }

    void Scroller_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!panning) return;
        panning = false;
        Scroller.Cursor = null;
    }
}
