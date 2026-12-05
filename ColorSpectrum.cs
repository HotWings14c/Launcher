using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Launcher;

/// <summary>
/// A colour picker made of gradients: a rainbow bar picks the hue, and the square above it picks how
/// vivid and how bright. Drag on either one.
/// </summary>
public class ColorSpectrum : StackPanel
{
    const double W = 300, AreaH = 120, BarH = 16;

    readonly Border area, bar;
    readonly Canvas areaCanvas, barCanvas;
    readonly Ellipse areaThumb, barThumb;
    readonly Border preview;
    readonly TextBlock previewText;
    double hue, sat = 0.7, val = 0.9;
    FrameworkElement? dragging;

    /// <summary>While dragging.</summary>
    public event Action<Color>? ColorChanging;
    /// <summary>When the mouse is let go.</summary>
    public event Action<Color>? ColorCommitted;

    public ColorSpectrum()
    {
        Orientation = Orientation.Vertical;

        // Saturation (left → right) and brightness (top → bottom) over the chosen hue.
        areaCanvas = new Canvas { Width = W, Height = AreaH, ClipToBounds = false };
        var whiteFade = new Rectangle
        {
            Width = W, Height = AreaH, RadiusX = 10, RadiusY = 10,
            Fill = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0)
        };
        var blackFade = new Rectangle
        {
            Width = W, Height = AreaH, RadiusX = 10, RadiusY = 10,
            Fill = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90)
        };
        areaThumb = Thumb(16);
        areaCanvas.Children.Add(whiteFade);
        areaCanvas.Children.Add(blackFade);
        areaCanvas.Children.Add(areaThumb);
        area = new Border { Width = W, Height = AreaH, CornerRadius = new CornerRadius(10), Child = areaCanvas, Cursor = Cursors.Cross };

        // Rainbow hue bar.
        var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (int i = 0; i <= 6; i++) rainbow.GradientStops.Add(new GradientStop(FromHsv(i * 60, 1, 1), i / 6.0));
        rainbow.Freeze();
        barCanvas = new Canvas { Width = W, Height = BarH };
        barThumb = Thumb(BarH + 4);
        barCanvas.Children.Add(barThumb);
        bar = new Border
        {
            Width = W, Height = BarH, CornerRadius = new CornerRadius(BarH / 2), Background = rainbow,
            Margin = new Thickness(0, 12, 0, 0), Child = barCanvas, Cursor = Cursors.Hand
        };

        // What you're about to pick.
        preview = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 8, 0) };
        previewText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        previewText.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        var previewRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        previewRow.Children.Add(preview);
        previewRow.Children.Add(previewText);

        Children.Add(area);
        Children.Add(bar);
        Children.Add(previewRow);

        foreach (var target in new FrameworkElement[] { area, bar })
        {
            target.MouseLeftButtonDown += (s, e) => { dragging = (FrameworkElement)s; dragging.CaptureMouse(); Pick(e.GetPosition(dragging)); e.Handled = true; };
            target.MouseMove += (s, e) => { if (dragging == s && e.LeftButton == MouseButtonState.Pressed) Pick(e.GetPosition(dragging)); };
            target.MouseLeftButtonUp += (s, e) =>
            {
                if (dragging != s) return;
                dragging.ReleaseMouseCapture();
                dragging = null;
                ColorCommitted?.Invoke(Current);
            };
            target.LostMouseCapture += (s, _) => { if (dragging == s) dragging = null; };
        }
        Update();
    }

    static Ellipse Thumb(double size)
    {
        var e = new Ellipse
        {
            Width = size, Height = size, Stroke = Brushes.White, StrokeThickness = 2.5, IsHitTestVisible = false,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = 0.6 }
        };
        return e;
    }

    public Color Current => FromHsv(hue, sat, val);

    /// <summary>Moves the markers to a colour without raising any events.</summary>
    public void SetColor(Color c)
    {
        if (dragging != null) return;
        (hue, sat, val) = ToHsv(c, hue);
        Update();
    }

    void Pick(Point p)
    {
        if (dragging == bar) hue = Math.Clamp(p.X / W, 0, 1) * 359.9;
        else
        {
            sat = Math.Clamp(p.X / W, 0, 1);
            val = Math.Clamp(1 - p.Y / AreaH, 0, 1);
        }
        Update();
        ColorChanging?.Invoke(Current);
    }

    void Update()
    {
        area.Background = new SolidColorBrush(FromHsv(hue, 1, 1));
        Canvas.SetLeft(areaThumb, sat * W - areaThumb.Width / 2);
        Canvas.SetTop(areaThumb, (1 - val) * AreaH - areaThumb.Height / 2);
        Canvas.SetLeft(barThumb, hue / 360 * W - barThumb.Width / 2);
        Canvas.SetTop(barThumb, -2);
        barThumb.Fill = new SolidColorBrush(FromHsv(hue, 1, 1));
        areaThumb.Fill = new SolidColorBrush(Current);
        preview.Background = new SolidColorBrush(Current);
        var c = Current;
        previewText.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}  ·  drag the gradient to pick any colour";
    }

    public static Color FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double k(double n) { var x = (n + h / 60) % 6; return v - v * s * Math.Max(0, Math.Min(x, Math.Min(4 - x, 1))); }
        return Color.FromRgb((byte)Math.Round(k(5) * 255), (byte)Math.Round(k(3) * 255), (byte)Math.Round(k(1) * 255));
    }

    /// <summary>Hue, saturation and brightness. Greys keep the previous hue so the bar marker doesn't jump.</summary>
    static (double H, double S, double V) ToHsv(Color c, double fallbackHue)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = d == 0 ? fallbackHue
                 : max == r ? 60 * (((g - b) / d) % 6)
                 : max == g ? 60 * ((b - r) / d + 2)
                 : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        return (h, max == 0 ? 0 : d / max, max);
    }
}
