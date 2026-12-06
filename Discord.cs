using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;

namespace Launcher;

/// <summary>Someone in the voice channel you're in.</summary>
public sealed class VoiceMember
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Avatar { get; init; } = "";
    public bool Muted { get; init; }
    public bool Deafened { get; init; }
    public bool Speaking { get; set; }
    public bool IsYou { get; init; }
    /// <summary>Sharing their screen or a game (Go Live).</summary>
    public bool Streaming { get; init; }
    public string Status => Deafened ? "Deafened" : Muted ? "Muted" : IsYou ? "You" : "";
}

public enum DiscordState { NotSetUp, DiscordClosed, Connecting, NeedsAuthorize, Ready, Error }

/// <summary>
/// Talks to the Discord desktop app through its local connection (the same one voice overlays use) to show
/// the voice channel you're in, who's talking, and to mute, deafen or leave. Needs a free app from Discord's
/// developer portal; its ID and secret, and the sign-in it gets, stay in this PC's settings.
/// </summary>
public sealed class DiscordVoice
{
    static readonly string[] Scopes = { "rpc", "rpc.voice.read", "rpc.voice.write" };
    const string RedirectUri = "http://localhost";

    readonly AppSettings settings;
    readonly Action save;
    readonly SemaphoreSlim writeLock = new(1, 1);
    readonly Dictionary<string, TaskCompletionSource<JsonObject>> pending = new();
    NamedPipeClientStream? pipe;
    CancellationTokenSource? cts;
    bool connecting;
    string? userId, channelId, guildId;

    /// <summary>Raised on the UI thread whenever anything shown in the widget changes.</summary>
    public event Action? Changed;

    public DiscordVoice(AppSettings settings, Action save)
    {
        this.settings = settings;
        this.save = save;
        State = IsSetUp ? DiscordState.DiscordClosed : DiscordState.NotSetUp;
    }

    public bool IsSetUp => settings.DiscordClientId.Length > 0 && settings.DiscordClientSecret.Length > 0;
    public DiscordState State { get; private set; }
    public string Error { get; private set; } = "";
    public string ChannelName { get; private set; } = "";
    public string ServerName { get; private set; } = "";
    public bool InCall => channelId != null;
    public bool SelfMuted { get; private set; }
    public bool SelfDeafened { get; private set; }
    public List<VoiceMember> Members { get; private set; } = new();
    public bool Connected => State == DiscordState.Ready;

    // ------------------------------------------------------------------ connecting

    /// <summary>Connects if Discord is open and we're not connected yet. With <paramref name="interactive"/>,
    /// asks you in Discord to allow EDASH if it hasn't been allowed yet.</summary>
    public async Task ConnectAsync(bool interactive)
    {
        if (!IsSetUp) { SetState(DiscordState.NotSetUp); return; }
        if (connecting || (pipe?.IsConnected == true && State == DiscordState.Ready)) return;
        if (State == DiscordState.NeedsAuthorize && !interactive && pipe?.IsConnected == true) return;
        connecting = true;
        try
        {
            Disconnect(keepState: true);
            if (!await OpenPipeAsync()) { SetState(DiscordState.DiscordClosed); return; }
            SetState(DiscordState.Connecting);

            cts = new CancellationTokenSource();
            var ready = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (pending) pending["READY"] = ready;
            _ = Task.Run(() => ReadLoopAsync(cts.Token));
            await WriteAsync(0, new JsonObject { ["v"] = 1, ["client_id"] = settings.DiscordClientId });
            var hello = await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            userId = hello["data"]?["user"]?["id"]?.GetValue<string>();

            if (!await SignInAsync(interactive)) return;
            await StartWatchingAsync();
            SetState(DiscordState.Ready);
        }
        catch (Exception ex)
        {
            Log.Warn("Discord connect: " + ex.Message);
            Disconnect(keepState: true);
            SetState(DiscordState.Error, "Couldn't connect to Discord. " + ex.Message);
        }
        finally { connecting = false; }
    }

