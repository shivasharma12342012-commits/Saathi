using Microsoft.Win32;
using WpfColor = System.Windows.Media.Color;

namespace Saathi.Windows.Core;

/// <summary>
/// Saathi design tokens aligned with Astryx neutral graphite ramp and terracotta-amber accent.
/// Adapts automatically to Windows Light / Dark app theme.
/// </summary>
public static class AppTheme
{
    public static bool IsDark { get; private set; } = ReadSystemIsDark();

    public static void Refresh()
    {
        IsDark = ReadSystemIsDark();
    }

    public static void ApplyToResources(ResourceDictionary resources)
    {
        resources["ThemeSurface"] = Surface;
        resources["ThemeSurfaceSunken"] = SurfaceSunken;
        resources["ThemeCard"] = Card;
        resources["ThemeInk"] = Ink;
        resources["ThemeInk2"] = Ink2;
        resources["ThemeInk3"] = Ink3;
        resources["ThemeHairline"] = Hairline;
        resources["ThemeHairlineStrong"] = HairlineStrong;
        resources["ThemeCanopy"] = Canopy;
        resources["ThemeCanopySoft"] = CanopySoft;
        resources["ThemeHold"] = Hold;
        resources["ThemeCutaway"] = Cutaway;
        resources["ThemeLanded"] = Landed;
        resources["ThemeSky"] = Sky;
        resources["ThemeModeActive"] = IsDark ? Freeze(new(Hex(0x232325))) : Brushes.White;
        resources["ThemeBubbleBg"] = IsDark ? Freeze(new(Hex(0x19191B, 0.96))) : Freeze(new(Hex(0xFFFFFF, 0.96)));
        resources["ThemeInputBg"] = IsDark ? Freeze(new(Hex(0x141415))) : Brushes.White;
    }

