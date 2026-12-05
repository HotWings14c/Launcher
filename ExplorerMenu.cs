using Microsoft.Win32;

namespace Launcher;

/// <summary>
/// Adds "Add to Launcher" to File Explorer's right-click menu for files, shortcuts and folders.
/// It's a per-user setting (no admin needed). On Windows 11 it appears under "Show more options".
/// </summary>
public static class ExplorerMenu
{
    const string Verb = "Launcher.AddToLauncher";
    public const string AddArgument = "--add";

    static readonly string[] Roots = { @"Software\Classes\*\shell", @"Software\Classes\Directory\shell" };

    static string ExePath => Environment.ProcessPath ?? "";

    public static bool IsRegistered
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"{Roots[0]}\{Verb}\command");
            return key?.GetValue(null) is string;
        }
    }

    /// <summary>Adds the menu item, pointing at this copy of the Launcher.</summary>
    public static void Register()
    {
        try
        {
            foreach (var root in Roots)
            {
                using var verb = Registry.CurrentUser.CreateSubKey($@"{root}\{Verb}");
                verb.SetValue(null, "Add to Launcher");
                verb.SetValue("Icon", $"\"{ExePath}\",0");
                using var command = verb.CreateSubKey("command");
                command.SetValue(null, $"\"{ExePath}\" {AddArgument} \"%1\"");
            }
        }
        catch { }
    }

    public static void Unregister()
    {
        try
        {
            foreach (var root in Roots)
                Registry.CurrentUser.DeleteSubKeyTree($@"{root}\{Verb}", throwOnMissingSubKey: false);
        }
        catch { }
    }

    /// <summary>The paths given after --add on the command line, if any.</summary>
    public static string[] PathsFrom(string[] args)
    {
        var i = Array.FindIndex(args, a => a.Equals(AddArgument, StringComparison.OrdinalIgnoreCase));
        return i < 0 ? Array.Empty<string>() : args.Skip(i + 1).Where(a => a.Length > 0).ToArray();
    }

    // ----- handing paths to the Launcher that's already running

    static string PendingFile => System.IO.Path.Combine(Storage.Folder, "pending-adds.txt");

    /// <summary>Leaves paths for the running Launcher to pick up (several Explorer clicks can arrive at once).</summary>
    public static void QueueForRunningCopy(IEnumerable<string> paths)
    {
        System.IO.Directory.CreateDirectory(Storage.Folder);
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try { System.IO.File.AppendAllLines(PendingFile, paths); return; }
            catch (System.IO.IOException) { Thread.Sleep(50); }
        }
    }

    /// <summary>Takes (and clears) any paths left by other copies.</summary>
    public static string[] TakeQueued()
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                if (!System.IO.File.Exists(PendingFile)) return Array.Empty<string>();
                var lines = System.IO.File.ReadAllLines(PendingFile);
                System.IO.File.Delete(PendingFile);
                return lines.Where(l => l.Trim().Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
            catch (System.IO.IOException) { Thread.Sleep(50); }
        }
        return Array.Empty<string>();
    }
}
