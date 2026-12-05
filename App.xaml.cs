using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace Launcher;

public partial class App : System.Windows.Application
{
    // Names are per Windows session, so each user gets their own Launcher.
    const string MutexName = "Launcher.SingleInstance.7C5CFF";
    const string ShowEventName = "Launcher.ShowWindow.7C5CFF";
    const string ExitEventName = "Launcher.Exit.7C5CFF";
    const string AddEventName = "Launcher.Add.7C5CFF";

    /// <summary>Start straight into the tray (used when restarting after an update).</summary>
    public const string HiddenArgument = "--hidden";

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>Start a fresh copy once this one has quit (after restoring a backup).</summary>
    public static bool RestartAfterExit { get; set; }

    Mutex? mutex;
    bool ownsMutex;
    EventWaitHandle? showEvent, exitEvent, addEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        mutex = new Mutex(true, MutexName, out ownsMutex);
        // "Add to Launcher" from File Explorer starts us with --add <path>.
        var pathsToAdd = ExplorerMenu.PathsFrom(e.Args);

        if (!ownsMutex && pathsToAdd.Length > 0)
        {
            // Hand the paths to the Launcher that's already running, then quit.
            ExplorerMenu.QueueForRunningCopy(pathsToAdd);
            AllowSetForegroundWindow(-1);
            Signal(AddEventName);
            Shutdown();
            return;
        }

        if (!ownsMutex)
        {
            // A test run from Visual Studio takes over from the installed copy, so the two never
            // overwrite each other's saved data. A freshly installed copy takes over from an older one too.
#if DEBUG
            var takeOver = true;
#else
            var takeOver = Program.JustInstalled;
#endif
            if (takeOver)
            {
                Signal(ExitEventName);
                try { ownsMutex = mutex.WaitOne(TimeSpan.FromSeconds(8)); }
                catch (AbandonedMutexException) { ownsMutex = true; }
            }
            if (!ownsMutex)
            {
                // Launcher is already running: ask it to come forward, then quit.
                AllowSetForegroundWindow(-1); // ASFW_ANY
                Signal(ShowEventName);
                Shutdown();
                return;
            }
        }

        Log.Hook(this);
        Log.Info($"Started {typeof(App).Assembly.GetName().Version} {string.Join(' ', e.Args)}");

        showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
        addEvent = new EventWaitHandle(false, EventResetMode.AutoReset, AddEventName);
        base.OnStartup(e);

        var window = new MainWindow();
        MainWindow = window;

        // When Windows starts us at sign-in, wait in the tray if that's what the user chose.
        var startedByWindows = e.Args.Contains(StartupManager.TrayArgument, StringComparer.OrdinalIgnoreCase);
        // After a background update the Launcher comes back the way it was: hidden in the tray.
        var restartedHidden = e.Args.Contains(HiddenArgument, StringComparer.OrdinalIgnoreCase);
        if ((startedByWindows && window.StartHiddenAtLogin) || restartedHidden) window.StartInTray();
        else window.Show();

        // Anything passed in from File Explorer (or queued by a copy that started at the same moment).
        if (pathsToAdd.Length > 0) ExplorerMenu.QueueForRunningCopy(pathsToAdd);
        Dispatcher.InvokeAsync(window.AddQueuedPaths, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

        var listener = new Thread(() =>
        {
            var handles = new WaitHandle[] { showEvent, exitEvent, addEvent };
            while (true)
            {
                var which = WaitHandle.WaitAny(handles);
                if (which == 0) Dispatcher.InvokeAsync(window.ShowFromTray);
                else if (which == 2) Dispatcher.InvokeAsync(window.AddQueuedPaths);
                else { Dispatcher.InvokeAsync(window.ExitApp); break; }
            }
        }) { IsBackground = true, Name = "Instance listener" };
        listener.Start();

        SessionEnding += (_, _) => window.ExitApp();
    }

    static void Signal(string name)
    {
        try
        {
            using var handle = EventWaitHandle.OpenExisting(name);
            handle.Set();
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (ownsMutex) { try { mutex?.ReleaseMutex(); } catch { } }
        mutex?.Dispose();
        if (RestartAfterExit && Environment.ProcessPath is { } exe)
        {
            try { System.Diagnostics.Process.Start(exe)?.Dispose(); }
            catch (Exception ex) { Log.Error("Restart", ex); }
        }
        base.OnExit(e);
    }
}
