using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Launcher;

/// <summary>
/// A widget someone made themselves: a folder in %APPDATA%\Launcher\Widgets with a widget.json and an HTML page.
/// </summary>
public sealed class CustomWidgetDef
{
    public string Id { get; init; } = "";          // the folder name
    public string Folder { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Glyph { get; init; } = "";
    public int Width { get; init; } = 3;
    public int Height { get; init; } = 2;
    public string Entry { get; init; } = "index.html";
    public string? Error { get; init; }

    /// <summary>The made-up web address the widget's folder is served from. Lower case, letters, digits and dashes only.</summary>
    public string Host => new string(Id.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Trim('-') + ".edash-widget";
}

/// <summary>Finds the custom widgets, writes the examples and the guide, and notices when files change.</summary>
public static class CustomWidgetLibrary
{
    public static readonly string Folder = Path.Combine(Storage.Folder, "Widgets");
    static List<CustomWidgetDef> all = new();
    static FileSystemWatcher? watcher;
    static DispatcherTimer? debounce;
    static readonly HashSet<string> changed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised on the UI thread with the ids of widgets whose files changed (and after a reload of the list).</summary>
    public static event Action<IReadOnlyCollection<string>>? FilesChanged;

    public static IReadOnlyList<CustomWidgetDef> All => all;

    public static CustomWidgetDef? Find(string id) => all.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));

    public static void Load()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            WriteGuideAndExamples();
            var list = new List<CustomWidgetDef>();
            foreach (var dir in Directory.GetDirectories(Folder).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                if (Read(dir) is { } def) list.Add(def);
            all = list;
            Watch();
        }
        catch (Exception ex) { Log.Error("Loading custom widgets", ex); }
    }

    static CustomWidgetDef? Read(string dir)
    {
        var id = Path.GetFileName(dir);
        var manifest = Path.Combine(dir, "widget.json");
        if (!File.Exists(manifest)) return null;
        try
        {
            var json = JsonNode.Parse(File.ReadAllText(manifest), documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true
            }) ?? new JsonObject();
            string Str(string key, string fallback) => json[key]?.GetValue<string>() is { Length: > 0 } v ? v : fallback;
            int Int(string key, int fallback, int max) =>
                json[key] is JsonValue v && v.TryGetValue<int>(out var n) ? Math.Clamp(n, 1, max) : fallback;
            var entry = Str("entry", "index.html");
            return new CustomWidgetDef
            {
                Id = id, Folder = dir,
                Name = Str("name", id),
                Description = Str("description", ""),
                Glyph = GlyphFrom(Str("icon", "")),
                Width = Int("width", 3, 12),
                Height = Int("height", 2, 8),
                Entry = entry,
                Error = File.Exists(Path.Combine(dir, entry)) ? null : $"{entry} is missing."
            };
        }
        catch (Exception ex)
        {
            return new CustomWidgetDef { Id = id, Folder = dir, Name = id, Error = "widget.json has a mistake: " + ex.Message };
        }
    }

    /// <summary>"icon" can be a Segoe MDL2 code like "E8A1", or a single character or emoji.</summary>
    static string GlyphFrom(string icon)
    {
        if (icon.Length == 0) return "";
        var hex = icon.StartsWith("\\u", StringComparison.OrdinalIgnoreCase) ? icon[2..] : icon;
        if (hex.Length == 4 && int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var code)) return ((char)code).ToString();
        return icon;
    }

    static void Watch()
    {
        if (watcher != null) return;
        watcher = new FileSystemWatcher(Folder) { IncludeSubdirectories = true, EnableRaisingEvents = true };
        FileSystemEventHandler onChange = (_, e) => Changed(e.FullPath);
        watcher.Changed += onChange;
        watcher.Created += onChange;
        watcher.Deleted += onChange;
        watcher.Renamed += (_, e) => Changed(e.FullPath);
    }

    static void Changed(string path)
    {
        var relative = Path.GetRelativePath(Folder, path);
        var id = relative.Split(Path.DirectorySeparatorChar)[0];
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            changed.Add(id);
            debounce ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) =>
            {
                debounce!.Stop();
                var ids = changed.ToList();
                changed.Clear();
                Load();
                FilesChanged?.Invoke(ids);
            }, Application.Current.Dispatcher);
            debounce.Stop();
            debounce.Start();
        });
    }

    public static void OpenFolder(string? id = null)
    {
        var path = id != null && Find(id) is { } def ? def.Folder : Folder;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Log.Warn("Open widgets folder: " + ex.Message); }
    }

    /// <summary>Puts the guide and two examples in the Widgets folder the first time (and the guide again if deleted).</summary>
    static void WriteGuideAndExamples()
    {
        var guide = Path.Combine(Folder, "HOW TO MAKE A WIDGET.md");
        if (!File.Exists(guide)) File.WriteAllText(guide, CustomWidgetSamples.Guide);
        var marker = Path.Combine(Folder, ".examples-added");
        if (File.Exists(marker)) return;
        foreach (var (folder, files) in CustomWidgetSamples.Examples)
        {
            var dir = Path.Combine(Folder, folder);
            if (Directory.Exists(dir)) continue;
            Directory.CreateDirectory(dir);
            foreach (var (name, text) in files) File.WriteAllText(Path.Combine(dir, name), text);
        }
        File.WriteAllText(marker, "Delete this file to get the example widgets back.");
    }
}

