using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace Launcher;

/// <summary>A dashboard page (e.g. "Gaming", "Work").</summary>
public class PageInfo
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Home";
}

/// <summary>Saved size, position, page and look of a dashboard card.</summary>
public class IslandLayout
{
    public int Cols { get; set; } = 4;
    public int Rows { get; set; } = 2;
    /// <summary>Position on the dashboard; -1 means "not placed yet".</summary>
    public double X { get; set; } = -1;
    public double Y { get; set; } = -1;
    public string Page { get; set; } = "home";
    /// <summary>Optional color (#RRGGBB) used to tint the card.</summary>
    public string Color { get; set; } = "";
    /// <summary>Optional Segoe icon glyph shown in a group's title.</summary>
    public string Glyph { get; set; } = "";
}

public class TodoItem : INotifyPropertyChanged
{
    string text = "";
    bool done;
    public string Text { get => text; set { text = value; PropertyChanged?.Invoke(this, new(nameof(Text))); } }
    public bool Done { get => done; set { done = value; PropertyChanged?.Invoke(this, new(nameof(Done))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>A widget placed on the dashboard, with the settings each widget type needs.</summary>
public class WidgetInfo : IslandLayout
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Type { get; set; } = "clock"; // clock, media, hardware, weather, notes, todo, disk, network, mixer, calendar, timer, clipboard, steam
    public bool ShowSeconds { get; set; }
    public bool Use24Hour { get; set; }
    // weather
    public string City { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public bool UseCelsius { get; set; }
    // notes / to-do
    public string Text { get; set; } = "";
    public List<TodoItem> Todos { get; set; } = new();
    // timer
    public int TimerSeconds { get; set; } = 300;
    // Steam friends
    public string SteamId { get; set; } = "";
    public string SteamKey { get; set; } = "";
    // Most visited sites: which browser's history ("" = the default browser)
    public string Browser { get; set; } = "";
    // A widget from the Widgets folder: its folder name, and what it saved with edash.storage
    public string CustomId { get; set; } = "";
    public Dictionary<string, string> CustomData { get; set; } = new();
}

/// <summary>The "+N more" tile shown when a group has more programs than fit.</summary>
public class MoreTile
{
    public required GroupIsland Island { get; init; }
    public int Count { get; init; }
    public string Label => $"+{Count}";
}

static class Colors2
{
    public static Color? Parse(string? hex) => ThemeManager.TryParse(hex, out var c) ? c : null;

    /// <summary>A see-through brush of the color, or "unset" so the theme color is used.</summary>
    public static object Tint(string? hex, byte alpha)
    {
        if (Parse(hex) is not Color c) return DependencyProperty.UnsetValue;
        var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    public static object Solid(string? hex)
    {
        if (Parse(hex) is not Color c) return DependencyProperty.UnsetValue;
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

/// <summary>Anything that sits on the dashboard: group islands and widgets. Sized in whole tiles.</summary>
public abstract class DashboardCard : INotifyPropertyChanged
{
    public const int MaxCols = 16, MaxRows = 12;
    public const double Chrome = 26;       // left/right padding + border
    public const double HeaderHeight = 34; // island title row; widgets use this space for content

    double pixelWidth, bodyHeight;
    bool isDropTarget, isLifted;
    int z;

    protected DashboardCard(IslandLayout layout) => Layout = layout;

    public IslandLayout Layout { get; }
    public abstract string Key { get; }
    public virtual int MinCols => 2;
    public virtual int MinRows => 1;

    public int DisplayCols { get; private set; }
    public int DisplayRows { get; private set; }
    public double PixelWidth { get => pixelWidth; private set => Set(ref pixelWidth, value); }
    public double BodyHeight { get => bodyHeight; private set => Set(ref bodyHeight, value); }
    public double ContentHeight => BodyHeight + HeaderHeight;
    /// <summary>Full card height: padding (8 + 12) + title row + body + border.</summary>
    public double PixelHeight => BodyHeight + HeaderHeight + 22;

    public double X { get => Layout.X; set { if (Layout.X == value) return; Layout.X = value; OnPropertyChanged(nameof(X)); } }
    public double Y { get => Layout.Y; set { if (Layout.Y == value) return; Layout.Y = value; OnPropertyChanged(nameof(Y)); } }
    public int Z { get => z; set => Set(ref z, value); }

    /// <summary>Card background tint from its color, or the theme color when none is set.</summary>
    public object TintBrush => Colors2.Tint(Layout.Color, 0x30);
    /// <summary>The card has its own colour (otherwise it uses the card style from Customize).</summary>
    public bool HasTint => Colors2.Parse(Layout.Color) != null;
    public object AccentBrush => Colors2.Solid(Layout.Color);

    public bool IsDropTarget { get => isDropTarget; set => Set(ref isDropTarget, value); }
    /// <summary>True while the card is picked up and following the mouse.</summary>
    public bool IsLifted { get => isLifted; set => Set(ref isLifted, value); }

    public void Recompute(double cell)
    {
        DisplayCols = Math.Clamp(Layout.Cols, MinCols, MaxCols);
        DisplayRows = Math.Clamp(Layout.Rows, MinRows, MaxRows);
        PixelWidth = DisplayCols * cell + Chrome;
        BodyHeight = DisplayRows * cell;
        OnPropertyChanged(nameof(ContentHeight));
        OnPropertyChanged(nameof(PixelHeight));
        OnResized();
    }

    public void LookChanged()
    {
        OnPropertyChanged(nameof(TintBrush));
        OnPropertyChanged(nameof(HasTint));
        OnPropertyChanged(nameof(AccentBrush));
        OnLookChanged();
    }

    protected virtual void OnLookChanged() { }
    protected virtual void OnResized() { }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected void Notify(params string[] names) { foreach (var n in names) OnPropertyChanged(n); }

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(prop!);
    }
}

/// <summary>A group of programs shown as an island. One special island holds programs that aren't in a group.</summary>
public class GroupIsland : DashboardCard
{
    public const string UngroupedKey = "*ungrouped";

    public GroupIsland(string name, IReadOnlyList<AppEntry> apps, IslandLayout layout, bool ungrouped = false) : base(layout)
    {
        Name = name;
        Apps = apps;
        IsUngrouped = ungrouped;
    }

    public static string KeyFor(string groupName) => "g:" + groupName.ToLowerInvariant();

    public override string Key => IsUngrouped ? "g:" + UngroupedKey : KeyFor(Name);
    public string Name { get; }
    public string Title => IsUngrouped ? "Not in a group" : Name;
    public string DropLabel => IsUngrouped ? "Take out of its group" : $"Add to {Name}";
    public bool IsUngrouped { get; }
    public bool IsGroup => !IsUngrouped;
    public string Glyph => Layout.Glyph.Length > 0 ? Layout.Glyph : IsUngrouped ? "" : "";
    public IReadOnlyList<AppEntry> Apps { get; }
    public ObservableCollection<object> Visible { get; } = new();
    public int Count => Apps.Count;
    public bool IsEmpty => Apps.Count == 0;

    protected override void OnLookChanged() => OnPropertyChanged(nameof(Glyph));

    protected override void OnResized()
    {
        var capacity = DisplayCols * DisplayRows;
        Visible.Clear();
        if (Apps.Count <= capacity)
        {
            foreach (var a in Apps) Visible.Add(a);
        }
        else
        {
            foreach (var a in Apps.Take(capacity - 1)) Visible.Add(a);
            Visible.Add(new MoreTile { Island = this, Count = Apps.Count - (capacity - 1) });
        }
    }
}

/// <summary>A single program placed on the board by itself, outside any group.</summary>
public class AppCard : DashboardCard
{
    /// <summary>Where its position is saved in the layout list.</summary>
    public const string LayoutPrefix = "*app:";

    public AppCard(AppEntry app, IslandLayout layout) : base(layout) => App = app;

    public AppEntry App { get; }
    public static string LayoutKey(AppEntry app) => LayoutPrefix + app.Id.ToString("N");
    public override string Key => "a:" + App.Id.ToString("N");
    public override int MinCols => 1;
}

/// <summary>Base for all widgets.</summary>
public abstract class WidgetCard : DashboardCard
{
    protected WidgetCard(WidgetInfo info) : base(info) => Info = info;
    public WidgetInfo Info { get; }
    public override string Key => "w:" + Info.Id;
}

/// <summary>Shows the time and date.</summary>
public class ClockWidget : WidgetCard
{
    string time = "", amPm = "", date = "";

    public ClockWidget(WidgetInfo info) : base(info) => Tick();

    public string Time { get => time; private set => Set(ref time, value); }
    public string AmPm { get => amPm; private set => Set(ref amPm, value); }
    public string Date { get => date; private set => Set(ref date, value); }
    public string SecondsMenuText => Info.ShowSeconds ? "Hide seconds" : "Show seconds";
    public string HourMenuText => Info.Use24Hour ? "Use 12-hour clock" : "Use 24-hour clock";

    public void Tick()
    {
        var now = DateTime.Now;
        var format = Info.Use24Hour ? "HH:mm" : "h:mm";
        if (Info.ShowSeconds) format += ":ss";
        Time = now.ToString(format);
        AmPm = Info.Use24Hour ? "" : now.ToString("tt");
        Date = now.ToString("dddd, MMMM d");
    }

    public void OptionsChanged()
    {
        Tick();
        Notify(nameof(SecondsMenuText), nameof(HourMenuText));
    }
}

/// <summary>Shows what's playing and play/pause/skip buttons.</summary>
public class MediaWidget : WidgetCard
{
    string title = "Nothing playing", artist = "", source = "";
    bool isPlaying, showArt;
    ImageSource? art;

    public MediaWidget(WidgetInfo info) : base(info) { }

    public override int MinCols => 3;
    public string Title { get => title; private set => Set(ref title, value); }
    public string Artist { get => artist; private set => Set(ref artist, value); }
    public string Source { get => source; private set => Set(ref source, value); }
    public bool IsPlaying { get => isPlaying; private set { Set(ref isPlaying, value); OnPropertyChanged(nameof(PlayGlyph)); } }
    public string PlayGlyph => IsPlaying ? "" : "";
    public ImageSource? Art { get => art; private set => Set(ref art, value); }
    public bool ShowArt { get => showArt; private set => Set(ref showArt, value); }

    protected override void OnResized() => ShowArt = DisplayCols >= 4;

    public void Update(MediaService media)
    {
        Title = media.HasSession && media.Title.Length > 0 ? media.Title : "Nothing playing";
        Artist = media.HasSession ? media.Artist : "Play something in Spotify, a browser or any media app.";
        Source = media.Source;
        IsPlaying = media.IsPlaying;
        Art = media.Art;
    }
}

/// <summary>CPU, GPU, memory and fan gauges.</summary>
public class HardwareWidget : WidgetCard
{
    HardwareSnapshot? snap;

    public HardwareWidget(WidgetInfo info) : base(info) { }

    public override int MinCols => 4;
    public override int MinRows => 2;
    public HardwareSnapshot? Snap { get => snap; private set => Set(ref snap, value); }

    public string CpuName => Snap?.CpuName ?? "Reading sensors…";
    public string GpuName => Snap?.GpuName ?? "";
    public string CpuLoadText => Snap == null ? "—" : Snap.CpuLoad.ToString("0");
    public string GpuLoadText => Snap?.GpuLoad is double g ? g.ToString("0") : "—";
    public double? CpuTemp => Snap?.CpuTemp;
    public double? GpuTemp => Snap?.GpuTemp;
    public double? RamPercent => Snap is { RamTotalGb: > 0 } s ? s.RamUsedGb * 100 / s.RamTotalGb : null;
    public string RamText => Snap is { RamTotalGb: > 0 } s ? $"{s.RamUsedGb:0.#} GB / {s.RamTotalGb:0} GB" : "";
    public double? VramPercent => Snap is { VramUsedGb: double u, VramTotalGb: double t } && t > 0 ? u * 100 / t : null;
    public string VramText => Snap switch
    {
        { VramUsedGb: double u, VramTotalGb: double t } => $"{u:0.#} GB / {t:0} GB",
        { VramUsedGb: double u } => $"{u:0.#} GB used",
        _ => "Not available"
    };
    public double? CpuFan => Snap?.CpuFanRpm;
    public double? GpuFan => Snap?.GpuFan;
    public string GpuFanUnit => Snap?.GpuFanIsPercent == true ? "%" : "RPM";
    public double GpuFanMax => Snap?.GpuFanIsPercent == true ? 100 : 3500;
    public IReadOnlyList<double>? CpuHistory => Snap?.CpuHistory;
    public IReadOnlyList<double>? GpuHistory => Snap?.GpuHistory;
    public bool ShowHint => Snap is { SensorAppRunning: false };

    public void Update(HardwareSnapshot? s)
    {
        if (s == null) return;
        Snap = s;
        Notify(nameof(CpuName), nameof(GpuName), nameof(CpuLoadText), nameof(GpuLoadText), nameof(CpuTemp),
               nameof(GpuTemp), nameof(RamPercent), nameof(RamText), nameof(VramPercent), nameof(VramText), nameof(CpuFan),
               nameof(GpuFan), nameof(GpuFanUnit), nameof(GpuFanMax), nameof(CpuHistory), nameof(GpuHistory), nameof(ShowHint));
    }
}

public record DayForecast(string Day, string Icon, string High, string Low);

/// <summary>Current weather and a few days of forecast (Open-Meteo, no account needed).</summary>
public class WeatherWidget : WidgetCard
{
    string temp = "—", condition = "Loading…", icon = "", details = "";
    bool showForecast;

    public WeatherWidget(WidgetInfo info) : base(info) { }

    public override int MinCols => 3;
    public DateTime LastUpdate { get; set; } = DateTime.MinValue;
    public string Location => Info.City.Length > 0 ? Info.City : "Set a location";
    public string Temp { get => temp; private set => Set(ref temp, value); }
    public string Condition { get => condition; private set => Set(ref condition, value); }
    public string Icon { get => icon; private set => Set(ref icon, value); }
    public string Details { get => details; private set => Set(ref details, value); }
    public ObservableCollection<DayForecast> Forecast { get; } = new();
    public bool ShowForecast { get => showForecast; private set => Set(ref showForecast, value); }
    public string UnitMenuText => Info.UseCelsius ? "Show °F" : "Show °C";

    protected override void OnResized() => ShowForecast = DisplayCols >= 5 || DisplayRows >= 2;

    public void Show(WeatherResult? w)
    {
        Notify(nameof(Location), nameof(UnitMenuText));
        if (w == null)
        {
            Condition = Info.City.Length > 0 ? "Couldn't load the weather" : "Right-click to choose a city";
            return;
        }
        var unit = Info.UseCelsius ? "°C" : "°F";
        Temp = $"{w.Temperature:0}°";
        Icon = WeatherService.Icon(w.Code);
        Condition = WeatherService.Describe(w.Code);
        Details = $"H {w.High:0}{unit}  L {w.Low:0}{unit}  ·  {w.Humidity:0}% humidity  ·  wind {w.Wind:0} {(Info.UseCelsius ? "km/h" : "mph")}";
        Forecast.Clear();
        foreach (var d in w.Days.Skip(1).Take(5))
            Forecast.Add(new DayForecast(d.Date.ToString("ddd"), WeatherService.Icon(d.Code), $"{d.High:0}°", $"{d.Low:0}°"));
    }
}

/// <summary>A free-text note.</summary>
public class NotesWidget : WidgetCard
{
    public NotesWidget(WidgetInfo info) : base(info) { }
    public string Text { get => Info.Text; set { Info.Text = value ?? ""; OnPropertyChanged(nameof(Text)); } }
}

/// <summary>A small checklist.</summary>
public class TodoWidget : WidgetCard
{
    public TodoWidget(WidgetInfo info) : base(info) => Items = new ObservableCollection<TodoItem>(info.Todos);

    public ObservableCollection<TodoItem> Items { get; }
    public string Summary => Items.Count == 0 ? "Nothing to do" : $"{Items.Count(i => !i.Done)} left";

    public void Add(string text)
    {
        var item = new TodoItem { Text = text };
        Info.Todos.Add(item);
        Items.Add(item);
        OnPropertyChanged(nameof(Summary));
    }

    public void Remove(TodoItem item)
    {
        Info.Todos.Remove(item);
        Items.Remove(item);
        OnPropertyChanged(nameof(Summary));
    }

    public void Changed() => OnPropertyChanged(nameof(Summary));
}

public class DriveRow
{
    public string Name { get; init; } = "";
    public string Detail { get; init; } = "";
    public double Percent { get; init; }
    public bool Low => Percent >= 90;
}

/// <summary>Space used on each drive.</summary>
public class DiskWidget : WidgetCard
{
    public DiskWidget(WidgetInfo info) : base(info) => Refresh();

    public override int MinCols => 3;
    public ObservableCollection<DriveRow> Drives { get; } = new();

    public void Refresh()
    {
        Drives.Clear();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable) || d.TotalSize <= 0) continue;
                double total = d.TotalSize / 1073741824.0, free = d.TotalFreeSpace / 1073741824.0;
                var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel;
                Drives.Add(new DriveRow
                {
                    Name = $"{label} ({d.Name.TrimEnd('\\')})",
                    Detail = $"{free:0} GB free of {total:0} GB",
                    Percent = (total - free) * 100 / total
                });
            }
            catch { }
        }
    }
}

/// <summary>Download and upload speed.</summary>
public class NetworkWidget : WidgetCard
{
    string down = "—", up = "—";
    IReadOnlyList<double>? history;

    public NetworkWidget(WidgetInfo info) : base(info) { }

    public override int MinCols => 3;
    public string Down { get => down; private set => Set(ref down, value); }
    public string Up { get => up; private set => Set(ref up, value); }
    public IReadOnlyList<double>? History { get => history; private set => Set(ref history, value); }

    public void Update(NetworkMonitor net)
    {
        Down = NetworkMonitor.Format(net.DownBytesPerSec);
        Up = NetworkMonitor.Format(net.UpBytesPerSec);
        History = net.DownHistoryPercent;
    }
}

/// <summary>Per-app volume sliders.</summary>
public class MixerWidget : WidgetCard
{
    public MixerWidget(WidgetInfo info) : base(info) { }

    public override int MinCols => 3;
    public override int MinRows => 2;
    public ObservableCollection<MixerRow> Rows { get; } = new();

    /// <summary>Updates the list without replacing rows, so sliders don't jump while dragging.</summary>
    public void Update(IReadOnlyList<MixerRow> fresh)
    {
        foreach (var gone in Rows.Where(r => fresh.All(f => f.Key != r.Key)).ToList()) Rows.Remove(gone);
        for (int i = 0; i < fresh.Count; i++)
        {
            var existing = Rows.FirstOrDefault(r => r.Key == fresh[i].Key);
            if (existing == null) Rows.Insert(Math.Min(i, Rows.Count), fresh[i]);
            else existing.Refresh(fresh[i]);
        }
    }
}

/// <summary>One day in the calendar grid.</summary>
/// <summary>One site in the "Most visited" widget.</summary>
public sealed class SiteTile : System.ComponentModel.INotifyPropertyChanged
{
    System.Windows.Media.ImageSource? icon;
    public required string Name { get; init; }
    public required string Url { get; init; }
    public required string Host { get; init; }
    public System.Windows.Media.ImageSource? Icon
    {
        get => icon;
        set { icon = value; PropertyChanged?.Invoke(this, new(nameof(Icon))); }
    }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Your most-visited websites, read from a browser's history on this PC.</summary>
public class SitesWidget : WidgetCard
{
    List<SiteTile> sites = new();
    string message = "Loading…";
    string browserName = "";

    public SitesWidget(WidgetInfo info) : base(info) { }

    public List<SiteTile> Sites => sites;
    public string Message => message;
    public string BrowserName => browserName;
    public DateTime LastUpdate { get; set; }

    public void Show(List<SiteTile>? list, string browser, string error = "")
    {
        if (list != null) sites = list;
        browserName = browser;
        message = error.Length > 0 ? error : sites.Count == 0 ? "No browsing history found yet." : "";
        Notify(nameof(Sites), nameof(Message), nameof(BrowserName));
    }
}

public sealed record CalendarDay(string Text, bool IsToday, bool InMonth);

/// <summary>A month calendar with today highlighted.</summary>
public class CalendarWidget : WidgetCard
{
    DateTime month;
    DateTime today;

    public CalendarWidget(WidgetInfo info) : base(info) => GoToToday();

    public string Title => month.ToString("MMMM yyyy");
    public IReadOnlyList<string> WeekDays { get; } =
        Enumerable.Range(0, 7).Select(i => System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat
            .ShortestDayNames[((int)System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + i) % 7]).ToList();
    public List<CalendarDay> Days { get; private set; } = new();

    public void GoToToday() { today = DateTime.Today; month = new DateTime(today.Year, today.Month, 1); Build(); }
    public void Shift(int months) { month = month.AddMonths(months); Build(); }

    /// <summary>Called every second; moves the highlight at midnight.</summary>
    public void Tick() { if (DateTime.Today != today) { var showingToday = month.Month == today.Month && month.Year == today.Year; today = DateTime.Today; if (showingToday) month = new DateTime(today.Year, today.Month, 1); Build(); } }

    void Build()
    {
        var first = (int)System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        var offset = ((int)month.DayOfWeek - first + 7) % 7;
        var start = month.AddDays(-offset);
        Days = Enumerable.Range(0, 42).Select(i => start.AddDays(i))
            .Select(d => new CalendarDay(d.Day.ToString(), d == today, d.Month == month.Month)).ToList();
        Notify(nameof(Title), nameof(Days));
    }
}

/// <summary>A countdown timer with quick presets.</summary>
public class TimerWidget : WidgetCard
{
    DateTime? endsAt;
    TimeSpan? pausedLeft;
    bool finished;

    public TimerWidget(WidgetInfo info) : base(info) { }

    public bool IsRunning => endsAt != null;
    public bool IsFinished => finished;
    public string StartText => IsRunning ? "Pause" : pausedLeft != null ? "Resume" : "Start";
    TimeSpan Left => endsAt is { } e ? (e - DateTime.Now) : pausedLeft ?? TimeSpan.FromSeconds(Info.TimerSeconds);
    public string Display
    {
        get
        {
            var left = Left < TimeSpan.Zero ? TimeSpan.Zero : Left;
            var ceil = TimeSpan.FromSeconds(Math.Ceiling(left.TotalSeconds));
            return ceil.TotalHours >= 1 ? ceil.ToString(@"h\:mm\:ss") : ceil.ToString(@"mm\:ss");
        }
    }
    public double Progress => Info.TimerSeconds <= 0 ? 0 : Math.Clamp(1 - Left.TotalSeconds / Info.TimerSeconds, 0, 1) * 100;

    public void SetMinutes(int minutes)
    {
        Info.TimerSeconds = minutes * 60;
        Reset();
    }

    public void StartPause()
    {
        if (IsRunning) { pausedLeft = Left; endsAt = null; }
        else { finished = false; endsAt = DateTime.Now + (pausedLeft ?? TimeSpan.FromSeconds(Info.TimerSeconds)); pausedLeft = null; }
        Changed();
    }

    public void Reset() { endsAt = null; pausedLeft = null; finished = false; Changed(); }

    /// <summary>Called every second. Returns true at the moment the timer reaches zero.</summary>
    public bool Tick()
    {
        if (endsAt is not { } end) return false;
        if (DateTime.Now >= end)
        {
            endsAt = null;
            pausedLeft = null;
            finished = true;
            Changed();
            return true;
        }
        Notify(nameof(Display), nameof(Progress));
        return false;
    }

    void Changed() => Notify(nameof(Display), nameof(Progress), nameof(IsRunning), nameof(StartText), nameof(IsFinished));
}

/// <summary>Something copied recently.</summary>
public sealed class ClipItem
{
    public required string Text { get; init; }
    public string Preview
    {
        get
        {
            var t = Text.ReplaceLineEndings(" ").Trim();
            return t.Length > 120 ? t[..120] + "…" : t;
        }
    }
    public DateTime CopiedAt { get; init; } = DateTime.Now;
    public string When => CopiedAt.ToString("t");
}

/// <summary>The last few things copied. Kept in memory only (never saved), since copies can include passwords.</summary>
public class ClipboardWidget : WidgetCard
{
    // The template watches History.Count itself, so cards rebuilt often don't pile up event handlers.
    public ClipboardWidget(WidgetInfo info, System.Collections.ObjectModel.ObservableCollection<ClipItem> history) : base(info) => History = history;

    public System.Collections.ObjectModel.ObservableCollection<ClipItem> History { get; }
}

/// <summary>Steam friends who are online, and what they're playing.</summary>
public class SteamWidget : WidgetCard
{
    List<SteamFriend> friends = new();
    string message = "";

    public SteamWidget(WidgetInfo info) : base(info) =>
        message = IsConnected ? "Loading…" : "Right-click and choose Connect Steam account.";

    public bool IsConnected => Info.SteamId.Length > 0 && Info.SteamKey.Length > 0;
    public List<SteamFriend> Friends => friends;
    public string Message => message;
    public string Summary => friends.Count == 0 ? "" : $"{friends.Count} online";

    public void Show(List<SteamFriend>? list, string error = "")
    {
        if (list != null) friends = list;
        message = error.Length > 0 ? error
                : !IsConnected ? "Right-click and choose Connect Steam account."
                : friends.Count == 0 ? "No friends online right now." : "";
        Notify(nameof(Friends), nameof(Message), nameof(Summary), nameof(IsConnected));
    }
}

/// <summary>The Discord voice call you're in: who's there, who's talking, and mute, deafen and leave buttons.</summary>
public class DiscordWidget : WidgetCard
{
    readonly DiscordVoice discord;

    public DiscordWidget(WidgetInfo info, DiscordVoice discord) : base(info)
    {
        this.discord = discord;
    }

    public List<VoiceMember> Members => discord.InCall && discord.Connected ? discord.Members : new();
    public bool InCall => discord.Connected && discord.InCall;
    public string Channel => discord.ChannelName;
    public string Server => discord.ServerName;
    public string Summary => InCall ? $"{discord.Members.Count} in call" : "";
    public string MuteText => discord.SelfMuted ? "Unmute" : "Mute";
    public string MuteGlyph => discord.SelfMuted ? "" : "";
    public string DeafenText => discord.SelfDeafened ? "Undeafen" : "Deafen";
    public bool SelfMuted => discord.SelfMuted;
    public bool SelfDeafened => discord.SelfDeafened;

    /// <summary>What the Connect button says, or "" to hide it.</summary>
    public string ButtonText => discord.State switch
    {
        DiscordState.NotSetUp => "Set up",
        DiscordState.NeedsAuthorize => "Connect",
        DiscordState.Error => "Try again",
        _ => ""
    };

    public string Message => discord.State switch
    {
        DiscordState.NotSetUp => "Show the Discord call you're in. Takes a couple of minutes to set up.",
        DiscordState.DiscordClosed => "Open Discord to see your calls.",
        DiscordState.Connecting => "Connecting to Discord…",
        DiscordState.NeedsAuthorize => "Click Connect, then Authorize in Discord.",
        DiscordState.Error => discord.Error,
        _ => InCall ? "" : "You're not in a voice call."
    };

    public void Update() => Notify(nameof(Members), nameof(InCall), nameof(Channel), nameof(Server), nameof(Summary),
        nameof(MuteText), nameof(MuteGlyph), nameof(DeafenText), nameof(SelfMuted), nameof(SelfDeafened),
        nameof(ButtonText), nameof(Message));
}
