using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Control;

namespace Launcher;

/// <summary>
/// Reads what Windows is currently playing (the same info as the volume flyout) and controls it.
/// Falls back to the keyboard media keys if nothing reports a session.
/// </summary>
public sealed class MediaService
{
    [DllImport("user32.dll")]
    static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extraInfo);

    const byte VK_MEDIA_NEXT = 0xB0, VK_MEDIA_PREV = 0xB1, VK_MEDIA_PLAY_PAUSE = 0xB3;
    const uint KEYEVENTF_KEYUP = 0x2;

    GlobalSystemMediaTransportControlsSessionManager? manager;
    GlobalSystemMediaTransportControlsSession? session;

    public event Action? Changed;

    public bool HasSession { get; private set; }
    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public string Source { get; private set; } = "";
    public bool IsPlaying { get; private set; }
    public ImageSource? Art { get; private set; }

    public async Task InitAsync()
    {
        try
        {
            manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            manager.CurrentSessionChanged += (_, _) => _ = HookAndRefreshAsync();
            await HookAndRefreshAsync();
        }
        catch { /* media info unavailable; buttons still send media keys */ }
    }

    async Task HookAndRefreshAsync()
    {
        var next = manager?.GetCurrentSession();
        if (!ReferenceEquals(next, session))
        {
            if (session != null)
            {
                session.MediaPropertiesChanged -= OnMediaChanged;
                session.PlaybackInfoChanged -= OnPlaybackChanged;
            }
            session = next;
            if (session != null)
            {
                session.MediaPropertiesChanged += OnMediaChanged;
                session.PlaybackInfoChanged += OnPlaybackChanged;
            }
        }
        await RefreshAsync();
    }

    void OnMediaChanged(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => _ = RefreshAsync();
    void OnPlaybackChanged(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => _ = RefreshAsync();

    async Task RefreshAsync()
    {
        try
        {
            var s = session;
            if (s == null)
            {
                HasSession = false; Title = ""; Artist = ""; Source = ""; IsPlaying = false; Art = null;
            }
            else
            {
                var props = await s.TryGetMediaPropertiesAsync();
                HasSession = true;
                Title = props?.Title ?? "";
                Artist = props?.Artist ?? "";
                Source = FriendlySource(s.SourceAppUserModelId);
                IsPlaying = s.GetPlaybackInfo()?.PlaybackStatus ==
                            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                Art = props?.Thumbnail != null ? await LoadArtAsync(props.Thumbnail) : null;
            }
        }
        catch { }
        Changed?.Invoke();
    }

    static async Task<ImageSource?> LoadArtAsync(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        try
        {
            using var winStream = await reference.OpenReadAsync();
            using var input = winStream.AsStreamForRead();
            var memory = new MemoryStream();
            await input.CopyToAsync(memory);
            memory.Position = 0;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = memory;
            bitmap.DecodePixelWidth = 160;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch { return null; }
    }

    static string FriendlySource(string id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        var name = id.Split('!')[0];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        var underscore = name.IndexOf('_');
        if (underscore > 0) name = name[..underscore];      // packaged apps: Name_publisherid
        var dot = name.LastIndexOf('.');
        if (dot >= 0 && dot < name.Length - 1) name = name[(dot + 1)..]; // SpotifyAB.SpotifyMusic -> SpotifyMusic
        // Browsers like Zen and Firefox report a hex ID instead of a name.
        if (name.Length >= 8 && name.All(Uri.IsHexDigit)) return "Browser";
        return name;
    }

    public async Task PlayPauseAsync()
    {
        if (session != null && await Try(() => session.TryTogglePlayPauseAsync().AsTask())) return;
        Press(VK_MEDIA_PLAY_PAUSE);
    }

    public async Task NextAsync()
    {
        if (session != null && await Try(() => session.TrySkipNextAsync().AsTask())) return;
        Press(VK_MEDIA_NEXT);
    }

    public async Task PreviousAsync()
    {
        if (session != null && await Try(() => session.TrySkipPreviousAsync().AsTask())) return;
        Press(VK_MEDIA_PREV);
    }

    static async Task<bool> Try(Func<Task<bool>> action)
    {
        try { return await action(); } catch { return false; }
    }

    static void Press(byte vk)
    {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }
}