/// <summary>A custom widget placed on a board.</summary>
public class CustomWidget : WidgetCard
{
    public CustomWidget(WidgetInfo info) : base(info) { }

    public CustomWidgetDef? Def => CustomWidgetLibrary.Find(Info.CustomId);
    public string Title => (Def?.Name ?? Info.CustomId).ToUpperInvariant();
    public string Problem => Def == null ? $"The widget \"{Info.CustomId}\" isn't in the Widgets folder any more." : Def.Error ?? "";

    public void DefinitionChanged() => Notify(nameof(Def), nameof(Title), nameof(Problem));
}

/// <summary>
/// Shows a custom widget's page. Uses WebView2's composition control, which draws inside EDASH's own window,
/// so it zooms with the board and works with the transparent themes.
/// </summary>
public sealed class CustomWidgetView : Border
{
    static Task<CoreWebView2Environment>? environment;
    static readonly HashSet<CustomWidgetView> live = new();
    static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>Set by the main window: launches a program path or opens a web address.</summary>
    public static Action<string>? Open;
    /// <summary>Set by the main window: saves everything.</summary>
    public static Action? Save;

    WebView2CompositionControl? web;
    CustomWidget? card;
    bool ready;

    public CustomWidgetView()
    {
        Loaded += async (_, _) => await StartAsync();
        Unloaded += (_, _) => Stop();
        DataContextChanged += async (_, _) => { if (IsLoaded) { Stop(); await StartAsync(); } };
    }