    private static bool ReadSystemIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            if (val is int i) return i == 0;
        }
        catch { }
        return true;
    }

    private static WpfColor Hex(uint rgb, double alpha = 1.0) => WpfColor.FromArgb(
        (byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255),
        (byte)((rgb >> 16) & 0xFF),
        (byte)((rgb >> 8) & 0xFF),
        (byte)(rgb & 0xFF));

    private static WpfColor Dyn(uint light, uint dark, double la = 1.0, double da = 1.0) =>
        IsDark ? Hex(dark, da) : Hex(light, la);

    // Astryx graphite ramp + terracotta-amber accent (no hue gradients or glows)
    public static WpfColor CanopyColor => Dyn(0xC85525, 0xE06D3B);
    public static WpfColor CanopyHiColor => Dyn(0xD96838, 0xEA8457);
    public static WpfColor CanopyDeepColor => Dyn(0xA9431A, 0xC85525);
    public static WpfColor CanopySoftColor => Dyn(0xC85525, 0xE06D3B, 0.12, 0.16);
    public static WpfColor SkyColor => Dyn(0x2563EB, 0x60A5FA);
    public static WpfColor HoldColor => Dyn(0xD97706, 0xF59E0B);
    public static WpfColor HoldDeepColor => Dyn(0xB45309, 0xD97706);
    public static WpfColor CutawayColor => Dyn(0xDC2626, 0xE5484D);
    public static WpfColor LandedColor => Dyn(0x16A34A, 0x4CC38A);
    public static WpfColor InkColor => Dyn(0x171717, 0xEDEDED);
    public static WpfColor Ink2Color => Dyn(0x525252, 0xA1A1A6);
    public static WpfColor Ink3Color => Dyn(0x737373, 0x85858B);
    public static WpfColor HairlineColor => Dyn(0x171717, 0xEDEDED, 0.08, 0.08);
    public static WpfColor HairlineStrongColor => Dyn(0x171717, 0xEDEDED, 0.14, 0.14);
    public static WpfColor SurfaceColor => Dyn(0xFFFFFF, 0x19191B);
    public static WpfColor SurfaceSunkenColor => Dyn(0xF4F4F5, 0x141415);
    public static WpfColor CardColor => Dyn(0xFFFFFF, 0x232325);
    public static WpfColor MaterialTintColor => Dyn(0xFAFAFA, 0x141415, 0.94, 0.94);

    public static SolidColorBrush Canopy => Freeze(new(CanopyColor));
    public static SolidColorBrush CanopyHi => Freeze(new(CanopyHiColor));
    public static SolidColorBrush CanopyDeep => Freeze(new(CanopyDeepColor));
    public static SolidColorBrush CanopySoft => Freeze(new(CanopySoftColor));
    public static SolidColorBrush Sky => Freeze(new(SkyColor));
    public static SolidColorBrush Hold => Freeze(new(HoldColor));
    public static SolidColorBrush Cutaway => Freeze(new(CutawayColor));
    public static SolidColorBrush Landed => Freeze(new(LandedColor));
    public static SolidColorBrush Ink => Freeze(new(InkColor));
    public static SolidColorBrush Ink2 => Freeze(new(Ink2Color));
    public static SolidColorBrush Ink3 => Freeze(new(Ink3Color));
    public static SolidColorBrush Hairline => Freeze(new(HairlineColor));
    public static SolidColorBrush HairlineStrong => Freeze(new(HairlineStrongColor));
    public static SolidColorBrush Surface => Freeze(new(SurfaceColor));
    public static SolidColorBrush SurfaceSunken => Freeze(new(SurfaceSunkenColor));
    public static SolidColorBrush Card => Freeze(new(CardColor));
    public static SolidColorBrush MaterialTint => Freeze(new(MaterialTintColor));

    public static WpfColor DotColor(BuddyState s) => s switch
    {
        BuddyState.Waiting or BuddyState.Paused => HoldColor,
        BuddyState.Error => CutawayColor,
        BuddyState.Done => LandedColor,
        _ => CanopyColor
    };

    public static SolidColorBrush BuddyBrush(BuddyState s) => Freeze(new(DotColor(s)));

    /// <summary>
    /// Flat geometric Saathi mark: two concentric open arcs + center dot, scaled to `size`.
    /// </summary>
    public static Geometry CreateSaathiMarkGeometry(double size = 24.0)
    {
        double k = size / 64.0;
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        var parsed = Geometry.Parse(
            "M44.32,50.85 A23,23 0 1 1 53.78,39.46 " +
            "M27.32,19.86 A13,13 0 1 1 19.22,29.74 " +
            "M27.5,32 A4.5,4.5 0 1 0 36.5,32 A4.5,4.5 0 1 0 27.5,32 Z");
        var scaled = parsed.Clone();
        scaled.Transform = new ScaleTransform(k, k);
        group.Children.Add(scaled);
        group.Freeze();
        return group;
    }

    public static WpfColor ParseDrawColor(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return CanopyColor;
        var s = name.Trim().ToLowerInvariant();
        if (s.StartsWith('#'))
        {
            var hex = s[1..];
            if (hex.Length == 6 && uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var rgb))
                return WpfColor.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            if (hex.Length == 8 && uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var rgba))
                return WpfColor.FromArgb((byte)rgba, (byte)(rgba >> 24), (byte)(rgba >> 16), (byte)(rgba >> 8));
        }
        return s switch
        {
            "red" => Hex(0xE5484D),
            "orange" => Hex(0xE06D3B),
            "yellow" => Hex(0xEAB308),
            "green" => Hex(0x4CC38A),
            "mint" => Hex(0x10B981),
            "teal" => Hex(0x14B8A6),
            "cyan" => Hex(0x06B6D4),
            "blue" => Hex(0x3B82F6),
            "indigo" => Hex(0x6366F1),
            "purple" => Hex(0x8B5CF6),
            "pink" => Hex(0xEC4899),
            "brown" => Hex(0xA2845E),
            "gray" or "grey" => Hex(0x85858B),
            "white" => Hex(0xEDEDED),
            "black" => Hex(0x141415),
            _ => CanopyColor
        };
    }

    public static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}
