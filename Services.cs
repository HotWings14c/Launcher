using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media;

namespace Launcher;

// ======================================================================= Weather (Open-Meteo, free, no key)

public record WeatherDay(DateTime Date, int Code, double High, double Low);
public record WeatherResult(double Temperature, int Code, double High, double Low, double Humidity, double Wind, List<WeatherDay> Days);

public static class WeatherService
{
    static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(12) };

    /// <summary>Looks up a city by name. Returns a display name and coordinates, or null.</summary>
    public static async Task<(string Name, double Lat, double Lon)?> FindCityAsync(string query)
    {
        var url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(query)}&count=1&language=en&format=json";
        using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
        if (!doc.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0) return null;
        var r = results[0];
        var name = r.GetProperty("name").GetString() ?? query;
        var region = r.TryGetProperty("admin1", out var a) ? a.GetString()
                   : r.TryGetProperty("country", out var c) ? c.GetString() : null;
        return (region != null ? $"{name}, {region}" : name, r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble());
    }

    public static async Task<WeatherResult?> GetAsync(double lat, double lon, bool celsius)
    {
        try
        {
            var url = string.Format(CultureInfo.InvariantCulture,
                "https://api.open-meteo.com/v1/forecast?latitude={0}&longitude={1}" +
                "&current=temperature_2m,relative_humidity_2m,weather_code,wind_speed_10m" +
                "&daily=weather_code,temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=6{2}",
                lat, lon, celsius ? "" : "&temperature_unit=fahrenheit&wind_speed_unit=mph");
            using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
            var cur = doc.RootElement.GetProperty("current");
            var daily = doc.RootElement.GetProperty("daily");
            var times = daily.GetProperty("time");
            var codes = daily.GetProperty("weather_code");
            var highs = daily.GetProperty("temperature_2m_max");
            var lows = daily.GetProperty("temperature_2m_min");
            var days = new List<WeatherDay>();
            for (int i = 0; i < times.GetArrayLength(); i++)
                days.Add(new WeatherDay(DateTime.Parse(times[i].GetString()!, CultureInfo.InvariantCulture),
                    codes[i].GetInt32(), highs[i].GetDouble(), lows[i].GetDouble()));
            return new WeatherResult(cur.GetProperty("temperature_2m").GetDouble(), cur.GetProperty("weather_code").GetInt32(),
                days.Count > 0 ? days[0].High : 0, days.Count > 0 ? days[0].Low : 0,
                cur.GetProperty("relative_humidity_2m").GetDouble(), cur.GetProperty("wind_speed_10m").GetDouble(), days);
        }
        catch { return null; }
    }

    public static string Icon(int code) => code switch
    {
        0 => "☀",
        1 or 2 => "⛅",
        3 => "☁",
        45 or 48 => "🌫",
        >= 51 and <= 67 => "🌧",
        >= 71 and <= 77 => "❄",
        >= 80 and <= 82 => "🌦",
        85 or 86 => "🌨",
        >= 95 => "⛈",
        _ => "☁"
    };

    public static string Describe(int code) => code switch
    {
        0 => "Clear",
        1 => "Mostly clear",
        2 => "Partly cloudy",
        3 => "Cloudy",
        45 or 48 => "Fog",
        >= 51 and <= 57 => "Drizzle",
        >= 61 and <= 67 => "Rain",
        >= 71 and <= 77 => "Snow",
        >= 80 and <= 82 => "Showers",
        85 or 86 => "Snow showers",
        >= 95 => "Thunderstorm",
        _ => "—"
    };
}

// ======================================================================= Network speed

public sealed class NetworkMonitor
{
    long lastRx, lastTx;
    DateTime lastTime;
    readonly Queue<double> history = new();

    public double DownBytesPerSec { get; private set; }
    public double UpBytesPerSec { get; private set; }
    public IReadOnlyList<double> DownHistoryPercent { get; private set; } = Array.Empty<double>();

    public void Sample()
    {
        long rx = 0, tx = 0;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var s = ni.GetIPStatistics();
                rx += s.BytesReceived;
                tx += s.BytesSent;
            }
        }
        catch { return; }

        var now = DateTime.UtcNow;
        if (lastTime != default)
        {
            var secs = Math.Max(0.2, (now - lastTime).TotalSeconds);
            DownBytesPerSec = Math.Max(0, (rx - lastRx) / secs);
            UpBytesPerSec = Math.Max(0, (tx - lastTx) / secs);
            history.Enqueue(DownBytesPerSec);
            while (history.Count > 40) history.Dequeue();
            var peak = Math.Max(1, history.Max());
            DownHistoryPercent = history.Select(v => v * 100 / peak).ToArray();
        }
        lastRx = rx; lastTx = tx; lastTime = now;
    }

    /// <summary>Speed in bits per second, the way internet plans are measured.</summary>
    public static string Format(double bytesPerSec)
    {
        var bits = bytesPerSec * 8;
        return bits >= 1e9 ? $"{bits / 1e9:0.0} Gbps"
             : bits >= 1e6 ? $"{bits / 1e6:0.0} Mbps"
             : $"{bits / 1e3:0} kbps";
    }
}

// ======================================================================= Volume mixer (Windows Core Audio)

public class MixerRow : INotifyPropertyChanged
{
    double volume;
    bool muted;

    public required string Key { get; init; }
    public string Name { get; set; } = "";
    public ImageSource? Icon { get; set; }
    public bool IsMaster { get; init; }
    internal List<AudioMixer.ISimpleAudioVolume> Sessions { get; set; } = new();