    static Task<CoreWebView2Environment> Environment()
    {
        // Kept out of the install folder: a browser cache in there would stop updates replacing it.
        var data = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "EDASH", "WebView2");
        return environment ??= CoreWebView2Environment.CreateAsync(null, data);
    }

    async Task StartAsync()
    {
        if (DataContext is not CustomWidget c || c.Def is not { Error: null } def || web != null) return;
        card = c;
        try
        {
            web = new WebView2CompositionControl { DefaultBackgroundColor = System.Drawing.Color.Transparent };
            Child = web;
            await web.EnsureCoreWebView2Async(await Environment());
            if (web == null) return; // unloaded while starting
            var core = web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.SetVirtualHostNameToFolderMapping(def.Host, def.Folder, CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += OnMessage;
            // Links that would open a new window go to the browser instead.
            core.NewWindowRequested += (_, e) => { e.Handled = true; Open?.Invoke(e.Uri); };
            await core.AddScriptToExecuteOnDocumentCreatedAsync(BridgeScript());
            live.Add(this);
            ready = true;
            core.Navigate($"https://{def.Host}/{def.Entry.Replace('\\', '/')}");
        }
        catch (Exception ex)
        {
            Log.Error("Starting custom widget " + c.Info.CustomId, ex);
            Child = new TextBlock
            {
                Text = "This widget needs the Microsoft Edge WebView2 Runtime, which comes with Windows 11. " + ex.Message,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8), Foreground = Brushes.Gray
            };
            web = null;
        }
    }

    void Stop()
    {
        live.Remove(this);
        ready = false;
        try { web?.Dispose(); } catch { }
        web = null;
        Child = null;
    }

    public void Reload() { if (ready) web?.CoreWebView2?.Reload(); }
    public void DevTools() { if (ready) web?.CoreWebView2?.OpenDevToolsWindow(); }

    public static IEnumerable<CustomWidgetView> For(WidgetInfo info) => live.Where(v => v.card?.Info == info).ToList();

    /// <summary>Reloads every widget whose files changed.</summary>
    public static void ReloadChanged(IReadOnlyCollection<string> ids)
    {
        foreach (var v in live.ToList())
            if (v.card != null && ids.Contains(v.card.Info.CustomId, StringComparer.OrdinalIgnoreCase))
            {
                v.Stop();
                _ = v.StartAsync();
            }
    }

    /// <summary>Sends the new colours to every widget after the look changes.</summary>
    public static void ThemeChanged()
    {
        var theme = ThemeJson();
        foreach (var v in live.ToList())
            try { v.web?.CoreWebView2?.PostWebMessageAsJson(new JsonObject { ["type"] = "theme", ["theme"] = JsonNode.Parse(theme) }.ToJsonString()); }
            catch { }
    }

    // ------------------------------------------------------------------ the edash API

    static string ThemeJson()
    {
        string Hex(string key, string fallback)
        {
            if (Application.Current?.TryFindResource(key) is SolidColorBrush b)
                return b.Color.A == 255 ? $"#{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}" : $"rgba({b.Color.R},{b.Color.G},{b.Color.B},{b.Color.A / 255.0:0.##})";
            return fallback;
        }
        return new JsonObject
        {
            ["accent"] = Hex("AccentBrush", "#9F57DF"),
            ["onAccent"] = Hex("OnAccentBrush", "#FFFFFF"),
            ["text"] = Hex("TextBrush", "#F2F2F5"),
            ["subtext"] = Hex("SubTextBrush", "#9A9AA6"),
            ["surface"] = Hex("SurfaceBrush", "#1E1E24"),
            ["hover"] = Hex("SurfaceHoverBrush", "#2A2A32"),
            ["line"] = Hex("LineBrush", "#33333C"),
            ["danger"] = Hex("DangerBrush", "#FF5C6C"),
            ["font"] = "'Segoe UI Variable Text', 'Segoe UI', sans-serif"
        }.ToJsonString();
    }

    string BridgeScript()
    {
        var storage = new JsonObject();
        foreach (var (k, v) in card!.Info.CustomData) storage[k] = v;
        return "(() => {\n" +
               $"const theme = {ThemeJson()};\n" +
               $"const store = {storage.ToJsonString()};\n" +
               $"const info = {new JsonObject { ["id"] = card.Info.CustomId, ["instance"] = card.Info.Id }.ToJsonString()};\n" +
               BridgeBody + "\n})();";
    }

    const string BridgeBody = """
        let next = 1;
        const waiting = new Map();
        const themeListeners = [];
        function call(cmd, args) {
          return new Promise((resolve, reject) => {
            const id = next++;
            waiting.set(id, { resolve, reject });
            window.chrome.webview.postMessage(Object.assign({ id, cmd }, args || {}));
          });
        }
        // This runs before the page exists, so wait for its root element before touching it.
        function whenRoot(f) {
          if (document.documentElement) return f();
          new MutationObserver((_, o) => { if (document.documentElement) { o.disconnect(); f(); } })
            .observe(document, { childList: true });
        }
        function applyTheme(t) {
          Object.assign(theme, t);
          whenRoot(() => {
            for (const [k, v] of Object.entries(theme)) document.documentElement.style.setProperty('--edash-' + k, v);
          });
        }
        window.chrome.webview.addEventListener('message', e => {
          const m = e.data;
          if (m.type === 'theme') { applyTheme(m.theme); themeListeners.forEach(f => { try { f(theme); } catch {} }); return; }
          const w = waiting.get(m.id);
          if (!w) return;
          waiting.delete(m.id);
          m.ok ? w.resolve(m.result) : w.reject(new Error(m.error));
        });
        window.edash = {
          widget: info,
          theme,
          onTheme(f) { themeListeners.push(f); },
          storage: {
            get(key, fallback) { return key in store ? store[key] : fallback; },
            set(key, value) { store[key] = String(value); return call('set', { key, value: String(value) }); },
            remove(key) { delete store[key]; return call('remove', { key }); }
          },
          fetch(url, options) { return call('fetch', { url, method: (options && options.method) || 'GET', body: (options && options.body) || null, headers: (options && options.headers) || {} }); },
          open(target) { return call('open', { target }); },
          ask(question, defaultValue) { return call('ask', { question, value: defaultValue || '' }); }
        };
        applyTheme(theme);
        // Sensible defaults: see-through page, EDASH's font and colours. A widget's own CSS can override these.
        const style = document.createElement('style');
        style.textContent = 'html,body{background:transparent;margin:0;color:var(--edash-text);font-family:var(--edash-font);font-size:13px;overflow:hidden;user-select:none}a{color:var(--edash-accent)}';
        whenRoot(() => document.documentElement.prepend(style));
        """;

    async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonNode? msg;
        try { msg = JsonNode.Parse(e.WebMessageAsJson); } catch { return; }
        if (msg == null || card == null) return;
        var id = msg["id"]?.GetValue<int>() ?? 0;
        var reply = new JsonObject { ["id"] = id, ["ok"] = true };
        try
        {
            switch (msg["cmd"]?.GetValue<string>())
            {
                case "set":
                    card.Info.CustomData[msg["key"]!.GetValue<string>()] = msg["value"]?.GetValue<string>() ?? "";
                    Save?.Invoke();
                    break;
                case "remove":
                    card.Info.CustomData.Remove(msg["key"]!.GetValue<string>());
                    Save?.Invoke();
                    break;
                case "open":
                    Open?.Invoke(msg["target"]!.GetValue<string>());
                    break;
                case "ask":
                    var owner = Window.GetWindow(this);
                    reply["result"] = owner == null ? null
                        : InputDialog.Ask(owner, card.Def?.Name ?? "Widget", msg["question"]?.GetValue<string>() ?? "", msg["value"]?.GetValue<string>() ?? "");
                    break;
                case "fetch":
                    reply["result"] = await FetchAsync(msg);
                    break;
                default:
                    throw new InvalidOperationException("Unknown command.");
            }
        }
        catch (Exception ex)
        {
            reply["ok"] = false;
            reply["error"] = ex.Message;
        }
        try { web?.CoreWebView2?.PostWebMessageAsJson(reply.ToJsonString()); } catch { }
    }

    /// <summary>Lets widgets read web APIs that don't allow pages from other sites (CORS).</summary>
    static async Task<JsonNode> FetchAsync(JsonNode msg)
    {
        var url = msg["url"]!.GetValue<string>();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
            throw new ArgumentException("Only http and https addresses can be fetched.");
        using var request = new HttpRequestMessage(new HttpMethod(msg["method"]?.GetValue<string>() ?? "GET"), uri);
        request.Headers.UserAgent.ParseAdd("EDASH-Widget/1.0");
        if (msg["body"]?.GetValue<string>() is { } body) request.Content = new StringContent(body);
        if (msg["headers"] is JsonObject headers)
            foreach (var (k, v) in headers)
                if (v?.GetValue<string>() is { } value && !request.Headers.TryAddWithoutValidation(k, value))
                    request.Content?.Headers.TryAddWithoutValidation(k, value);
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return new JsonObject { ["status"] = (int)response.StatusCode, ["ok"] = response.IsSuccessStatusCode, ["text"] = text };
    }
}
