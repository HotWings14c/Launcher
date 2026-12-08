using Velopack;
using Velopack.Sources;

namespace Launcher;

/// <summary>
/// Checks GitHub Releases for a newer Launcher, downloads it in the background,
/// and installs it when the app restarts. Only works in a copy installed by Setup.exe.
/// </summary>
public sealed class UpdateService
{
    /// <summary>Where releases are published (a public GitHub repository).</summary>
    public const string RepoUrl = "https://github.com/HotWings14c/Launcher";

    readonly UpdateManager? manager;
    UpdateInfo? ready;
    bool busy;

    /// <summary>Raised on the UI thread whenever the status changes.</summary>
    public event Action? Changed;

    public UpdateService()
    {
        try { manager = new UpdateManager(new GithubSource(RepoUrl, null, false)); }
        catch { manager = null; }
        Status = IsInstalled
            ? "Checks GitHub for new versions and installs them automatically."
            : "Updates work in the installed copy (from Setup.exe), not in test builds.";
    }

    public bool IsInstalled => manager?.IsInstalled == true;
    public bool UpdateReady => ready != null;
    public bool Busy => busy;
    /// <summary>When the last check started, so opening the window doesn't check again every time.</summary>
    public DateTime LastChecked { get; private set; }
    public string Status { get; private set; }

    public string Version =>
        manager?.CurrentVersion?.ToString()
        ?? typeof(UpdateService).Assembly.GetName().Version?.ToString(3)
        ?? "";

    public string? ReadyVersion => ready?.TargetFullRelease.Version.ToString();

    /// <summary>Looks for a newer release and downloads it. Safe to call often.</summary>
    public async Task CheckAsync(bool manual)
    {
        if (manager == null || !IsInstalled || busy || ready != null) return;
        busy = true;
        LastChecked = DateTime.Now;
        Status = "Checking for updates…";
        Changed?.Invoke();
        try
        {
            var info = await manager.CheckForUpdatesAsync();
            if (info == null)
            {
                Status = $"You have the latest version. Checked at {DateTime.Now:t}.";
            }
            else
            {
                Status = $"Downloading version {info.TargetFullRelease.Version}…";
                Changed?.Invoke();
                await manager.DownloadUpdatesAsync(info);
                ready = info;
                Status = $"Version {info.TargetFullRelease.Version} is ready. EDASH restarts to install it.";
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Update check: " + ex.Message);
            Status = manual ? $"Couldn't check for updates: {ex.Message}" : "Couldn't reach GitHub. It will try again later.";
        }
        finally
        {
            busy = false;
            Changed?.Invoke();
        }
    }

    /// <summary>Closes the app, installs the downloaded version and starts it again.</summary>
    public void ApplyAndRestart(bool hidden)
    {
        if (manager == null || ready == null) return;
        manager.ApplyUpdatesAndRestart(ready.TargetFullRelease, hidden ? new[] { App.HiddenArgument } : null);
    }

    /// <summary>Installs the downloaded version after the app has quit, without restarting it.</summary>
    /// <summary>
    /// Installs a downloaded update once we've quit. Returns true when the updater will also start EDASH
    /// again afterwards (asked for with <paramref name="restart"/>), so the caller shouldn't start it itself:
    /// the updater closes any copy that's running while it works.
    /// </summary>
    public bool ApplyAfterExit(bool restart = false)
    {
        if (manager == null || ready == null) return false;
        try
        {
            manager.WaitExitThenApplyUpdates(ready.TargetFullRelease, silent: true, restart: restart);
            Log.Info($"Update {ready.TargetFullRelease.Version} will be installed on exit (restart: {restart})");
            return restart;
        }
        catch (Exception ex)
        {
            Log.Error("Apply update on exit", ex);
            return false;
        }
    }
}