    /// <summary>0–100. Setting it changes the app's volume.</summary>
    public double Volume
    {
        get => volume;
        set
        {
            if (Math.Abs(volume - value) < 0.01) return;
            volume = value;
            PropertyChanged?.Invoke(this, new(nameof(Volume)));
            AudioMixer.SetVolume(this, (float)(value / 100));
        }
    }

    public bool Muted
    {
        get => muted;
        set
        {
            if (muted == value) return;
            muted = value;
            PropertyChanged?.Invoke(this, new(nameof(Muted)));
            PropertyChanged?.Invoke(this, new(nameof(MuteGlyph)));
            AudioMixer.SetMute(this, value);
        }
    }

    public string MuteGlyph => Muted ? "" : "";

    internal void Init(double v, bool m) { volume = v; muted = m; }

    public void Refresh(MixerRow fresh)
    {
        Sessions = fresh.Sessions;
        if (Math.Abs(volume - fresh.volume) > 0.5) { volume = fresh.volume; PropertyChanged?.Invoke(this, new(nameof(Volume))); }
        if (muted != fresh.muted) { muted = fresh.muted; PropertyChanged?.Invoke(this, new(nameof(Muted))); PropertyChanged?.Invoke(this, new(nameof(MuteGlyph))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public static class AudioMixer
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid context);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid context);
        [PreserveSig] int GetGroupingParam(out Guid param);
        [PreserveSig] int SetGroupingParam(ref Guid param, ref Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(bool optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute(bool mute, ref Guid context);
        [PreserveSig] int GetMute(out bool mute);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float db, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute(bool mute, ref Guid context);
        [PreserveSig] int GetMute(out bool mute);
    }

    const int CLSCTX_ALL = 23;
    static Guid context = Guid.Empty;
    static IAudioEndpointVolume? endpoint;
    static readonly Dictionary<uint, (string Name, ImageSource? Icon)> processCache = new();

    static IMMDevice? DefaultDevice()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        return enumerator.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out var device) == 0 ? device : null;
    }

    /// <summary>Reads the master volume and every app that has an audio session.</summary>
    public static List<MixerRow> Read()
    {
        var rows = new List<MixerRow>();
        try
        {
            var device = DefaultDevice();
            if (device == null) return rows;

            var epId = typeof(IAudioEndpointVolume).GUID;
            if (device.Activate(ref epId, CLSCTX_ALL, IntPtr.Zero, out var ep) == 0 && ep is IAudioEndpointVolume ev)
            {
                endpoint = ev;
                ev.GetMasterVolumeLevelScalar(out var level);
                ev.GetMute(out var mute);
                var master = new MixerRow { Key = "*master", Name = "Master volume", IsMaster = true };
                master.Init(level * 100, mute);
                rows.Add(master);
            }

            var smId = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref smId, CLSCTX_ALL, IntPtr.Zero, out var sm) != 0 || sm is not IAudioSessionManager2 manager) return rows;
            if (manager.GetSessionEnumerator(out var sessions) != 0) return rows;
            sessions.GetCount(out var count);

            var byName = new Dictionary<string, MixerRow>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < count; i++)
            {
                if (sessions.GetSession(i, out var session) != 0 || session == null) continue;
                session.GetState(out var state);
                if (state == 2) continue; // expired
                if (session is not ISimpleAudioVolume volume) continue;

                string name;
                ImageSource? icon = null;
                if (session.IsSystemSoundsSession() == 0) name = "System sounds";
                else
                {
                    session.GetProcessId(out var pid);
                    (name, icon) = Describe(pid);
                    if (name.Length == 0) continue;
                }

                volume.GetMasterVolume(out var level);
                volume.GetMute(out var mute);
                if (!byName.TryGetValue(name, out var row))
                {
                    row = new MixerRow { Key = name.ToLowerInvariant(), Name = name, Icon = icon };
                    row.Init(level * 100, mute);
                    byName[name] = row;
                }
                row.Sessions.Add(volume);
            }
            rows.AddRange(byName.Values.OrderBy(r => r.Name == "System sounds" ? 1 : 0).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase));
        }
        catch { }
        return rows;
    }

    static (string Name, ImageSource? Icon) Describe(uint pid)
    {
        if (processCache.TryGetValue(pid, out var cached)) return cached;
        var result = ("", (ImageSource?)null);
        try
        {
            using var p = Process.GetProcessById((int)pid);
            var name = p.ProcessName;
            ImageSource? icon = null;
            try
            {
                var path = p.MainModule?.FileName;
                if (path != null)
                {
                    var desc = FileVersionInfo.GetVersionInfo(path).FileDescription;
                    if (!string.IsNullOrWhiteSpace(desc) && desc.Length <= 32) name = desc.Trim();
                    icon = IconHelper.GetIcon(path);
                }
            }
            catch { /* protected process: name only */ }
            result = (name, icon);
        }
        catch { }
        processCache[pid] = result;
        return result;
    }

    public static void SetVolume(MixerRow row, float level)
    {
        try
        {
            if (row.IsMaster) endpoint?.SetMasterVolumeLevelScalar(Math.Clamp(level, 0, 1), ref context);
            else foreach (var s in row.Sessions) s.SetMasterVolume(Math.Clamp(level, 0, 1), ref context);
        }
        catch { }
    }

    public static void SetMute(MixerRow row, bool mute)
    {
        try
        {
            if (row.IsMaster) endpoint?.SetMute(mute, ref context);
            else foreach (var s in row.Sessions) s.SetMute(mute, ref context);
        }
        catch { }
    }
}
