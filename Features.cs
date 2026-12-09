using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Launcher;

// ====================================================================== Running programs

/// <summary>
/// Works out which tiles' programs are running, and can bring an open program's window to the front
/// instead of starting a second copy.
/// </summary>
public sealed class RunningTracker
{
    readonly Dictionary<string, Target?> targets = new(StringComparer.OrdinalIgnoreCase);
    HashSet<string> running = new(StringComparer.OrdinalIgnoreCase);
    bool busy;

    /// <summary>What to look for: an exact exe, or (for apps like Discord) any exe with this name under a folder.</summary>
    sealed record Target(string? Exe, string? Folder, string? FileName)
    {
        public bool Matches(string exe) =>
            Exe != null ? exe.Equals(Exe, StringComparison.OrdinalIgnoreCase)
            : exe.StartsWith(Folder!, StringComparison.OrdinalIgnoreCase) &&
              Path.GetFileName(exe).Equals(FileName, StringComparison.OrdinalIgnoreCase);
    }

    Target? TargetOf(AppEntry a)
    {
        var key = a.Path + "|" + a.Arguments;
        if (targets.TryGetValue(key, out var cached)) return cached;
        Target? t = null;
        try
        {
            var path = a.Path;
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) path = ShortcutTarget(path) ?? "";

            if (path.EndsWith("Update.exe", StringComparison.OrdinalIgnoreCase) &&
                a.Arguments.Contains("--processStart", StringComparison.OrdinalIgnoreCase))
            {
                // Squirrel apps (Discord, …): Update.exe --processStart "Discord.exe"
                var name = a.Arguments.Split('"', StringSplitOptions.RemoveEmptyEntries).LastOrDefault(s => s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                if (name != null) t = new Target(null, Path.GetDirectoryName(path) + "\\", name.Trim());
            }
            else if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && a.Arguments.Length == 0)
                t = new Target(path, null, null);
        }
        catch { }
        targets[key] = t;
        return t;
    }

    static string? ShortcutTarget(string lnk)
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return null;
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic shortcut = shell.CreateShortcut(lnk);
            string target = shortcut.TargetPath;
            return string.IsNullOrWhiteSpace(target) ? null : target;
        }
        catch { return null; }
    }

    /// <summary>Re-checks what's running (in the background) and updates each tile's IsRunning.</summary>
    public async Task RefreshAsync(IReadOnlyList<AppEntry> apps)
    {
        if (busy) return;
        busy = true;
        try
        {
            running = await Task.Run(RunningExes);
            foreach (var a in apps)
            {
                var t = TargetOf(a);
                a.IsRunning = t != null && running.Any(t.Matches);
            }
        }
        catch (Exception ex) { Log.Error("Checking running programs", ex); }
        finally { busy = false; }
    }

    static HashSet<string> RunningExes()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
            using (p)
                if (ExePath(p.Id) is { } exe) set.Add(exe);
        return set;
    }

    // ----- bringing a window forward

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);

    public static string? ExePath(int pid)
    {
        var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Finds a normal window of the tile's program and brings it to the front. False if there isn't one.</summary>
    public bool SwitchTo(AppEntry a)
    {
        if (TargetOf(a) is not { } target) return false;
        var self = Environment.ProcessId;
        var exeByPid = new Dictionary<int, string?>();
        IntPtr found = IntPtr.Zero;

        EnumWindows((hwnd, _) =>
        {
            // Visible, top-level, titled windows that aren't tool windows.
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, 4 /* GW_OWNER */) != IntPtr.Zero || GetWindowTextLength(hwnd) == 0) return true;
            if ((GetWindowLong(hwnd, -20 /* GWL_EXSTYLE */) & 0x80 /* WS_EX_TOOLWINDOW */) != 0) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == self) return true;
            if (!exeByPid.TryGetValue(pid, out var exe)) exeByPid[pid] = exe = ExePath(pid);
            if (exe != null && target.Matches(exe)) { found = hwnd; return false; }
            return true;
        }, IntPtr.Zero);

        if (found == IntPtr.Zero) return false;
        if (IsIconic(found)) ShowWindow(found, 9 /* SW_RESTORE */);
        SetForegroundWindow(found);
        return true;
    }
}

// ====================================================================== Backups

/// <summary>Copies your setup to OneDrive (or Documents) so it survives a reinstall or a new PC.</summary>
public static class Backup
{
    public static string Folder
    {
        get
        {
            var root = Environment.GetEnvironmentVariable("OneDrive")
                       ?? Environment.GetEnvironmentVariable("OneDriveConsumer");
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
                root = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            return Path.Combine(root, "Launcher backups");
        }
    }

    /// <summary>Saves a dated copy of apps.json (plus the background picture). Keeps the newest 20.</summary>
    public static string Create()
    {
        // Never back up a damaged file: it would push good backups out of the newest 20.
        if (!IsValid(Storage.FilePath)) throw new IOException("Your current data can't be read, so it wasn't backed up.");
        Directory.CreateDirectory(Folder);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd HHmm");
        var target = Path.Combine(Folder, $"Launcher backup {stamp}.json");
        File.Copy(Storage.FilePath, target, overwrite: true);

        // The background picture travels with the backup.
        var picture = Directory.EnumerateFiles(Storage.Folder, "background.*").FirstOrDefault();
        if (picture != null) File.Copy(picture, Path.Combine(Folder, $"Launcher backup {stamp} background{Path.GetExtension(picture)}"), true);

        foreach (var old in Directory.EnumerateFiles(Folder, "Launcher backup *.json").OrderByDescending(f => f).Skip(20))
        {
            try
            {
                File.Delete(old);
                foreach (var pic in Directory.EnumerateFiles(Folder, Path.GetFileNameWithoutExtension(old) + " background.*")) File.Delete(pic);
            }
            catch { }
        }
        Log.Info($"Backup saved: {target}");
        return target;
    }

