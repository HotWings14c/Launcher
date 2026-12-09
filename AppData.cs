using System.IO;
using System.Text.Json;

namespace Launcher;

public class AppSettings
{
    public double Width { get; set; } = 1100;
    public double Height { get; set; } = 700;
    /// <summary>Monitor the window opens on (Windows device name), or "" to open wherever it was left.</summary>
    public string OpenOn { get; set; } = "";
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool WindowMaximized { get; set; }
    public string TileSize { get; set; } = "M";   // S, M, L
    public string SortMode { get; set; } = "Name"; // Name, Used, Recent
    public bool SidebarPinned { get; set; }
    public bool TrayHintShown { get; set; }
    public uint HotkeyModifiers { get; set; } = Hotkey.Alt | Hotkey.Shift;
    public uint HotkeyKey { get; set; } = 0x20; // Space
    public string CurrentPage { get; set; } = "home";
    public string AllView { get; set; } = "Board";    // Board or List
    public bool LockLayout { get; set; }
    public double Zoom { get; set; } = 1;
    // Second-screen display mode
    public bool DisplayEnabled { get; set; }
    public string DisplayScreen { get; set; } = "";   // Windows device name, e.g. \\.\DISPLAY2
    public string DisplayPage { get; set; } = "home";
    public double DisplayZoom { get; set; } = 1;
    public bool HotkeyEnabled { get; set; } = true;
    public bool StartHidden { get; set; } = true;     // when started with Windows
    public bool CloseToTray { get; set; } = true;
    public bool HideAfterLaunch { get; set; }
    public string Theme { get; set; } = "Dark";       // Dark, Midnight, Light
    public string Accent { get; set; } = "#7C5CFF";
    public string AccentBeforeGlass { get; set; } = "";
    public bool TutorialShown { get; set; }
    /// <summary>"Add to Launcher" in File Explorer's right-click menu.</summary>
    public bool ExplorerMenu { get; set; } = true;
    /// <summary>What the global hotkey opens: "Search" (the quick search pop-up) or "Window".</summary>
    public string HotkeyOpens { get; set; } = "Search";
    /// <summary>A picture behind the board (stored in the Launcher folder), and how much it's darkened (0–90).</summary>
    public string BackgroundImage { get; set; } = "";
    public int BackgroundDim { get; set; } = 45;
    /// <summary>Clear theme: blur what's behind the window (true) or show it as-is (false, needs a restart).</summary>
    public bool ClearBlur { get; set; } = true;
    /// <summary>Clear theme: how much to darken what shows through, 0–65 percent.</summary>
    public int ClearTint { get; set; } = 25;
    public bool AutoBackup { get; set; } = true;
    /// <summary>Quick search's "Search the web": Google, Bing, DuckDuckGo or Brave.</summary>
    public string SearchEngine { get; set; } = "Google";
    /// <summary>Lets the browser "Add to Launcher" button (launcher:// links) reach the Launcher.</summary>
    public bool BrowserButton { get; set; } = true;
    public DateTime? LastBackup { get; set; }
    /// <summary>Discord call widget: your app from Discord's developer portal, and its sign-in. Kept on this PC only.</summary>
    public string DiscordClientId { get; set; } = "";
    public string DiscordClientSecret { get; set; } = "";
    public string DiscordAccessToken { get; set; } = "";
    public string DiscordRefreshToken { get; set; } = "";
    public DateTime DiscordTokenExpires { get; set; }

    // ----- Look (Customize page). Each part is independent of the others.
    /// <summary>Bumped when the look settings change shape, so older settings are converted once.</summary>
    public int LookVersion { get; set; }
    /// <summary>Colours of text, sidebar and menus: Dark, Midnight or Light.</summary>
    public string ColorScheme { get; set; } = "Dark";
    /// <summary>Behind the board: Color, Glow, Holo, Picture or Transparent.</summary>
    public string BackgroundStyle { get; set; } = "Color";
    /// <summary>Group and widget cards: Flat, Glass, Liquid or Frosted.</summary>
    public string CardStyle { get; set; } = "Flat";
    /// <summary>Card corner radius in pixels.</summary>
    public int CardCorners { get; set; } = 14;
    /// <summary>How see-through cards are, 0–75 percent.</summary>
    public int CardSeeThrough { get; set; }
    /// <summary>A soft glow around cards.</summary>
    public bool CardGlow { get; set; }
    /// <summary>What sits behind each icon: None, Square, Circle or Bubble.</summary>
    public string IconStyle { get; set; } = "None";
    public bool IconLabels { get; set; } = true;
    /// <summary>Small, Normal or Large.</summary>
    public string LabelSize { get; set; } = "Normal";

