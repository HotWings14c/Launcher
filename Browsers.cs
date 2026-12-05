using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Web;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace Launcher;

public enum BrowserKind { Chromium, Edge, Firefox }

/// <summary>A web browser installed on this PC, and where it keeps its bookmarks and history.</summary>
public sealed record BrowserInfo(string Key, string Name, string Exe, BrowserKind Kind, string DataFolder)
{
    public bool CanOpenAsApp => Kind != BrowserKind.Firefox;
}

/// <summary>A site from browser history, for the "Most visited" widget.</summary>
public sealed record SiteVisit(string Name, string Url, string Host, long Visits);

/// <summary>
/// Finds installed browsers, reads their bookmarks and most-visited sites (from copies of their files,
/// so the browser can stay open), and opens addresses in a chosen browser.
/// Nothing is sent anywhere; it's all read from this PC.
/// </summary>
public static class Browsers
{
    static List<BrowserInfo>? cache;
    static readonly object gate = new();

    // Where each browser keeps its profile data, keyed by exe name.
    static readonly Dictionary<string, (BrowserKind Kind, string Folder)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = (BrowserKind.Chromium, @"%LOCALAPPDATA%\Google\Chrome\User Data"),
        ["msedge"] = (BrowserKind.Edge, @"%LOCALAPPDATA%\Microsoft\Edge\User Data"),
        ["brave"] = (BrowserKind.Chromium, @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data"),
        ["vivaldi"] = (BrowserKind.Chromium, @"%LOCALAPPDATA%\Vivaldi\User Data"),
        ["opera"] = (BrowserKind.Chromium, @"%APPDATA%\Opera Software\Opera Stable"),
        ["launcher"] = (BrowserKind.Chromium, @"%APPDATA%\Opera Software\Opera Stable"), // Opera's own launcher.exe
        ["firefox"] = (BrowserKind.Firefox, @"%APPDATA%\Mozilla\Firefox"),
        ["zen"] = (BrowserKind.Firefox, @"%APPDATA%\zen"),
        ["librewolf"] = (BrowserKind.Firefox, @"%APPDATA%\librewolf"),
        ["waterfox"] = (BrowserKind.Firefox, @"%APPDATA%\Waterfox"),
        ["floorp"] = (BrowserKind.Firefox, @"%APPDATA%\Floorp"),
    };

