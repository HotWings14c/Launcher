using System.ComponentModel;

namespace Launcher;

public enum NavKind { All, Favorites, Recent, Category, Settings, Customize }

/// <summary>An entry in the sidebar.</summary>
public class NavItem : INotifyPropertyChanged
{
    int count;

    public NavKind Kind { get; init; }
    public string Name { get; init; } = "";
    public string Glyph { get; init; } = "";
    public int Count
    {
        get => count;
        set { if (count == value) return; count = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Sorts tiles by name, most used or most recent.</summary>
public class AppComparer : System.Collections.IComparer
{
    public string Mode { get; set; } = "Name";

    public int Compare(object? x, object? y)
    {
        if (x is not AppEntry a || y is not AppEntry b) return 0;
        int r = Mode switch
        {
            "Used" => b.LaunchCount.CompareTo(a.LaunchCount),
            "Recent" => Nullable.Compare(b.LastLaunched, a.LastLaunched),
            _ => 0
        };
        return r != 0 ? r : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
    }
}