    /// <summary>Turns the old single "Theme" setting into the separate look settings (once).</summary>
    public void UpgradeLook()
    {
        if (LookVersion >= 2) return;
        (ColorScheme, BackgroundStyle, CardStyle, CardCorners, CardGlow) = Theme switch
        {
            "Midnight" => ("Midnight", "Color", "Flat", 14, false),
            "Light" => ("Light", "Color", "Flat", 14, false),
            "Glass" => ("Dark", "Glow", "Glass", 14, false),
            "Liquid" => ("Dark", "Holo", "Liquid", 22, true),
            "Clear" => ("Dark", "Transparent", "Frosted", 14, false),
            _ => ("Dark", "Color", "Flat", 14, false)
        };
        // A background picture used to sit on top of any theme except Clear.
        if (BackgroundImage.Length > 0 && BackgroundStyle != "Transparent") BackgroundStyle = "Picture";
        LookVersion = 2;
    }
}

public class AppData
{
    public int Version { get; set; } = 2;
    public List<AppEntry> Apps { get; set; } = new();
    public List<string> Categories { get; set; } = new();
    public Dictionary<string, IslandLayout> Islands { get; set; } = new(); // keyed by lower-case group name
    public List<WidgetInfo> Widgets { get; set; } = new();
    public List<PageInfo> Pages { get; set; } = new() { new PageInfo { Id = "home", Name = "Home" } };
    public List<string> DashboardOrder { get; set; } = new(); // card keys: "g:<group>" or "w:<widget id>"
    public AppSettings Settings { get; set; } = new();
}

/// <summary>Loads and saves %APPDATA%\Launcher\apps.json.</summary>
public static class Storage
{
    public static readonly string Folder = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Launcher");
    public static readonly string FilePath = System.IO.Path.Combine(Folder, "apps.json");
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>Set when apps.json was damaged and the data came from the previous save or a backup instead.</summary>
    public static string? RecoveredFrom { get; private set; }

    public static AppData Load()
    {
        if (TryRead(FilePath, out var data)) return data;

        if (File.Exists(FilePath))
        {
            // Keep the damaged file (a sudden power cut can leave it blank) instead of silently losing it.
            var damaged = FilePath + $".damaged-{DateTime.Now:yyyyMMdd-HHmmss}";
            try { File.Copy(FilePath, damaged, true); } catch { }
            Log.Warn($"apps.json couldn't be read; kept it as {Path.GetFileName(damaged)}");
        }

        // Fall back to the previous save, then the newest backup that reads correctly.
        foreach (var candidate in RecoveryCandidates())
            if (TryRead(candidate, out data))
            {
                RecoveredFrom = candidate;
                Log.Warn("Recovered data from " + candidate);
                try { Save(data); } catch (Exception ex) { Log.Error("Saving recovered data", ex); }
                return data;
            }

        return new AppData();
    }

    static IEnumerable<string> RecoveryCandidates()
    {
        yield return FilePath + ".prev";
        List<string> backups;
        try { backups = Directory.EnumerateFiles(Backup.Folder, "Launcher backup *.json").OrderByDescending(f => f).ToList(); }
        catch { yield break; }
        foreach (var b in backups) yield return b;
    }

    static bool TryRead(string file, out AppData data)
    {
        data = new AppData();
        try
        {
            if (!File.Exists(file)) return false;
            var json = File.ReadAllText(file);
            using var doc = JsonDocument.Parse(json);

            // Version 1 files were a plain list of programs.
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                data = new AppData { Apps = JsonSerializer.Deserialize<List<AppEntry>>(json, Options) ?? new() };
                return true;
            }
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;

            data = JsonSerializer.Deserialize<AppData>(json, Options) ?? new AppData();
            data.Apps ??= new();
            data.Categories ??= new();
            data.Settings ??= new();
            data.Islands ??= new();
            data.Widgets ??= new();
            data.Pages ??= new();
            if (data.Pages.Count == 0) data.Pages.Add(new PageInfo { Id = "home", Name = "Home" });
            data.DashboardOrder ??= new();
            return true;
        }
        catch
        {
            data = new AppData();
            return false;
        }
    }

    /// <summary>
    /// Writes the new data to a temporary file, makes sure it's really on the disk (not just in memory, where a
    /// power cut would lose it), then swaps it in, keeping the last good version as apps.json.prev.
    /// </summary>
    public static void Save(AppData data)
    {
        Directory.CreateDirectory(Folder);
        var tmp = FilePath + ".tmp";
        using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.WriteThrough))
        {
            JsonSerializer.Serialize(stream, data, Options);
            stream.Flush(flushToDisk: true);
        }
        if (File.Exists(FilePath))
        {
            try
            {
                File.Replace(tmp, FilePath, FilePath + ".prev", ignoreMetadataErrors: true);
                return;
            }
            catch (IOException) { } // e.g. a damaged apps.json; just put the new one in place
        }
        File.Move(tmp, FilePath, true);
    }
}