    /// <summary>Browsers registered with Windows (the ones listed under Settings → Default apps).</summary>
    public static IReadOnlyList<BrowserInfo> Installed()
    {
        lock (gate)
        {
            if (cache != null) return cache;
            var found = new List<BrowserInfo>();
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using var clients = hive.OpenSubKey(@"SOFTWARE\Clients\StartMenuInternet");
                    if (clients == null) continue;
                    foreach (var sub in clients.GetSubKeyNames())
                    {
                        using var key = clients.OpenSubKey(sub);
                        using var command = key?.OpenSubKey(@"shell\open\command");
                        var exe = ExeFromCommand(command?.GetValue(null) as string);
                        if (exe == null || !File.Exists(exe)) continue;
                        var keyName = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
                        if (found.Any(b => b.Key == keyName) || keyName == "iexplore") continue; // skip Internet Explorer
                        // Opera's exe is called launcher.exe; make sure it's really Opera.
                        if (keyName == "launcher" && !exe.Contains("Opera", StringComparison.OrdinalIgnoreCase)) continue;

                        var name = key?.GetValue(null) as string;
                        if (string.IsNullOrWhiteSpace(name)) name = sub;
                        var (kind, folder) = Known.TryGetValue(keyName, out var k)
                            ? (k.Kind, Environment.ExpandEnvironmentVariables(k.Folder))
                            : (keyName.Contains("fox") ? BrowserKind.Firefox : BrowserKind.Chromium, "");
                        found.Add(new BrowserInfo(keyName, CleanName(name), exe, kind, folder));
                    }
                }
                catch (Exception ex) { Log.Warn("Finding browsers: " + ex.Message); }
            }
            cache = found.OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            return cache;
        }
    }

    static string CleanName(string name) =>
        name.Replace("Google Chrome", "Chrome").Replace("Microsoft Edge", "Edge").Replace("Mozilla Firefox", "Firefox")
            .Replace("Zen Browser", "Zen").Replace(" Stable", "").Trim();

    /// <summary>A short name for a site: "music.youtube.com" → "Youtube", "bbc.co.uk" → "Bbc".</summary>
    public static string SiteName(Uri uri)
    {
        var labels = uri.Host.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length < 2) return uri.Host;
        var main = labels[^2];
        // Two-part endings like .co.uk or .com.au
        if (labels.Length >= 3 && labels[^1].Length == 2 && main.Length <= 3) main = labels[^3];
        return System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(main);
    }

    static string? ExeFromCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        command = command.Trim();
        if (command.StartsWith('"')) return command.Split('"', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        var i = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return i < 0 ? command : command[..(i + 4)];
    }

    public static BrowserInfo? Find(string key) =>
        key.Length == 0 ? null : Installed().FirstOrDefault(b => b.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    /// <summary>The browser Windows opens web links with.</summary>
    public static BrowserInfo? Default()
    {
        try
        {
            using var choice = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            if (choice?.GetValue("ProgId") is string progId)
            {
                using var command = Registry.ClassesRoot.OpenSubKey($@"{progId}\shell\open\command");
                var exe = ExeFromCommand(command?.GetValue(null) as string);
                if (exe != null)
                {
                    var key = Path.GetFileNameWithoutExtension(exe);
                    if (Find(key) is { } b) return b;
                }
            }
        }
        catch { }
        return Installed().FirstOrDefault();
    }

    // ------------------------------------------------------------------ Opening addresses

    /// <summary>
    /// How to open an address. mode: "" (normal), "window" (new window), "private", or "app"
    /// (its own window without tabs or address bar; Chrome, Edge and similar only).
    /// </summary>
    public static ProcessStartInfo StartInfo(BrowserInfo b, string url, string mode)
    {
        var quoted = "\"" + url.Replace("\"", "%22") + "\"";
        var args = (b.Kind, mode) switch
        {
            (BrowserKind.Firefox, "private") => "-private-window " + quoted,
            (BrowserKind.Firefox, "window" or "app") => "-new-window " + quoted,
            (BrowserKind.Edge, "private") => "--inprivate " + quoted,
            (_, "private") => "--incognito " + quoted,
            (_, "window") => "--new-window " + quoted,
            (_, "app") => "--app=" + quoted,
            _ => quoted
        };
        return new ProcessStartInfo(b.Exe, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(b.Exe) ?? "" };
    }

    public static bool IsWebAddress(string path) =>
        path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ Profiles and files

    /// <summary>Profile folders that hold the given file, most recently used first.</summary>
    static IEnumerable<string> ProfileFiles(BrowserInfo b, string chromiumFile, string firefoxFile)
    {
        if (b.DataFolder.Length == 0 || !Directory.Exists(b.DataFolder)) return Enumerable.Empty<string>();
        IEnumerable<string> files;
        if (b.Kind == BrowserKind.Firefox)
        {
            var profiles = Path.Combine(b.DataFolder, "Profiles");
            files = Directory.Exists(profiles)
                ? Directory.EnumerateDirectories(profiles).Select(p => Path.Combine(p, firefoxFile))
                : Enumerable.Empty<string>();
        }
        else
        {
            // Opera keeps its files in the data folder itself; the others use Default, Profile 1, …
            files = new[] { Path.Combine(b.DataFolder, chromiumFile) }
                .Concat(Directory.EnumerateDirectories(b.DataFolder)
                    .Where(d => Path.GetFileName(d) is var n && (n == "Default" || n.StartsWith("Profile ")))
                    .Select(d => Path.Combine(d, chromiumFile)));
        }
        return files.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).ToList();
    }

    /// <summary>
    /// Browsers keep their databases open, so read a private copy (plus its -wal journal, which holds
    /// recent changes) from a temp folder, then delete it.
    /// </summary>
    static T WithDatabaseCopy<T>(string file, Func<SqliteConnection, T> read)
    {
        var temp = Path.Combine(Path.GetTempPath(), "Launcher-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var copy = Path.Combine(temp, "data.sqlite");
            CopyShared(file, copy);
            if (File.Exists(file + "-wal")) CopyShared(file + "-wal", copy + "-wal");
            using var connection = new SqliteConnection($"Data Source={copy};Pooling=False");
            connection.Open();
            return read(connection);
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch { }
        }
    }

    static void CopyShared(string from, string to)
    {
        using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var target = File.Create(to);
        source.CopyTo(target);
    }

    // ------------------------------------------------------------------ Bookmarks

    /// <summary>Bookmarked websites from every browser on this PC (for the Add programs window).</summary>
    public static List<Candidate> Bookmarks()
    {
        var result = new List<Candidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in Installed())
        {
            try
            {
                var marks = b.Kind == BrowserKind.Firefox ? FirefoxBookmarks(b) : ChromiumBookmarks(b);
                foreach (var (title, url, folder) in marks)
                {
                    if (!IsWebAddress(url) || !seen.Add(url)) continue;
                    // Drop unread counts like "(563) YouTube".
                    var name = System.Text.RegularExpressions.Regex.Replace(title.Trim(), @"^\(\d+\+?\)\s*", "");
                    if (name.Length == 0 && Uri.TryCreate(url, UriKind.Absolute, out var u)) name = WebsiteDialog.NameFor(u);
                    result.Add(new Candidate
                    {
                        Name = name.Length > 60 ? name[..60] + "…" : name,
                        Path = url,
                        Detail = folder.Length > 0 ? $"{b.Name} · {folder}" : b.Name
                    });
                }
            }
            catch (Exception ex) { Log.Warn($"Reading {b.Name} bookmarks: {ex.Message}"); }
        }
        return result.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static IEnumerable<(string Title, string Url, string Folder)> ChromiumBookmarks(BrowserInfo b)
    {
        var list = new List<(string, string, string)>();
        foreach (var file in ProfileFiles(b, "Bookmarks", "-"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("roots", out var roots)) continue;
            foreach (var root in roots.EnumerateObject())
                if (root.Value.ValueKind == JsonValueKind.Object) Walk(root.Value, "");
        }
        return list;

        void Walk(JsonElement node, string folder)
        {
            var type = node.TryGetProperty("type", out var t) ? t.GetString() : null;
            var name = node.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            if (type == "url" && node.TryGetProperty("url", out var u)) list.Add((name, u.GetString() ?? "", folder));
            else if (node.TryGetProperty("children", out var children))
            {
                // The top-level roots ("Bookmarks bar", "Other bookmarks") aren't worth repeating on every row.
                var path = folder.Length == 0 ? (name is "Bookmarks bar" or "Bookmarks Bar" ? "Bookmarks bar" : name)
                         : folder + " › " + name;
                foreach (var child in children.EnumerateArray()) Walk(child, path);
            }
        }
    }

    static IEnumerable<(string Title, string Url, string Folder)> FirefoxBookmarks(BrowserInfo b)
    {
        var list = new List<(string, string, string)>();
        foreach (var file in ProfileFiles(b, "-", "places.sqlite"))
        {
            list.AddRange(WithDatabaseCopy(file, db =>
            {
                var rows = new List<(string, string, string)>();
                using var cmd = db.CreateCommand();
                cmd.CommandText = """
                    SELECT COALESCE(b.title, p.title, ''), p.url, COALESCE(f.title, '')
                    FROM moz_bookmarks b
                    JOIN moz_places p ON p.id = b.fk
                    LEFT JOIN moz_bookmarks f ON f.id = b.parent
                    WHERE b.type = 1 AND (p.url LIKE 'http://%' OR p.url LIKE 'https://%')
                    """;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var folder = reader.GetString(2) switch
                    {
                        "toolbar" => "Bookmarks toolbar",
                        "menu" => "Bookmarks menu",
                        "unfiled" => "Other bookmarks",
                        "mobile" => "Mobile",
                        var f => f
                    };
                    rows.Add((reader.GetString(0), reader.GetString(1), folder));
                }
                return rows;
            }));
        }
        return list;
    }

    // ------------------------------------------------------------------ Most visited

    /// <summary>The sites you visit most in a browser, one per website (YouTube, not 50 YouTube videos).</summary>
    public static List<SiteVisit> MostVisited(BrowserInfo b, int count)
    {
        var file = b.Kind == BrowserKind.Firefox
            ? ProfileFiles(b, "-", "places.sqlite").FirstOrDefault()
            : ProfileFiles(b, "History", "-").FirstOrDefault();
        if (file == null) return new();

        var rows = WithDatabaseCopy(file, db =>
        {
            var list = new List<(string Url, long Visits)>();
            using var cmd = db.CreateCommand();
            cmd.CommandText = b.Kind == BrowserKind.Firefox
                ? "SELECT url, visit_count FROM moz_places WHERE hidden = 0 AND visit_count > 0 AND (url LIKE 'http://%' OR url LIKE 'https://%') ORDER BY visit_count DESC LIMIT 1500"
                : "SELECT url, visit_count FROM urls WHERE hidden = 0 AND visit_count > 0 ORDER BY visit_count DESC LIMIT 1500";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add((reader.GetString(0), reader.GetInt64(1)));
            return list;
        });

        return rows
            .Select(r => Uri.TryCreate(r.Url, UriKind.Absolute, out var u) && IsWebAddress(r.Url) ? (Uri: u, r.Visits) : (Uri: (Uri?)null, r.Visits))
            .Where(r => r.Uri != null && r.Uri.Host.Contains('.') && !r.Uri.IsLoopback)
            .GroupBy(r => r.Uri!.Host.StartsWith("www.") ? r.Uri.Host[4..] : r.Uri.Host, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var top = g.First().Uri!;
                return new SiteVisit(SiteName(top), $"{top.Scheme}://{top.Host}/", g.Key, g.Sum(x => x.Visits));
            })
            .OrderByDescending(s => s.Visits)
            .Take(count)
            .ToList();
    }

    // ------------------------------------------------------------------ Site icons

    static readonly HttpClient iconClient = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>The site's icon as a file in the Launcher folder, downloaded once and reused.</summary>
    public static async Task<string?> SiteIconAsync(string host)
    {
        try
        {
            host = host.StartsWith("www.") ? host[4..] : host;
            var folder = Path.Combine(Storage.Folder, "icons");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, host + ".png");
            if (!File.Exists(file))
            {
                var bytes = await iconClient.GetByteArrayAsync($"https://www.google.com/s2/favicons?domain={Uri.EscapeDataString(host)}&sz=128");
                await File.WriteAllBytesAsync(file, bytes);
            }
            return file;
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ "Add to Launcher" button

    public const string Protocol = "launcher";

    /// <summary>
    /// The bookmark-bar button. Clicking it on a page opens launcher://add?url=…&amp;title=…,
    /// which Windows hands to the Launcher.
    /// </summary>
    public const string Bookmarklet =
        "javascript:void(location.href='launcher://add?url='+encodeURIComponent(location.href)+'&title='+encodeURIComponent(document.title))";

    /// <summary>Lets Windows open launcher:// links with this copy of the Launcher (per user, no admin needed).</summary>
    public static void RegisterProtocol()
    {
        try
        {
            var exe = Environment.ProcessPath ?? "";
            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{Protocol}");
            key.SetValue(null, "URL:Launcher");
            key.SetValue("URL Protocol", "");
            using (var icon = key.CreateSubKey("DefaultIcon")) icon.SetValue(null, $"\"{exe}\",0");
            using var command = key.CreateSubKey(@"shell\open\command");
            command.SetValue(null, $"\"{exe}\" {ExplorerMenu.AddArgument} \"%1\"");
        }
        catch (Exception ex) { Log.Warn("Registering launcher:// links: " + ex.Message); }
    }

    public static void UnregisterProtocol()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{Protocol}", throwOnMissingSubKey: false); }
        catch { }
    }

    /// <summary>Reads a launcher://add?url=…&amp;title=… link. Null if it isn't one.</summary>
    public static (Uri Url, string Title)? ParseAddLink(string text)
    {
        if (!text.StartsWith(Protocol + ":", StringComparison.OrdinalIgnoreCase)) return null;
        var q = text.IndexOf('?');
        if (q < 0) return null;
        var query = HttpUtility.ParseQueryString(text[(q + 1)..]);
        if (query["url"] is not { Length: > 0 } url || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsWebAddress(url)) return null;
        var title = (query["title"] ?? "").Trim();
        // Page titles are often "Video name - YouTube"; keep it short for a tile.
        if (title.Length > 40) title = title[..40].TrimEnd() + "…";
        return (uri, title.Length > 0 ? title : WebsiteDialog.NameFor(uri));
    }
}