    async Task<bool> OpenPipeAsync()
    {
        for (int i = 0; i < 10; i++)
        {
            var p = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await p.ConnectAsync(150);
                pipe = p;
                return true;
            }
            catch { p.Dispose(); }
        }
        return false;
    }

    /// <summary>Uses the saved sign-in, refreshes it, or (when allowed) asks you in Discord.</summary>
    async Task<bool> SignInAsync(bool interactive)
    {
        if (settings.DiscordAccessToken.Length > 0 && settings.DiscordTokenExpires > DateTime.UtcNow.AddMinutes(5)
            && await AuthenticateAsync()) return true;
        if (settings.DiscordRefreshToken.Length > 0)
        {
            try
            {
                await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = settings.DiscordRefreshToken });
                if (await AuthenticateAsync()) return true;
            }
            catch (Exception ex) { Log.Warn("Discord refresh: " + ex.Message); }
        }
        if (!interactive) { SetState(DiscordState.NeedsAuthorize); return false; }

        // Discord shows its own "Authorize" window for this.
        var auth = await SendAsync("AUTHORIZE", new JsonObject
        {
            ["client_id"] = settings.DiscordClientId,
            ["scopes"] = new JsonArray(Scopes.Select(s => (JsonNode)s).ToArray())
        }, timeout: TimeSpan.FromMinutes(3));
        var code = auth["data"]?["code"]?.GetValue<string>() ?? throw new Exception("Discord didn't allow it.");
        try { await TokenAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code }); }
        catch
        {
            // Some apps need the redirect address that's listed in the developer portal.
            await TokenAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = RedirectUri });
        }
        if (await AuthenticateAsync()) return true;
        throw new Exception("Discord didn't accept the sign-in.");
    }

    async Task<bool> AuthenticateAsync()
    {
        try
        {
            await SendAsync("AUTHENTICATE", new JsonObject { ["access_token"] = settings.DiscordAccessToken });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Discord authenticate: " + ex.Message);
            return false;
        }
    }

    async Task TokenAsync(Dictionary<string, string> form)
    {
        form["client_id"] = settings.DiscordClientId;
        form["client_secret"] = settings.DiscordClientSecret;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        using var response = await http.PostAsync("https://discord.com/api/oauth2/token", new FormUrlEncodedContent(form));
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new Exception($"Discord sign-in failed ({(int)response.StatusCode}): {Trim(body)}");
        var json = JsonNode.Parse(body)!;
        settings.DiscordAccessToken = json["access_token"]!.GetValue<string>();
        settings.DiscordRefreshToken = json["refresh_token"]?.GetValue<string>() ?? settings.DiscordRefreshToken;
        settings.DiscordTokenExpires = DateTime.UtcNow.AddSeconds(json["expires_in"]?.GetValue<int>() ?? 3600);
        OnUi(save);
    }

    static string Trim(string s) => s.Length > 200 ? s[..200] : s;

    /// <summary>Forgets the app and the sign-in.</summary>
    public void Forget()
    {
        settings.DiscordClientId = settings.DiscordClientSecret = "";
        settings.DiscordAccessToken = settings.DiscordRefreshToken = "";
        Disconnect(keepState: true);
        SetState(DiscordState.NotSetUp);
    }

    public void Disconnect(bool keepState = false)
    {
        try { cts?.Cancel(); } catch { }
        try { pipe?.Dispose(); } catch { }
        pipe = null;
        lock (pending)
        {
            foreach (var p in pending.Values) p.TrySetException(new IOException("Disconnected from Discord."));
            pending.Clear();
        }
        channelId = null;
        Members = new();
        if (!keepState) SetState(IsSetUp ? DiscordState.DiscordClosed : DiscordState.NotSetUp);
    }

    // ------------------------------------------------------------------ voice

    async Task StartWatchingAsync()
    {
        await SendAsync("SUBSCRIBE", null, "VOICE_CHANNEL_SELECT");
        await SendAsync("SUBSCRIBE", null, "VOICE_SETTINGS_UPDATE");
        ReadSettings((await SendAsync("GET_VOICE_SETTINGS", null))["data"]);
        await ShowChannelAsync((await SendAsync("GET_SELECTED_VOICE_CHANNEL", null))["data"] as JsonObject);
    }

    static readonly string[] ChannelEvents = { "VOICE_STATE_CREATE", "VOICE_STATE_UPDATE", "VOICE_STATE_DELETE", "SPEAKING_START", "SPEAKING_STOP" };

    async Task ShowChannelAsync(JsonObject? channel)
    {
        var newId = channel?["id"]?.GetValue<string>();
        if (channelId != null && channelId != newId)
            foreach (var evt in ChannelEvents)
                try { await SendAsync("UNSUBSCRIBE", new JsonObject { ["channel_id"] = channelId }, evt); } catch { }

        var changed = channelId != newId;
        channelId = newId;
        guildId = channel?["guild_id"]?.GetValue<string>();
        if (channel == null)
        {
            Members = new();
            ChannelName = ServerName = "";
            OnUi(() => Changed?.Invoke());
            return;
        }

        ChannelName = channel["name"]?.GetValue<string>() is { Length: > 0 } n ? n : "Private call";
        ServerName = "";
        if (channel["guild_id"]?.GetValue<string>() is { Length: > 0 } guild)
            try { ServerName = (await SendAsync("GET_GUILD", new JsonObject { ["guild_id"] = guild }))["data"]?["name"]?.GetValue<string>() ?? ""; }
            catch { }
        else ServerName = "Direct message";

        var members = new List<VoiceMember>();
        if (channel["voice_states"] is JsonArray states)
            foreach (var s in states) if (Member(s) is { } m) members.Add(m);
        Members = Sorted(members);
        OnUi(() => Changed?.Invoke());

        if (changed)
            foreach (var evt in ChannelEvents)
                await SendAsync("SUBSCRIBE", new JsonObject { ["channel_id"] = channelId }, evt);
    }

    VoiceMember? Member(JsonNode? s)
    {
        var user = s?["user"];
        var id = user?["id"]?.GetValue<string>();
        if (id == null) return null;
        var state = s!["voice_state"];
        var name = s["nick"]?.GetValue<string>() is { Length: > 0 } nick ? nick
                 : user!["global_name"]?.GetValue<string>() is { Length: > 0 } g ? g
                 : user!["username"]?.GetValue<string>() ?? "";
        var avatar = user!["avatar"]?.GetValue<string>() is { Length: > 0 } hash
            ? $"https://cdn.discordapp.com/avatars/{id}/{hash}.png?size=64"
            : $"https://cdn.discordapp.com/embed/avatars/{(ulong.TryParse(id, out var n) ? (n >> 22) % 6 : 0)}.png";
        bool Flag(string key) => state?[key]?.GetValue<bool>() == true;
        return new VoiceMember
        {
            Id = id, Name = name, Avatar = avatar, IsYou = id == userId,
            Muted = Flag("mute") || Flag("self_mute") || Flag("suppress"),
            Deafened = Flag("deaf") || Flag("self_deaf"),
            Streaming = Flag("self_stream"),
            Speaking = Members.FirstOrDefault(m => m.Id == id)?.Speaking == true
        };
    }

    List<VoiceMember> Sorted(IEnumerable<VoiceMember> list) =>
        list.OrderByDescending(m => m.IsYou).ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    void ReadSettings(JsonNode? data)
    {
        if (data == null) return;
        SelfMuted = data["mute"]?.GetValue<bool>() == true;
        SelfDeafened = data["deaf"]?.GetValue<bool>() == true;
        OnUi(() => Changed?.Invoke());
    }

    public async Task ToggleMuteAsync()
    {
        if (!Connected) return;
        try { ReadSettings((await SendAsync("SET_VOICE_SETTINGS", new JsonObject { ["mute"] = !SelfMuted }))["data"]); }
        catch (Exception ex) { Log.Warn("Discord mute: " + ex.Message); }
    }

    public async Task ToggleDeafenAsync()
    {
        if (!Connected) return;
        try { ReadSettings((await SendAsync("SET_VOICE_SETTINGS", new JsonObject { ["deaf"] = !SelfDeafened }))["data"]); }
        catch (Exception ex) { Log.Warn("Discord deafen: " + ex.Message); }
    }

    /// <summary>Brings Discord to the front on the call you're in, where a shared stream is one click away.</summary>
    public void OpenCall()
    {
        if (channelId == null) return;
        var url = $"discord://-/channels/{(string.IsNullOrEmpty(guildId) ? "@me" : guildId)}/{channelId}";
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Log.Warn("Discord open call: " + ex.Message); }
    }

    public async Task LeaveAsync()
    {
        if (!Connected || channelId == null) return;
        try { await SendAsync("SELECT_VOICE_CHANNEL", new JsonObject { ["channel_id"] = null, ["force"] = true }); }
        catch (Exception ex) { Log.Warn("Discord leave: " + ex.Message); }
    }

    void OnEvent(string evt, JsonNode? data)
    {
        switch (evt)
        {
            case "VOICE_CHANNEL_SELECT":
                var id = data?["channel_id"]?.GetValue<string>();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        JsonObject? channel = null;
                        if (id != null) channel = (await SendAsync("GET_CHANNEL", new JsonObject { ["channel_id"] = id }))["data"] as JsonObject;
                        await ShowChannelAsync(channel);
                    }
                    catch (Exception ex) { Log.Warn("Discord channel: " + ex.Message); }
                });
                break;
            case "VOICE_SETTINGS_UPDATE":
                ReadSettings(data);
                break;
            case "VOICE_STATE_CREATE":
            case "VOICE_STATE_UPDATE":
                if (Member(data) is { } m) Members = Sorted(Members.Where(x => x.Id != m.Id).Append(m));
                OnUi(() => Changed?.Invoke());
                break;
            case "VOICE_STATE_DELETE":
                var gone = data?["user"]?["id"]?.GetValue<string>();
                Members = Members.Where(x => x.Id != gone).ToList();
                OnUi(() => Changed?.Invoke());
                break;
            case "SPEAKING_START":
            case "SPEAKING_STOP":
                var who = data?["user_id"]?.GetValue<string>();
                var speaking = evt == "SPEAKING_START";
                if (Members.FirstOrDefault(x => x.Id == who) is { } member && member.Speaking != speaking)
                {
                    member.Speaking = speaking;
                    Members = Members.ToList(); // a new list so the widget redraws
                    OnUi(() => Changed?.Invoke());
                }
                break;
        }
    }

    // ------------------------------------------------------------------ the pipe

    async Task<JsonObject> SendAsync(string cmd, JsonObject? args, string? evt = null, TimeSpan? timeout = null)
    {
        var nonce = Guid.NewGuid().ToString();
        var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (pending) pending[nonce] = tcs;
        var message = new JsonObject { ["cmd"] = cmd, ["nonce"] = nonce, ["args"] = args ?? new JsonObject() };
        if (evt != null) message["evt"] = evt;
        try
        {
            await WriteAsync(1, message);
            var reply = await tcs.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(10));
            if (reply["evt"]?.GetValue<string>() == "ERROR")
                throw new Exception(reply["data"]?["message"]?.GetValue<string>() ?? "Discord returned an error.");
            return reply;
        }
        finally { lock (pending) pending.Remove(nonce); }
    }

    async Task WriteAsync(int op, JsonObject payload)
    {
        var p = pipe ?? throw new IOException("Not connected to Discord.");
        var body = Encoding.UTF8.GetBytes(payload.ToJsonString());
        var frame = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(0), op);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, 8);
        await writeLock.WaitAsync();
        try { await p.WriteAsync(frame); await p.FlushAsync(); }
        finally { writeLock.Release(); }
    }

    async Task ReadLoopAsync(CancellationToken token)
    {
        var p = pipe;
        try
        {
            var header = new byte[8];
            while (!token.IsCancellationRequested && p != null)
            {
                await p.ReadExactlyAsync(header, token);
                var op = BinaryPrimitives.ReadInt32LittleEndian(header);
                var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
                if (length < 0 || length > 16 * 1024 * 1024) throw new IOException("Bad message from Discord.");
                var body = new byte[length];
                await p.ReadExactlyAsync(body, token);

                if (op == 2) throw new IOException("Discord closed the connection: " + Encoding.UTF8.GetString(body));
                if (op == 3) { await WriteRawAsync(p, 4, body); continue; } // ping → pong
                if (op != 1) continue;

                var message = JsonNode.Parse(body) as JsonObject;
                if (message == null) continue;
                var cmd = message["cmd"]?.GetValue<string>();
                var evt = message["evt"]?.GetValue<string>();
                var nonce = message["nonce"]?.GetValue<string>();

                if (cmd == "DISPATCH")
                {
                    if (evt == "READY") { lock (pending) if (pending.Remove("READY", out var r)) r.TrySetResult(message); }
                    else if (evt != null) OnEvent(evt, message["data"]);
                    continue;
                }
                TaskCompletionSource<JsonObject>? waiting = null;
                if (nonce != null) lock (pending) pending.TryGetValue(nonce, out waiting);
                waiting?.TrySetResult(message);
            }
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Log.Info("Discord disconnected: " + ex.Message);
            OnUi(() => { if (pipe == p) Disconnect(); });
        }
        catch { }
    }

    async Task WriteRawAsync(Stream p, int op, byte[] body)
    {
        var frame = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(0), op);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, 8);
        await writeLock.WaitAsync();
        try { await p.WriteAsync(frame); await p.FlushAsync(); }
        finally { writeLock.Release(); }
    }

    void SetState(DiscordState state, string error = "")
    {
        State = state;
        Error = error;
        OnUi(() => Changed?.Invoke());
    }

    static void OnUi(Action action)
    {
        var d = Application.Current?.Dispatcher;
        if (d == null) return;
        if (d.CheckAccess()) action();
        else d.InvokeAsync(action);
    }
}
