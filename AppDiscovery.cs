using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using Microsoft.Win32;

namespace Launcher;

/// <summary>Something the Launcher found on this PC that could be added as a tile.</summary>
public sealed class Candidate : INotifyPropertyChanged
{
    bool isChecked;
    ImageSource? icon;

    public required string Name { get; init; }
    /// <summary>Where it came from, shown under the name (e.g. "Steam", "Start menu").</summary>
    public string Detail { get; init; } = "";
    public required string Path { get; init; }
    public string Arguments { get; init; } = "";
    /// <summary>A picture or exe to take the icon from, when Path itself has no good icon (e.g. steam:// links).</summary>
    public string IconPath { get; init; } = "";
    public bool AlreadyAdded { get; set; }

    public bool IsChecked { get => isChecked; set => Set(ref isChecked, value && !AlreadyAdded); }
    public ImageSource? Icon { get => icon; set => Set(ref icon, value); }

    /// <summary>Same target as an existing tile (games share one launcher exe, so arguments count too).</summary>
    public bool Matches(AppEntry a) =>
        a.Path.Equals(Path, StringComparison.OrdinalIgnoreCase) &&
        a.Arguments.Equals(Arguments, StringComparison.OrdinalIgnoreCase);

    public ImageSource? LoadIcon() =>
        (IconPath.Length > 0 ? IconHelper.GetImage(IconPath) : null) ?? IconHelper.GetIcon(Path);

    public event PropertyChangedEventHandler? PropertyChanged;

    void Set<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }
}

/// <summary>Finds installed apps, games and running programs.</summary>
public static class AppDiscovery
{
    // ------------------------------------------------------------ Installed apps (Start menu + Microsoft Store)

    static readonly string[] Junk =
    {
        "uninstall", "readme", "read me", "help", "documentation", "manual", "license", "release notes",
        "website", "web site", "changelog", "what's new", "support", "faq", "debug", "safe mode", "setup"
    };

