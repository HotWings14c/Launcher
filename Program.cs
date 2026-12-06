using Velopack;

namespace Launcher;

/// <summary>
/// The real entry point. Velopack has to run before anything else so it can handle install,
/// update and uninstall steps (it quits straight away when it's doing one of those).
/// </summary>
public static class Program
{
    /// <summary>True the first time this copy runs after Setup.exe installed it.</summary>
    public static bool JustInstalled { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build()
            // Keep "Start with Windows" pointing at the installed copy (it may still point at an older one).
            .OnAfterInstallFastCallback(_ => { if (StartupManager.IsEnabled) StartupManager.Enable(); })
            .OnAfterUpdateFastCallback(_ => { if (StartupManager.IsEnabled) StartupManager.Enable(); })
            .OnBeforeUninstallFastCallback(_ =>
            {
                if (StartupManager.PointsAtThisCopy) StartupManager.Disable();
                ExplorerMenu.Unregister();
                Browsers.UnregisterProtocol();
            })
            .OnFirstRun(_ => JustInstalled = true)
            .Run();

        // Programs we start inherit our working folder. If that's the install folder, anything still running
        // (a browser, a game) keeps it locked and the updater can't replace it, so work from the user's folder.
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); }
        catch { }

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
