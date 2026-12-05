using System.Windows;
using System.Windows.Input;

namespace Launcher;

/// <summary>Records a new global hotkey.</summary>
public partial class HotkeyDialog : Window
{
    public uint Modifiers { get; private set; }
    public uint VirtualKey { get; private set; }

    public HotkeyDialog(uint modifiers, uint virtualKey, string? title = null, string? description = null)
    {
        InitializeComponent();
        Modifiers = modifiers;
        VirtualKey = virtualKey;
        if (title != null) TitleText.Text = title;
        if (description != null) DescText.Text = description;
        KeysText.Text = virtualKey == 0 ? "…" : Hotkey.Format(modifiers, virtualKey);
        HintText.Text = virtualKey == 0 ? "Press the keys" : "Current keys";
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        uint mods = 0;
        if (Keyboard.IsKeyDown(Key.LeftCtrl) || Keyboard.IsKeyDown(Key.RightCtrl)) mods |= Hotkey.Control;
        if (Keyboard.IsKeyDown(Key.LeftAlt) || Keyboard.IsKeyDown(Key.RightAlt)) mods |= Hotkey.Alt;
        if (Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift)) mods |= Hotkey.Shift;
        if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) mods |= Hotkey.Win;

        if (key == Key.Escape && mods == 0) { DialogResult = false; return; }

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
                   Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            KeysText.Text = Hotkey.Format(mods, 0) + " …";
            HintText.Text = "Now press a key";
            return;
        }

        if ((mods & (Hotkey.Control | Hotkey.Alt | Hotkey.Win)) == 0)
        {
            KeysText.Text = Hotkey.Format(mods, (uint)KeyInterop.VirtualKeyFromKey(key));
            HintText.Text = "Add Ctrl, Alt or the Windows key";
            return;
        }

        Modifiers = mods;
        VirtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
        KeysText.Text = Hotkey.Format(Modifiers, VirtualKey);
        HintText.Text = "Click Save to use this";
    }

    void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => DragMove();
    void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}

public static class Hotkey
{
    public const uint Alt = 0x1, Control = 0x2, Shift = 0x4, Win = 0x8, NoRepeat = 0x4000;

    public static string Format(uint modifiers, uint virtualKey)
    {
        var parts = new List<string>();
        if ((modifiers & Control) != 0) parts.Add("Ctrl");
        if ((modifiers & Alt) != 0) parts.Add("Alt");
        if ((modifiers & Shift) != 0) parts.Add("Shift");
        if ((modifiers & Win) != 0) parts.Add("Win");
        if (virtualKey != 0)
        {
            var key = KeyInterop.KeyFromVirtualKey((int)virtualKey);
            parts.Add(key switch
            {
                >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
                Key.Oem3 => "`",
                Key.Return => "Enter",
                _ => key.ToString()
            });
        }
        return string.Join(" + ", parts);
    }
}
