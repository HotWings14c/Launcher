using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Launcher;

/// <summary>The notification-area icon, with a dark menu listing your favorites.</summary>
sealed class TrayIcon : IDisposable
{
    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);

    readonly Forms.NotifyIcon icon;
    readonly MainWindow window;

    public TrayIcon(MainWindow window)
    {
        this.window = window;
        icon = new Forms.NotifyIcon
        {
            Text = "Launcher",
            Icon = LoadIcon(),
            Visible = true
        };
        icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) window.ToggleVisibility();
        };
        icon.MouseUp += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Right) ShowMenu();
        };
    }

    static System.Drawing.Icon LoadIcon()
    {
        try
        {
            var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"))?.Stream;
            if (stream != null) return new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
        }
        catch { }
        return System.Drawing.SystemIcons.Application;
    }

    public void SetTooltip(string text) => icon.Text = text.Length > 63 ? text[..63] : text;

    public void ShowHint(string title, string text) => icon.ShowBalloonTip(4000, title, text, Forms.ToolTipIcon.None);

    void ShowMenu()
    {
        var menu = new ContextMenu();

        var favorites = window.FavoriteEntries().ToList();
        foreach (var fav in favorites)
        {
            var item = new MenuItem { Header = fav.Name, Tag = "" };
            item.Click += (_, _) => window.LaunchEntry(fav);
            menu.Items.Add(item);
        }
        if (favorites.Count > 0) menu.Items.Add(Separator());

        var open = new MenuItem { Header = "Open Launcher", Tag = "", FontWeight = FontWeights.SemiBold };
        open.Click += (_, _) => window.ShowFromTray();
        menu.Items.Add(open);
        var hotkey = new MenuItem { Header = $"Change hotkey…  ({window.HotkeyText})", Tag = "\uE765" };
        hotkey.Click += (_, _) => window.ChangeHotkey();
        menu.Items.Add(hotkey);
        menu.Items.Add(Separator());
        var exit = new MenuItem { Header = "Exit", Tag = "" };
        exit.Click += (_, _) => window.ExitApp();
        menu.Items.Add(exit);

        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;

        // Without this the menu won't close when you click somewhere else.
        if (PresentationSource.FromVisual(menu) is HwndSource source)
            SetForegroundWindow(source.Handle);
    }

    static Separator Separator() =>
        new() { Style = (Style)System.Windows.Application.Current.FindResource("MenuSeparator") };

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
    }
}
