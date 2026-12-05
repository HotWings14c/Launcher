using System.IO;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace Launcher;

/// <summary>One program, shortcut, folder or link shown as a tile.</summary>
public class AppEntry : INotifyPropertyChanged
{
    string name = "", path = "", arguments = "", workingDirectory = "", category = "", iconPath = "", tileColor = "";
    bool runAsAdmin, isFavorite, isMissing;
    int launchCount;
    DateTime? lastLaunched;
    ImageSource? icon;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get => name; set => Set(ref name, value ?? ""); }
    public string Path { get => path; set => Set(ref path, value ?? ""); }
    public string Arguments { get => arguments; set => Set(ref arguments, value ?? ""); }
    public string WorkingDirectory { get => workingDirectory; set => Set(ref workingDirectory, value ?? ""); }
    public string Category { get => category; set => Set(ref category, value ?? ""); }
    public bool RunAsAdmin { get => runAsAdmin; set => Set(ref runAsAdmin, value); }
    public bool IsFavorite { get => isFavorite; set => Set(ref isFavorite, value); }
    public int LaunchCount { get => launchCount; set => Set(ref launchCount, value); }
    public DateTime? LastLaunched { get => lastLaunched; set => Set(ref lastLaunched, value); }
    public DateTime AddedAt { get; set; } = DateTime.Now;
    /// <summary>Optional picture (png, jpg, ico or exe) used instead of the program's own icon.</summary>
    public string IconPath { get => iconPath; set => Set(ref iconPath, value ?? ""); }
    /// <summary>Optional tile color (#RRGGBB).</summary>
    public string TileColor { get => tileColor; set { Set(ref tileColor, value ?? ""); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TileBrush))); } }

    /// <summary>Tile background from TileColor, or "unset" so the theme color is used.</summary>
    [JsonIgnore] public object TileBrush => Colors2.Tint(TileColor, 0x55);

    [JsonIgnore] public ImageSource? Icon { get => icon; set => Set(ref icon, value); }
    [JsonIgnore] public bool IsMissing { get => isMissing; set => Set(ref isMissing, value); }

    /// <summary>Whether the program is open right now (updated every few seconds).</summary>
    [JsonIgnore] public bool IsRunning { get => isRunning; set => Set(ref isRunning, value); }
    bool isRunning;

    /// <summary>Web addresses only: which browser opens it ("" = the default browser) and how
    /// ("" normal, "window", "private" or "app").</summary>
    public string Browser { get; set; } = "";
    public string BrowserMode { get; set; } = "";

    /// <summary>Its own global keyboard shortcut (0 = none).</summary>
    public uint ShortcutModifiers { get; set; }
    public uint ShortcutKey { get; set; }
    [JsonIgnore] public bool HasShortcut => ShortcutKey != 0;
    [JsonIgnore] public string ShortcutText => HasShortcut ? Hotkey.Format(ShortcutModifiers, ShortcutKey) : "";

    /// <summary>Re-reads the icon and checks the target still exists.</summary>
    public void RefreshState()
    {
        IsMissing = !TargetExists(Path);
        Icon = (IconPath.Length > 0 ? IconHelper.GetImage(IconPath) : null) ?? IconHelper.GetIcon(Path);
    }

    public static bool TargetExists(string p) =>
        p.Contains("://") || p.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || File.Exists(p) || Directory.Exists(p);

    public event PropertyChangedEventHandler? PropertyChanged;

    void Set<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }
}
