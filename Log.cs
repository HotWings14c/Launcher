using System.IO;
using System.Text;
using System.Windows;

namespace Launcher;

/// <summary>
/// A small error log (%APPDATA%\Launcher\logs\launcher.log) and the "Report a problem" file built from it.
/// Nothing leaves the PC unless you send the report yourself.
/// </summary>
public static class Log
{
    public static string Folder => Path.Combine(Storage.Folder, "logs");
    public static string FilePath => Path.Combine(Folder, "launcher.log");
    static readonly object gate = new();

    public static void Info(string message) => Write("INFO ", message);
    public static void Warn(string message) => Write("WARN ", message);
    public static void Error(string context, Exception ex) => Write("ERROR", $"{context}: {ex}");

    static void Write(string level, string message)
    {
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(Folder);
                // Keep it small: roll over to launcher.log.old at about 1 MB.
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > 1_000_000)
                {
                    File.Copy(FilePath, FilePath + ".old", overwrite: true);
                    File.Delete(FilePath);
                }
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch { /* logging must never break the app */ }
    }

    /// <summary>Catches anything that would otherwise crash the app, logs it, and keeps going where possible.</summary>
    public static void Hook(Application app)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) Error("Crash", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Error("Background task", e.Exception);
            e.SetObserved();
        };
        app.DispatcherUnhandledException += (_, e) =>
        {
            Error("Unexpected error", e.Exception);
            e.Handled = true; // keep running
            if (app.MainWindow is MainWindow window)
                window.ShowToast("Something went wrong, but the Launcher kept running. Details are in Settings → Report a problem.");
        };
    }

    /// <summary>Writes a report (version, system, setup summary and recent log) to the desktop and returns its path.</summary>
    public static string WriteReport(string summary)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Launcher problem report");
        sb.AppendLine($"Created: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Launcher: {typeof(Log).Assembly.GetName().Version}");
        sb.AppendLine($"Windows: {Environment.OSVersion.VersionString}");
        sb.AppendLine($".NET: {Environment.Version}");
        sb.AppendLine($"Screens: {string.Join(", ", System.Windows.Forms.Screen.AllScreens.Select(s => $"{s.Bounds.Width}x{s.Bounds.Height}{(s.Primary ? " (main)" : "")}"))}");
        sb.AppendLine();
        sb.AppendLine("Setup");
        sb.AppendLine(summary);
        sb.AppendLine();
        sb.AppendLine("Recent log (newest last)");
        sb.AppendLine("------------------------");
        try
        {
            lock (gate)
            {
                if (File.Exists(FilePath))
                    foreach (var line in File.ReadLines(FilePath).TakeLast(400)) sb.AppendLine(line);
                else sb.AppendLine("(no log entries yet)");
            }
        }
        catch (Exception ex) { sb.AppendLine($"(couldn't read the log: {ex.Message})"); }

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var path = Path.Combine(desktop, $"Launcher problem report {DateTime.Now:yyyy-MM-dd HHmm}.txt");
        File.WriteAllText(path, sb.ToString());
        return path;
    }
}