    /// <summary>
    /// Everything in Windows' "All apps" list. Desktop programs come back as their exe; Store apps as a
    /// shell:AppsFolder link that Windows knows how to start. Must run on an STA thread.
    /// </summary>
    public static List<Candidate> InstalledApps()
    {
        var found = new List<Candidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return found;
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            dynamic items = folder.Items();
            int count = items.Count;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    dynamic item = items.Item(i);
                    string name = item.Name;
                    string id = item.Path;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id)) continue;
                    var lower = name.ToLowerInvariant();
                    if (Junk.Any(lower.Contains)) continue;
                    if (id.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;

                    var ext = System.IO.Path.GetExtension(id).ToLowerInvariant();
                    if (ext is ".txt" or ".pdf" or ".chm" or ".htm" or ".html" or ".url" or ".rtf" or ".msc") continue;

                    // A real exe is best (proper icon, "Open file location", run as admin); otherwise let Windows start it.
                    var path = File.Exists(id) ? id : "shell:AppsFolder\\" + id;
                    if (!seen.Add(path) || !seen.Add("name:" + name)) continue;

                    found.Add(new Candidate
                    {
                        Name = name,
                        Path = path,
                        Detail = File.Exists(id) ? id : (id.Contains('!') ? "Microsoft Store app" : "Start menu")
                    });
                }
                catch { /* skip anything odd */ }
            }
        }
        catch { }
        return found.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // ------------------------------------------------------------ Games

    public static List<Candidate> Games()
    {
        var games = new List<Candidate>();
        try { games.AddRange(SteamGames()); } catch { }
        try { games.AddRange(EpicGames()); } catch { }
        try { games.AddRange(RiotGames()); } catch { }
        return games.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static readonly Regex VdfPair = new("\"([^\"]+)\"\\s+\"([^\"]*)\"", RegexOptions.Compiled);

    static IEnumerable<Candidate> SteamGames()
    {
        var steam = (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string)?.Replace('/', '\\');
        if (steam == null || !Directory.Exists(steam)) yield break;

        // Every Steam library folder, from libraryfolders.vdf (plus Steam's own folder).
        var libraries = new List<string> { steam };
        var vdf = System.IO.Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
            foreach (Match m in VdfPair.Matches(File.ReadAllText(vdf)))
                if (m.Groups[1].Value == "path") libraries.Add(m.Groups[2].Value.Replace(@"\\", @"\"));

        var seen = new HashSet<string>();
        foreach (var library in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var apps = System.IO.Path.Combine(library, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var manifest in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                string id = "", name = "";
                foreach (Match m in VdfPair.Matches(File.ReadAllText(manifest)))
                {
                    if (m.Groups[1].Value == "appid" && id.Length == 0) id = m.Groups[2].Value;
                    else if (m.Groups[1].Value == "name" && name.Length == 0) name = m.Groups[2].Value;
                }
                if (id.Length == 0 || name.Length == 0 || !seen.Add(id)) continue;
                // Leave out Steam's behind-the-scenes tools.
                if (id == "228980" || name.Contains("Redistributable") || name.StartsWith("Proton") ||
                    name.StartsWith("Steam Linux Runtime") || name.Contains("Steamworks")) continue;

                yield return new Candidate
                {
                    Name = name,
                    Detail = "Steam",
                    Path = $"steam://rungameid/{id}",
                    IconPath = SteamIcon(steam, id) ?? System.IO.Path.Combine(steam, "steam.exe")
                };
            }
        }
    }

    /// <summary>The small game icon Steam keeps in its cache (the file layout changed over the years).</summary>
    static string? SteamIcon(string steam, string id)
    {
        var cache = System.IO.Path.Combine(steam, "appcache", "librarycache");
        var old = System.IO.Path.Combine(cache, $"{id}_icon.jpg");
        if (File.Exists(old)) return old;
        var folder = System.IO.Path.Combine(cache, id);
        if (!Directory.Exists(folder)) return null;
        // In the newer layout the icon is the file named by a 40-character hash.
        return Directory.EnumerateFiles(folder, "*.jpg")
            .FirstOrDefault(f => System.IO.Path.GetFileNameWithoutExtension(f).Length == 40);
    }

    static IEnumerable<Candidate> EpicGames()
    {
        var folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(folder)) yield break;
        foreach (var file in Directory.EnumerateFiles(folder, "*.item"))
        {
            Candidate? game = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var r = doc.RootElement;
                string Get(string key) => r.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                var name = Get("DisplayName");
                var ns = Get("CatalogNamespace");
                var item = Get("CatalogItemId");
                var app = Get("AppName");
                if (name.Length == 0 || app.Length == 0) continue;
                var exe = System.IO.Path.Combine(Get("InstallLocation"), Get("LaunchExecutable"));
                game = new Candidate
                {
                    Name = name,
                    Detail = "Epic Games",
                    Path = $"com.epicgames.launcher://apps/{ns}%3A{item}%3A{app}?action=launch&silent=true",
                    IconPath = File.Exists(exe) ? exe : ""
                };
            }
            catch { }
            if (game != null) yield return game;
        }
    }

    static readonly Dictionary<string, string> RiotNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["valorant"] = "VALORANT",
        ["league_of_legends"] = "League of Legends",
        ["bacon"] = "Legends of Runeterra",
        ["lion"] = "2XKO",
        ["teamfighttactics"] = "Teamfight Tactics",
        ["teamfight_tactics"] = "Teamfight Tactics",
    };

    static IEnumerable<Candidate> RiotGames()
    {
        var root = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Riot Games");
        var installs = System.IO.Path.Combine(root, "RiotClientInstalls.json");
        var metadata = System.IO.Path.Combine(root, "Metadata");
        if (!File.Exists(installs) || !Directory.Exists(metadata)) yield break;

        string client;
        using (var doc = JsonDocument.Parse(File.ReadAllText(installs)))
            client = doc.RootElement.TryGetProperty("rc_default", out var rc) ? rc.GetString() ?? "" : "";
        client = client.Replace('/', '\\');
        if (!File.Exists(client)) yield break;

        // One entry per game: the normal "live" version wins over test servers like PBE.
        var products = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in Directory.EnumerateDirectories(metadata).OrderBy(d => d.EndsWith(".live", StringComparison.OrdinalIgnoreCase) ? 0 : 1))
        {
            // Folders are named product.patchline, e.g. "valorant.live".
            var parts = System.IO.Path.GetFileName(dir).Split('.');
            if (parts.Length != 2 || parts[0].Equals("riot_client", StringComparison.OrdinalIgnoreCase)) continue;
            var (product, patchline) = (parts[0], parts[1]);
            if (products.ContainsKey(product)) continue;

            // Riot keeps metadata for games that aren't installed, so check the game's folder really exists.
            var settings = Directory.EnumerateFiles(dir, "*.product_settings.yaml").FirstOrDefault();
            if (settings == null) continue;
            var line = File.ReadLines(settings).FirstOrDefault(l => l.TrimStart().StartsWith("product_install_full_path:"));
            var install = line?.Split(':', 2)[1].Trim().Trim('"', '\'').Replace('/', '\\');
            if (string.IsNullOrEmpty(install) || !Directory.Exists(install)) continue;

            var icon = GameExe(install) ?? client;

            products[product] = new Candidate
            {
                Name = RiotNames.TryGetValue(product, out var n) ? n
                    : System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(product.Replace('_', ' ')),
                Detail = "Riot Games",
                Path = client,
                Arguments = $"--launch-product={product} --launch-patchline={patchline}",
                IconPath = icon
            };
        }
        foreach (var game in products.Values) yield return game;
    }

    /// <summary>The game's own exe (for its icon), skipping uninstallers and crash reporters.</summary>
    static string? GameExe(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*.exe", SearchOption.TopDirectoryOnly)
                .Concat(Directory.EnumerateFiles(folder, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }).Take(40))
                .FirstOrDefault(f => !f.Contains("Uninstall", StringComparison.OrdinalIgnoreCase)
                                  && !f.Contains("Crash", StringComparison.OrdinalIgnoreCase)
                                  && !f.Contains("Redist", StringComparison.OrdinalIgnoreCase));
        }
        catch { return null; }
    }

    // ------------------------------------------------------------ Running now

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);

    static string? ExePathOf(Process p)
    {
        var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, p.Id);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    static readonly Regex VersionedFolder = new(@"\\app-[\d.]+\\", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Apps like Discord run from a folder named after their version ("app-1.0.9271"), which disappears
    /// when they update. Those are started through their Update.exe instead, so the tile keeps working.
    /// </summary>
    static Candidate StableLaunch(string exe, string name, string detail)
    {
        var m = VersionedFolder.Match(exe);
        if (m.Success)
        {
            var root = exe[..m.Index];
            var updater = System.IO.Path.Combine(root, "Update.exe");
            if (File.Exists(updater))
            {
                var icon = System.IO.Path.Combine(root, "app.ico");
                return new Candidate
                {
                    Name = name, Detail = detail, Path = updater,
                    Arguments = $"--processStart \"{System.IO.Path.GetFileName(exe)}\"",
                    IconPath = File.Exists(icon) ? icon : exe
                };
            }
        }
        return new Candidate { Name = name, Path = exe, Detail = detail };
    }

    /// <summary>Programs that have a window open right now.</summary>
    public static List<Candidate> Running()
    {
        var found = new List<Candidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var self = Environment.ProcessId;

        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id == self || p.MainWindowHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(p.MainWindowTitle)) continue;
                    var exe = ExePathOf(p);
                    if (exe == null || !seen.Add(exe)) continue;
                    // Windows' own parts, and Store apps (which can't be started from their exe) are left out.
                    if (exe.StartsWith(windows, StringComparison.OrdinalIgnoreCase) ||
                        exe.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) continue;

                    var info = FileVersionInfo.GetVersionInfo(exe);
                    var name = new[] { info.FileDescription, info.ProductName, p.ProcessName }
                        .First(s => !string.IsNullOrWhiteSpace(s))!.Trim();
                    found.Add(StableLaunch(exe, name, p.MainWindowTitle));
                }
                catch { }
            }
        }
        return found.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
