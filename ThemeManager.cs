using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Launcher;

/// <summary>Switches the color scheme and accent color while the app is running.</summary>
public static class ThemeManager
{
    public static readonly string[] Themes = { "Dark", "Midnight", "Light", "Glass", "Liquid", "Clear" };

    /// <summary>The accent the Glass theme starts with (a warm orange).</summary>
    public const string GlassAccent = "#FF6A1F";

    /// <summary>Accent presets shown as swatches in Settings.</summary>
    public static readonly (string Name, string Hex)[] Accents =
    {
        ("Violet", "#7C5CFF"), ("Blue", "#3B82F6"), ("Teal", "#14B8A6"), ("Green", "#22C55E"),
        ("Amber", "#F59E0B"), ("Orange", "#F97316"), ("Ember", GlassAccent), ("Pink", "#EC4899"), ("Red", "#EF4444")
    };

    // Bg, Sidebar, Surface, SurfaceHover, Input, Line, Text, SubText, NavHover, Menu, Popup, Thumb, ThumbHover, SwitchOff, Knob
    static readonly Dictionary<string, string[]> Palettes = new()
    {
        ["Dark"] = new[] { "#111217", "#16171D", "#1C1E26", "#262935", "#1A1C23", "#2A2D38", "#ECEDF2", "#8A8EA3",
                           "#1E2028", "#1F2129", "#23252F", "#353846", "#4A4E60", "#3A3D4A", "#A0A3B5" },
        ["Midnight"] = new[] { "#000000", "#0A0A0D", "#121318", "#1B1D24", "#0E0F13", "#1E2027", "#ECEDF2", "#80849A",
                               "#15161B", "#121318", "#16171C", "#2A2C35", "#3A3D4A", "#2A2C35", "#8A8EA3" },
        ["Light"] = new[] { "#ECEEF3", "#F7F8FB", "#FFFFFF", "#F1F3F8", "#F4F5F8", "#D5D8E1", "#15171D", "#555A6B",
                            "#E6E8EF", "#FFFFFF", "#FFFFFF", "#BFC3CE", "#9EA3B1", "#AEB2BF", "#555A6B" },
        // Frosted glass: see-through cards with thin light edges over a warm, blurred glow (BgBrush is drawn below).
        ["Glass"] = new[] { "#0E0E11", "#F5141418", "#14FFFFFF", "#24FFFFFF", "#12FFFFFF", "#26FFFFFF", "#F4F2EF", "#A8A29C",
                            "#16FFFFFF", "#F21B1B20", "#F21E1E23", "#33FFFFFF", "#55FFFFFF", "#38FFFFFF", "#E4E1DC" },
        // Clear: the window itself is see-through (the desktop shows behind it); cards stay dark enough to read.
        ["Clear"] = new[] { "#00000000", "#F2141418", "#D2121216", "#DE1C1C22", "#22FFFFFF", "#30FFFFFF", "#F6F6F8", "#B8B8C2",
                            "#1CFFFFFF", "#F21B1B20", "#F21E1E23", "#40FFFFFF", "#66FFFFFF", "#3AFFFFFF", "#E8E8EC" },
        // 3D liquid glass: glossy see-through cards with bright rims over a deep holographic glow.
        ["Liquid"] = new[] { "#0A0B1C", "#F0101227", "#18FFFFFF", "#28FFFFFF", "#14FFFFFF", "#30FFFFFF", "#F3F4FF", "#A3AAD0",
                             "#1AFFFFFF", "#F2131531", "#F2161936", "#40FFFFFF", "#66FFFFFF", "#3AFFFFFF", "#E8EAFF" },
    };

    static readonly string[] Keys =
    {
        "BgBrush", "SidebarBrush", "SurfaceBrush", "SurfaceHoverBrush", "InputBrush", "LineBrush", "TextBrush", "SubTextBrush",
        "NavHoverBrush", "MenuBrush", "PopupBrush", "ThumbBrush", "ThumbHoverBrush", "SwitchOffBrush", "KnobBrush"
    };

    public static bool TryParse(string? hex, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        hex = hex.Trim();
        if (!hex.StartsWith('#')) hex = "#" + hex;
        if (hex.Length != 7) return false;
        try { color = (Color)ColorConverter.ConvertFromString(hex); return true; }
        catch { return false; }
    }

