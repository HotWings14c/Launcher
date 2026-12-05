using System.Windows;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace Launcher;

/// <summary>Borderless full-screen window that shows a dashboard page on another monitor.</summary>
public partial class DisplayWindow : Window
{
    readonly Forms.Screen screen;

    public DisplayWindow(Forms.Screen screen)
    {
        InitializeComponent();
        this.screen = screen;
        PlaceOnScreen();
        Loaded += (_, _) => WindowState = WindowState.Maximized; // fills that monitor, taskbar included
    }

    void PlaceOnScreen()
    {
        // Screen bounds are in pixels; WPF positions windows in 96-dpi units.
        var dpi = VisualTreeHelper.GetDpi(Application.Current.MainWindow ?? this);
        var b = screen.Bounds;
        Left = b.Left / dpi.DpiScaleX;
        Top = b.Top / dpi.DpiScaleY;
        Width = b.Width / dpi.DpiScaleX;
        Height = b.Height / dpi.DpiScaleY;
    }
}