    /// <summary>Checks a backup file can be read before it replaces anything.</summary>
    public static bool IsValid(string file)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("Apps", out _);
        }
        catch { return false; }
    }

    /// <summary>Puts a backup in place of the current setup (the current one is backed up first).</summary>
    public static void Restore(string file)
    {
        try { Create(); } catch { }
        File.Copy(file, Storage.FilePath, overwrite: true);
        var picture = Directory.EnumerateFiles(Path.GetDirectoryName(file)!, Path.GetFileNameWithoutExtension(file) + " background.*").FirstOrDefault();
        if (picture != null)
        {
            foreach (var old in Directory.EnumerateFiles(Storage.Folder, "background.*")) File.Delete(old);
            File.Copy(picture, Path.Combine(Storage.Folder, "background" + Path.GetExtension(picture)), true);
        }
        Log.Info($"Restored backup: {file}");
    }
}

// ====================================================================== Background picture

public static class BackgroundPicture
{
    /// <summary>Copies the chosen picture into the Launcher's folder so it keeps working if the original moves.</summary>
    public static string Import(string source)
    {
        foreach (var old in Directory.EnumerateFiles(Storage.Folder, "background.*")) File.Delete(old);
        var target = Path.Combine(Storage.Folder, "background" + Path.GetExtension(source).ToLowerInvariant());
        File.Copy(source, target, overwrite: true);
        return target;
    }

    public static void Remove()
    {
        foreach (var old in Directory.EnumerateFiles(Storage.Folder, "background.*"))
            try { File.Delete(old); } catch { }
    }

    /// <summary>The picture darkened by <paramref name="dim"/> percent, ready to use as a background.</summary>
    public static Brush? Make(string path, int dim)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(path);
            image.CacheOption = BitmapCacheOption.OnLoad; // don't keep the file locked
            image.DecodePixelWidth = 2560;
            image.EndInit();
            image.Freeze();

            // Draw the picture with a dark layer on top, once, so the board stays readable.
            int w = image.PixelWidth, h = image.PixelHeight;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(image, new Rect(0, 0, w, h));
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(Math.Clamp(dim, 0, 90) * 255 / 100), 0, 0, 0)), null, new Rect(0, 0, w, h));
            }
            var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();

            var brush = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            return brush;
        }
        catch (Exception ex)
        {
            Log.Error("Loading the background picture", ex);
            return null;
        }
    }
}

// ====================================================================== Steam friends

public sealed class SteamFriend
{
    public string Name { get; init; } = "";
    public string Status { get; init; } = "";
    public string Avatar { get; init; } = "";
    public bool InGame { get; init; }
}

/// <summary>Reads which Steam friends are online, using the Steam Web API (needs your Steam ID and a free API key).</summary>
public static class SteamService
{
    static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(15) };
    const string Api = "https://api.steampowered.com";

    /// <summary>Accepts a 17-digit Steam ID, a profile link, or a custom profile name.</summary>
    public static async Task<string?> ResolveIdAsync(string input, string key)
    {
        input = input.Trim().TrimEnd('/');
        var last = input.Split('/').Last();
        if (last.Length == 17 && last.All(char.IsDigit)) return last;
        var url = $"{Api}/ISteamUser/ResolveVanityURL/v1/?key={Uri.EscapeDataString(key)}&vanityurl={Uri.EscapeDataString(last)}";
        using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
        var r = doc.RootElement.GetProperty("response");
        return r.TryGetProperty("steamid", out var id) ? id.GetString() : null;
    }

    public static async Task<List<SteamFriend>> OnlineFriendsAsync(string steamId, string key)
    {
        var friendsUrl = $"{Api}/ISteamUser/GetFriendList/v1/?key={Uri.EscapeDataString(key)}&steamid={steamId}&relationship=friend";
        List<string> ids;
        using (var doc = JsonDocument.Parse(await http.GetStringAsync(friendsUrl)))
            ids = doc.RootElement.GetProperty("friendslist").GetProperty("friends").EnumerateArray()
                .Select(f => f.GetProperty("steamid").GetString()!).ToList();

        var result = new List<SteamFriend>();
        foreach (var chunk in ids.Chunk(100))
        {
            var url = $"{Api}/ISteamUser/GetPlayerSummaries/v2/?key={Uri.EscapeDataString(key)}&steamids={string.Join(',', chunk)}";
            using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
            foreach (var p in doc.RootElement.GetProperty("response").GetProperty("players").EnumerateArray())
            {
                var state = p.TryGetProperty("personastate", out var s) ? s.GetInt32() : 0;
                if (state == 0) continue; // offline
                var game = p.TryGetProperty("gameextrainfo", out var g) ? g.GetString() : null;
                result.Add(new SteamFriend
                {
                    Name = p.GetProperty("personaname").GetString() ?? "",
                    Avatar = p.TryGetProperty("avatar", out var a) ? a.GetString() ?? "" : "",
                    InGame = game != null,
                    Status = game != null ? $"Playing {game}" : state switch
                    {
                        2 => "Busy", 3 => "Away", 4 => "Snooze", 5 => "Looking to trade", 6 => "Looking to play", _ => "Online"
                    }
                });
            }
        }
        return result.OrderByDescending(f => f.InGame).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