    public static void Apply(string theme, string accentHex)
    {
        var res = System.Windows.Application.Current.Resources;
        if (!Palettes.TryGetValue(theme, out var palette)) palette = Palettes["Dark"];

        for (int i = 0; i < Keys.Length; i++)
            res[Keys[i]] = Frozen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(palette[i])));
        if (!TryParse(accentHex, out var accent)) TryParse("#7C5CFF", out accent);

        if (theme == "Glass")
        {
            res["BgBrush"] = GlassBackdrop(accent);
            // Frosted cards: a touch brighter at the top-left, like light catching the glass.
            res["SurfaceBrush"] = Frozen(new LinearGradientBrush(Color.FromArgb(0x2A, 255, 255, 255),
                Color.FromArgb(0x0E, 255, 255, 255), new Point(0, 0), new Point(1, 1)));
            res["SurfaceHoverBrush"] = Frozen(new LinearGradientBrush(Color.FromArgb(0x36, 255, 255, 255),
                Color.FromArgb(0x18, 255, 255, 255), new Point(0, 0), new Point(1, 1)));
        }

        var liquid = theme == "Liquid";
        if (liquid)
        {
            res["BgBrush"] = LiquidBackdrop(accent);
            // Glossy glass: bright at the top like a reflection, clear in the middle, a little of the accent at the bottom.
            res["SurfaceBrush"] = Frozen(new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Color.FromArgb(0x30, 255, 255, 255), 0),
                new GradientStop(Color.FromArgb(0x12, 255, 255, 255), 0.45),
                new GradientStop(Color.FromArgb(0x0C, 255, 255, 255), 0.7),
                new GradientStop(Color.FromArgb(0x22, accent.R, accent.G, accent.B), 1)
            }, new Point(0, 0), new Point(0.3, 1)));
            res["SurfaceHoverBrush"] = Frozen(new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Color.FromArgb(0x40, 255, 255, 255), 0),
                new GradientStop(Color.FromArgb(0x1C, 255, 255, 255), 0.5),
                new GradientStop(Color.FromArgb(0x30, accent.R, accent.G, accent.B), 1)
            }, new Point(0, 0), new Point(0.3, 1)));
        }

        // Card edges, rounding and glow: Liquid gets light-catching rims and a soft halo; the others keep a plain line.
        res["CardEdgeBrush"] = liquid ? LiquidEdge(accent) : res["LineBrush"];
        res["CardRadius"] = new CornerRadius(liquid ? 22 : 14);
        res["CardEffect"] = liquid
            ? Frozen(new DropShadowEffect { Color = Mix(accent, Color.FromRgb(0x6E, 0xE7, 0xFF), 0.5), BlurRadius = 26, ShadowDepth = 0, Opacity = 0.28 })
            : null;

        var hover = Mix(accent, Colors.White, 0.18);
        var second = Mix(accent, Color.FromRgb(0x4F, 0xAC, 0xFE), 0.55);

        res["AccentColor"] = accent;
        res["AccentBrush"] = Frozen(new SolidColorBrush(accent));
        res["AccentHoverBrush"] = Frozen(new SolidColorBrush(theme == "Light" ? Mix(accent, Colors.Black, 0.12) : hover));
        res["AccentSoftBrush"] = Frozen(new SolidColorBrush(accent) { Opacity = theme == "Light" ? 0.12 : 0.16 });
        res["AccentGradient"] = liquid ? Holographic(accent) : Frozen(new LinearGradientBrush(accent, second, new Point(0, 0), new Point(1, 1)));
        // Filled buttons: holographic in Liquid, the plain accent elsewhere.
        res["AccentFillBrush"] = liquid ? Holographic(accent) : res["AccentBrush"];

        // Page tabs: Glass shows them as outlined pills with the current one filled solid, like its buttons.
        var glass = theme is "Glass" or "Liquid" or "Clear";
        res["TabBrush"] = glass ? res["SurfaceBrush"] : Brushes.Transparent;
        res["TabBorderBrush"] = glass ? res["LineBrush"] : Brushes.Transparent;
        res["TabCurrentBrush"] = glass ? res["AccentBrush"] : res["AccentSoftBrush"];
        // Text on accent-filled buttons and tabs: white, or near-black when the accent is very light.
        var luminance = (0.2126 * accent.R + 0.7152 * accent.G + 0.0722 * accent.B) / 255;
        var onAccent = Frozen(new SolidColorBrush(luminance > 0.62 ? Color.FromRgb(0x14, 0x15, 0x1C) : Colors.White));
        res["OnAccentBrush"] = onAccent;
        res["TabCurrentTextBrush"] = glass ? onAccent : res["TextBrush"];
    }

    /// <summary>
    /// A dark backdrop with soft glows, like light blurred through frosted glass. The glows are built from the
    /// accent: the accent itself in the bottom corners, and neighbouring shades of it across the top
    /// (an orange accent gives red-brown, olive and green). The see-through cards pick it up.
    /// </summary>
    static Brush GlassBackdrop(Color accent)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x13, 0x12, 0x14)), null,
            new RectangleGeometry(new Rect(0, 0, 100, 100))));

        void Glow(double cx, double cy, double rx, double ry, Color c, double strength)
        {
            var brush = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(Color.FromArgb((byte)(255 * strength), c.R, c.G, c.B), 0),
                    new GradientStop(Color.FromArgb((byte)(110 * strength), c.R, c.G, c.B), 0.45),
                    new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1)
                }
            };
            group.Children.Add(new GeometryDrawing(brush, null, new EllipseGeometry(new Point(cx, cy), rx, ry)));
        }

        // hue shift (degrees), saturation scale, brightness
        Color Shade(double hueShift, double sat, double value) => Shifted(accent, hueShift, sat, value);

        Glow(50, 55, 70, 50, Color.FromRgb(0x2C, 0x28, 0x26), 0.70); // neutral haze across the middle
        Glow(18, 18, 55, 45, Shade(-25, 0.65, 0.36), 0.55);           // top left
        Glow(55, 4, 55, 40, Shade(35, 0.40, 0.35), 0.55);             // top middle
        Glow(96, 14, 45, 45, Shade(60, 0.30, 0.31), 0.50);            // top right
        Glow(88, 98, 62, 52, Shade(0, 0.85, 0.70), 0.55);             // the accent, bottom right
        Glow(12, 98, 50, 40, Shade(-10, 0.80, 0.44), 0.45);           // a darker accent, bottom left

        var backdrop = new DrawingBrush(group)
        {
            Stretch = Stretch.Fill,
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 100, 100)
        };
        RenderOptions.SetCachingHint(backdrop, CachingHint.Cache);
        return Frozen(backdrop);
    }

    /// <summary>
    /// Deep navy-to-violet with holographic glows (the accent plus its neighbours on the colour wheel)
    /// and a faint diagonal light streak, so the glass cards have something to refract.
    /// </summary>
    static Brush LiquidBackdrop(Color accent)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(new LinearGradientBrush(Color.FromRgb(0x08, 0x0A, 0x1A), Color.FromRgb(0x14, 0x0C, 0x26), 90),
            null, new RectangleGeometry(new Rect(0, 0, 100, 100))));

        void Glow(double cx, double cy, double rx, double ry, Color c, double strength)
        {
            var brush = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(Color.FromArgb((byte)(255 * strength), c.R, c.G, c.B), 0),
                    new GradientStop(Color.FromArgb((byte)(90 * strength), c.R, c.G, c.B), 0.5),
                    new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1)
                }
            };
            group.Children.Add(new GeometryDrawing(brush, null, new EllipseGeometry(new Point(cx, cy), rx, ry)));
        }

        Glow(14, 18, 48, 40, Shifted(accent, 0, 0.9, 0.62), 0.55);      // the accent, top left
        Glow(92, 8, 40, 34, Shifted(accent, -70, 0.75, 0.70), 0.40);    // a cooler shade (towards cyan), top right
        Glow(84, 94, 55, 42, Shifted(accent, 55, 0.80, 0.62), 0.50);    // a warmer shade (towards pink), bottom right
        Glow(8, 96, 42, 34, Shifted(accent, 25, 0.70, 0.45), 0.40);     // violet-ish, bottom left
        Glow(55, 50, 60, 40, Color.FromRgb(0x10, 0x12, 0x2A), 0.60);    // keeps the middle calm

        // A soft holographic streak from top right to bottom left.
        var streak = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        foreach (var (shift, offset) in new[] { (-60.0, 0.0), (0.0, 0.3), (60.0, 0.6), (120.0, 1.0) })
        {
            var c = Shifted(accent, shift, 0.6, 0.9);
            streak.GradientStops.Add(new GradientStop(Color.FromArgb(0x14, c.R, c.G, c.B), offset));
        }
        var band = new RectangleGeometry(new Rect(-20, 44, 140, 10), 5, 5) { Transform = new RotateTransform(-28, 50, 50) };
        group.Children.Add(new GeometryDrawing(streak, null, band));

        var backdrop = new DrawingBrush(group)
        {
            Stretch = Stretch.Fill,
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 100, 100)
        };
        RenderOptions.SetCachingHint(backdrop, CachingHint.Cache);
        return Frozen(backdrop);
    }

    /// <summary>A glass rim: bright where light hits the top-left corner and bottom edge, nearly clear between.</summary>
    static Brush LiquidEdge(Color accent)
    {
        var glint = Mix(accent, Color.FromRgb(0x6E, 0xE7, 0xFF), 0.55);
        return Frozen(new LinearGradientBrush(new GradientStopCollection
        {
            new GradientStop(Color.FromArgb(0xEE, 255, 255, 255), 0),
            new GradientStop(Color.FromArgb(0x99, glint.R, glint.G, glint.B), 0.2),
            new GradientStop(Color.FromArgb(0x22, 255, 255, 255), 0.45),
            new GradientStop(Color.FromArgb(0x18, 255, 255, 255), 0.7),
            new GradientStop(Color.FromArgb(0xB0, glint.R, glint.G, glint.B), 1)
        }, new Point(0, 0), new Point(0.4, 1)));
    }

    /// <summary>An iridescent sweep through the accent's neighbouring hues, like a CD or soap bubble.</summary>
    static Brush Holographic(Color accent) => Frozen(new LinearGradientBrush(new GradientStopCollection
    {
        new GradientStop(Shifted(accent, -45, 0.70, 0.95), 0),
        new GradientStop(Shifted(accent, 0, 0.85, 0.90), 0.35),
        new GradientStop(Shifted(accent, 50, 0.65, 0.95), 0.7),
        new GradientStop(Shifted(accent, 110, 0.45, 1.0), 1)
    }, new Point(0, 0), new Point(1, 1)));

    /// <summary>The colour with its hue turned, its saturation scaled and its brightness set (HSV).</summary>
    public static Color Shifted(Color c, double hueShift, double satScale, double value)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = d == 0 ? 0 : max == r ? 60 * (((g - b) / d) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        double sat = max == 0 ? 0 : d / max;

        h = ((h + hueShift) % 360 + 360) % 360;
        sat = Math.Clamp(sat * satScale, 0, 1);
        double v = Math.Clamp(value, 0, 1);

        double k(double n) { var x = (n + h / 60) % 6; return v - v * sat * Math.Max(0, Math.Min(x, Math.Min(4 - x, 1))); }
        return Color.FromRgb((byte)(k(5) * 255), (byte)(k(3) * 255), (byte)(k(1) * 255));
    }

    static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    static T Frozen<T>(T freezable) where T : Freezable { freezable.Freeze(); return freezable; }
}

/// <summary>Turns "start with Windows" on and off (a per-user Run entry, no admin needed).</summary>
public static class StartupManager
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "Launcher";
    public const string TrayArgument = "--tray";

    static string ExePath => Environment.ProcessPath ?? "";

    /// <summary>The program Windows will start, or null if start-up is off.</summary>
    public static string? RegisteredPath
    {
        get
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            if (key?.GetValue(ValueName) is not string command) return null;
            var path = command.Trim();
            if (path.StartsWith('"'))
            {
                var end = path.IndexOf('"', 1);
                path = end > 0 ? path[1..end] : path.Trim('"');
            }
            return path;
        }
    }

    public static bool IsEnabled => RegisteredPath != null;

    public static void Enable()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(ValueName, $"\"{ExePath}\" {TrayArgument}");
    }

    public static void Disable()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    public static bool PointsAtThisCopy =>
        string.Equals(RegisteredPath, ExePath, StringComparison.OrdinalIgnoreCase);
}
