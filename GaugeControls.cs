using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Launcher;

/// <summary>A round gauge: a 270° arc (or a full ring) filled to the value, with the number in the middle.</summary>
public class Gauge : FrameworkElement
{
    static readonly Brush Green = Frozen("#43C94F"), Yellow = Frozen("#F4C542"), Red = Frozen("#F2553D");

    static Brush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    static DependencyProperty Prop<T>(string name, T fallback) =>
        DependencyProperty.Register(name, typeof(T), typeof(Gauge),
            new FrameworkPropertyMetadata(fallback, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ValueProperty = Prop<double?>(nameof(Value), null);
    public static readonly DependencyProperty MaximumProperty = Prop(nameof(Maximum), 100.0);
    public static readonly DependencyProperty WarnProperty = Prop(nameof(Warn), 70.0);
    public static readonly DependencyProperty DangerProperty = Prop(nameof(Danger), 85.0);
    public static readonly DependencyProperty LabelProperty = Prop(nameof(Label), "");
    public static readonly DependencyProperty UnitProperty = Prop(nameof(Unit), "");
    public static readonly DependencyProperty DecimalsProperty = Prop(nameof(Decimals), 1);
    public static readonly DependencyProperty SweepProperty = Prop(nameof(Sweep), 270.0);
    public static readonly DependencyProperty FillProperty = Prop<Brush?>(nameof(Fill), null);
    public static readonly DependencyProperty TrackProperty = Prop<Brush>(nameof(Track), Brushes.DimGray);
    public static readonly DependencyProperty ForegroundProperty = Prop<Brush>(nameof(Foreground), Brushes.White);
    public static readonly DependencyProperty SubtleProperty = Prop<Brush>(nameof(Subtle), Brushes.Gray);

    public double? Value { get => (double?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Warn { get => (double)GetValue(WarnProperty); set => SetValue(WarnProperty, value); }
    public double Danger { get => (double)GetValue(DangerProperty); set => SetValue(DangerProperty, value); }
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public int Decimals { get => (int)GetValue(DecimalsProperty); set => SetValue(DecimalsProperty, value); }
    /// <summary>270 for a gauge, 360 for a ring.</summary>
    public double Sweep { get => (double)GetValue(SweepProperty); set => SetValue(SweepProperty, value); }
    /// <summary>A fixed color; when null the arc goes green, yellow, red by the Warn/Danger levels.</summary>
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public Brush Subtle { get => (Brush)GetValue(SubtleProperty); set => SetValue(SubtleProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        var ring = Sweep >= 360;
        var thick = size * (ring ? 0.09 : 0.13);
        var r = size / 2 - thick / 2 - size * 0.05;
        var start = ring ? -90 : 90 + (360 - Sweep) / 2;

        Arc(dc, c, r, start, Sweep, Track, thick);

        if (!ring && Fill == null && Maximum > 0)
        {
            // Thin warning bands on the outer edge, like a car dashboard.
            var rim = r + thick * 0.72;
            var band = thick * 0.2;
            var warnAt = Math.Clamp(Warn / Maximum, 0, 1) * Sweep;
            var dangerAt = Math.Clamp(Danger / Maximum, 0, 1) * Sweep;
            Arc(dc, c, rim, start + warnAt, dangerAt - warnAt, Yellow, band);
            Arc(dc, c, rim, start + dangerAt, Sweep - dangerAt, Red, band);
        }

        if (Value is double v && Maximum > 0)
        {
            var frac = Math.Clamp(v / Maximum, 0, 1);
            var brush = Fill ?? (v >= Danger ? Red : v >= Warn ? Yellow : Green);
            Arc(dc, c, r, start, Sweep * frac, brush, thick);
        }

        var dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var number = Value is double val ? val.ToString("F" + Math.Max(0, Decimals), CultureInfo.CurrentCulture) : "—";
        Text(dc, Label, size * 0.085, Subtle, new Point(c.X, c.Y - r * 0.42), FontWeights.SemiBold, dip);
        Text(dc, number, size * (number.Length > 4 ? 0.17 : 0.21), Foreground, new Point(c.X, c.Y + r * 0.02), FontWeights.Normal, dip);
        Text(dc, Unit, size * 0.08, Subtle, new Point(c.X, c.Y + r * 0.42), FontWeights.SemiBold, dip);
    }

    static void Arc(DrawingContext dc, Point c, double r, double startDeg, double sweepDeg, Brush brush, double thickness)
    {
        if (sweepDeg <= 0.1 || thickness <= 0) return;
        var pen = new Pen(brush, thickness);
        if (sweepDeg >= 359.9) { dc.DrawEllipse(null, pen, c, r, r); return; }

        var p0 = On(c, r, startDeg);
        var p1 = On(c, r, startDeg + sweepDeg);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(p0, false, false);
            ctx.ArcTo(p1, new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }

    static Point On(Point c, double r, double deg)
    {
        var rad = deg * Math.PI / 180;
        return new Point(c.X + r * Math.Cos(rad), c.Y + r * Math.Sin(rad));
    }

    static void Text(DrawingContext dc, string text, double size, Brush brush, Point center, FontWeight weight, double dip)
    {
        if (string.IsNullOrEmpty(text) || size <= 0) return;
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal), size, brush, dip);
        dc.DrawText(ft, new Point(center.X - ft.Width / 2, center.Y - ft.Height / 2));
    }
}

/// <summary>A small line chart of recent values with the latest point marked.</summary>
public class Sparkline : FrameworkElement
{
    // A list rather than an array: XAML templates can't bind array-typed properties.
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(nameof(Values), typeof(IReadOnlyList<double>),
        typeof(Sparkline), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush),
        typeof(Sparkline), new FrameworkPropertyMetadata(Brushes.DeepSkyBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SubtleProperty = DependencyProperty.Register(nameof(Subtle), typeof(Brush),
        typeof(Sparkline), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Values { get => (IReadOnlyList<double>?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public Brush Subtle { get => (Brush)GetValue(SubtleProperty); set => SetValue(SubtleProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var values = Values;
        if (values == null || values.Count < 2 || ActualWidth <= 0 || ActualHeight <= 0) return;

        double min = values.Min(), max = values.Max();
        if (max - min < 10) { var mid = (max + min) / 2; min = mid - 5; max = mid + 5; }
        min = Math.Max(0, Math.Floor(min)); max = Math.Min(100, Math.Ceiling(max));
        if (max <= min) max = min + 1;

        const double labelWidth = 22;
        double left = labelWidth, top = 6, w = ActualWidth - left - 6, h = ActualHeight - 12;
        Point At(int i) => new(left + w * i / (values.Count - 1), top + h * (1 - (values[i] - min) / (max - min)));

        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(At(0), false, false);
            for (int i = 1; i < values.Count; i++) ctx.LineTo(At(i), true, true);
        }
        g.Freeze();
        dc.DrawGeometry(null, new Pen(Stroke, 2.2) { LineJoin = PenLineJoin.Round }, g);
        dc.DrawEllipse(Stroke, null, At(values.Count - 1), 3.5, 3.5);

        var dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Label(double v, double y)
        {
            var ft = new FormattedText(v.ToString("0"), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 9, Subtle, dip);
            dc.DrawText(ft, new Point(0, y - ft.Height / 2));
        }
        Label(max, top);
        Label(min, top + h);
    }
}
