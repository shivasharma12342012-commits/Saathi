using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace Saathi.Windows.Core;

public enum CursorRole
{
    Pointer,
    Link,
    Text,
    Grabbing,
    Handwriting,
    Move,
    Working,
    Help,
    Unavailable,
    Cross,
    Pin
}

public enum CursorSkinKind
{
    Bibata,
    SaathiMark
}

public static class CursorSkinKindExt
{
    public static string ToWire(this CursorSkinKind skin) => skin == CursorSkinKind.SaathiMark ? "saathi" : "bibata";

    public static CursorSkinKind Parse(string? value) =>
        string.Equals(value?.Trim(), "saathi", StringComparison.OrdinalIgnoreCase)
            ? CursorSkinKind.SaathiMark
            : CursorSkinKind.Bibata;

    public static string DisplayName(this CursorSkinKind skin) =>
        skin == CursorSkinKind.SaathiMark ? "Saathi Mark" : "Bibata Modern Classic";
}

public sealed record CursorFrameData(BitmapSource Image, double HotspotX, double HotspotY);

/// <summary>
/// Loads bundled Bibata Modern Classic cursor PNG assets and normalized hotspots
/// from WPF pack resources (with graceful fallback to null so OverlayWindow can
/// fall back to the vector Saathi mark in headless or stripped builds).
/// </summary>
public static class CursorSkins
{
    private static readonly object Gate = new();
    private static bool _loaded;
    private static readonly Dictionary<CursorRole, CursorFrameData> StaticFrames = [];
    private static readonly List<CursorFrameData> WorkFrames = [];

    public static int WorkFrameCount
    {
        get { EnsureLoaded(); return WorkFrames.Count; }
    }

    public static CursorFrameData? GetFrame(CursorRole role, int workFrameIndex = 0)
    {
        EnsureLoaded();
        if (role == CursorRole.Working && WorkFrames.Count > 0)
            return WorkFrames[Math.Abs(workFrameIndex) % WorkFrames.Count];
        if (StaticFrames.TryGetValue(role, out var frame))
            return frame;
        return StaticFrames.TryGetValue(CursorRole.Pointer, out var fallback) ? fallback : null;
    }

    public static (double Hx, double Hy) GetHotspot(CursorRole role)
    {
        var frame = GetFrame(role);
        return frame != null ? (frame.HotspotX, frame.HotspotY) : (0.1406, 0.0391);
    }

    public static bool HasBibataAssets
    {
        get { EnsureLoaded(); return StaticFrames.ContainsKey(CursorRole.Pointer); }
    }

    private static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                var meta = LoadHotspots();
                foreach (var (role, name) in new (CursorRole, string)[]
                {
                    (CursorRole.Pointer, "pointer"),
                    (CursorRole.Link, "link"),
                    (CursorRole.Text, "text"),
                    (CursorRole.Grabbing, "grabbing"),
                    (CursorRole.Handwriting, "handwriting"),
                    (CursorRole.Move, "move"),
                    (CursorRole.Help, "help"),
                    (CursorRole.Unavailable, "unavailable"),
                    (CursorRole.Cross, "cross"),
                    (CursorRole.Pin, "pin"),
                })
                {
                    var bmp = LoadPng($"Assets/Cursors/{name}.png");
                    if (bmp == null) continue;
                    var (hx, hy) = meta.TryGetValue(name, out var h) ? (h.Hx, h.Hy) : (0.14, 0.04);
                    StaticFrames[role] = new CursorFrameData(bmp, hx, hy);
                }

                var (whx, why) = meta.TryGetValue("work", out var wh) ? (wh.Hx, wh.Hy) : (0.2031, 0.0625);
                for (int i = 0; i < 8; i++)
                {
                    var bmp = LoadPng($"Assets/Cursors/work_{i}.png");
                    if (bmp != null)
                        WorkFrames.Add(new CursorFrameData(bmp, whx, why));
                }
            }
            catch { }
        }
    }

    private static Dictionary<string, (double Hx, double Hy)> LoadHotspots()
    {
        var map = new Dictionary<string, (double, double)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var uri = new Uri("pack://application:,,,/Saathi;component/Assets/Cursors/hotspots.json", UriKind.Absolute);
            var streamInfo = System.Windows.Application.GetResourceStream(uri);
            if (streamInfo == null) return map;
            using var doc = JsonDocument.Parse(streamInfo.Stream);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                double hx = prop.Value.TryGetProperty("hx", out var hxEl) ? hxEl.GetDouble() : 0.14;
                double hy = prop.Value.TryGetProperty("hy", out var hyEl) ? hyEl.GetDouble() : 0.04;
                map[prop.Name] = (hx, hy);
            }
        }
        catch { }
        return map;
    }

    private static BitmapSource? LoadPng(string relativePath)
    {
        try
        {
            var uri = new Uri($"pack://application:,,,/Saathi;component/{relativePath}", UriKind.Absolute);
            var streamInfo = System.Windows.Application.GetResourceStream(uri);
            if (streamInfo == null) return null;
            using var stream = streamInfo.Stream;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
