using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Saathi.Windows.Core;

namespace Saathi.Windows.Platform;

public sealed record CapturedFrame(
    byte[] Jpeg,
    int Width,
    int Height,
    uint DisplayId,
    double[] Region,
    int WindowCount,
    TargetBinding? Owner,
    bool Changed,
    double CapturedTs,
    int[]? ChangedRect = null);

/// <summary>
/// Per-monitor DPI-aware screen capture with Private mode window isolation,
/// password-field blackout masking, change detection, and JPEG encoding.
/// </summary>
public sealed class ScreenCapture
{
    private byte[]? _prevSample;
    private int _prevW, _prevH;
    private static readonly ImageCodecInfo? JpegCodec =
        ImageCodecInfo.GetImageEncoders().FirstOrDefault(e => e.FormatID == ImageFormat.Jpeg.Guid);

    public List<DisplayInfo> ListDisplays()
    {
        var list = new List<DisplayInfo>();
        var raw = new List<(IntPtr Handle, bool Primary, Win32.RECT Rect)>();
        var gch = GCHandle.Alloc(raw);
        try
        {
            Win32.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref Win32.RECT _, IntPtr data) =>
            {
                var info = new Win32.MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<Win32.MONITORINFOEXW>() };
                if (Win32.GetMonitorInfoW(hMon, ref info))
                {
                    var target = (List<(IntPtr, bool, Win32.RECT)>)GCHandle.FromIntPtr(data).Target!;
                    target.Add((hMon, (info.dwFlags & Win32.MONITORINFOF_PRIMARY) != 0, info.rcMonitor));
                }
                return true;
            }, GCHandle.ToIntPtr(gch));
        }
        finally
        {
            gch.Free();
        }

        raw.Sort((a, b) =>
        {
            int p = b.Primary.CompareTo(a.Primary);
            if (p != 0) return p;
            int x = a.Rect.Left.CompareTo(b.Rect.Left);
            return x != 0 ? x : a.Rect.Top.CompareTo(b.Rect.Top);
        });

        for (int i = 0; i < raw.Count; i++)
        {
            var (h, primary, r) = raw[i];
            int w = Math.Max(1, r.Right - r.Left);
            int ht = Math.Max(1, r.Bottom - r.Top);
            list.Add(new DisplayInfo
            {
                Id = (uint)(i + 1),
                WidthPt = w,
                HeightPt = ht,
                Scale = 1.0,
                Origin = [r.Left, r.Top],
                Left = r.Left,
                Top = r.Top,
                WidthPx = w,
                HeightPx = ht,
                IsPrimary = primary,
                Handle = h
            });
        }
        return list;
    }

    public static (double X, double Y) CursorPosition()
    {
        return Win32.GetCursorPos(out var pt) ? (pt.X, pt.Y) : (0, 0);
    }

    public DisplayInfo PickDisplay(List<DisplayInfo> displays, TargetBinding? target)
    {
        if (displays.Count == 0)
            throw new InvalidOperationException("No display available");
        if (target == null || displays.Count == 1)
            return displays[0];

        var windows = WindowList.WindowsForTarget(target);
        if (windows.Count == 0) return displays[0];
        var top = windows[0].Bounds;
        DisplayInfo best = displays[0];
        double bestArea = -1;
        foreach (var d in displays)
        {
            var dr = new Rect(d.Left, d.Top, d.WidthPx, d.HeightPx);
            var inter = Rect.Intersect(dr, top);
            double area = inter.IsEmpty ? 0 : inter.Width * inter.Height;
            if (area > bestArea) { bestArea = area; best = d; }
        }
        return best;
    }

    public CapturedFrame? Grab(
        DisplayInfo display,
        TargetBinding? privateTarget,
        int maxEdge,
        double capturedTs,
        IReadOnlyList<Rect>? passwordRectsScreen = null,
        bool forceSend = false)
    {
        double[] region = [display.Left, display.Top, display.WidthPx, display.HeightPx];
        int windowCount = 0;

        using var canvas = new Bitmap(display.WidthPx, display.HeightPx, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(canvas))
        {
            if (privateTarget != null)
            {
                // Private mode: fail closed! Only target's own windows on a black background.
                var windows = WindowList.WindowsForTarget(privateTarget);
                if (windows.Count == 0) return null;
                windowCount = windows.Count;
                g.Clear(System.Drawing.Color.Black);

                // Paint back-to-front so topmost window draws last.
                foreach (var w in windows.AsEnumerable().Reverse())
                {
                    if (WindowList.GetProcessStartTime(w.Pid) != w.StartTime) return null;
                    int ww = Math.Max(1, (int)Math.Round(w.Bounds.Width));
                    int wh = Math.Max(1, (int)Math.Round(w.Bounds.Height));
                    using var wb = new Bitmap(ww, wh, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    bool printed = false;
                    using (var wg = Graphics.FromImage(wb))
                    {
                        var hdc = wg.GetHdc();
                        try
                        {
                            printed = Win32.PrintWindow(w.Hwnd, hdc, Win32.PW_RENDERFULLCONTENT);
                        }
                        finally
                        {
                            wg.ReleaseHdc(hdc);
                        }
                    }
                    int dx = (int)Math.Round(w.Bounds.Left) - display.Left;
                    int dy = (int)Math.Round(w.Bounds.Top) - display.Top;
                    if (printed)
                    {
                        g.DrawImageUnscaled(wb, dx, dy);
                    }
                    else
                    {
                        // Copy only the target window bounds intersected with the display (never other windows outside it).
                        var clip = Rect.Intersect(w.Bounds, new Rect(display.Left, display.Top, display.WidthPx, display.HeightPx));
                        if (!clip.IsEmpty)
                        {
                            g.CopyFromScreen(
                                (int)Math.Round(clip.Left),
                                (int)Math.Round(clip.Top),
                                (int)Math.Round(clip.Left) - display.Left,
                                (int)Math.Round(clip.Top) - display.Top,
                                new System.Drawing.Size(Math.Max(1, (int)Math.Round(clip.Width)), Math.Max(1, (int)Math.Round(clip.Height))),
                                CopyPixelOperation.SourceCopy);
                        }
                    }
                }
            }
            else
            {
                g.CopyFromScreen(display.Left, display.Top, 0, 0,
                    new System.Drawing.Size(display.WidthPx, display.HeightPx),
                    CopyPixelOperation.SourceCopy);
            }

            // Mask password fields solid black before encoding anything that could leave this PC.
            if (passwordRectsScreen is { Count: > 0 })
            {
                using var black = new SolidBrush(System.Drawing.Color.Black);
                foreach (var pr in passwordRectsScreen)
                {
                    if (pr.IsEmpty || pr.Width <= 0 || pr.Height <= 0) continue;
                    g.FillRectangle(
                        black,
                        (float)(pr.Left - display.Left - 2),
                        (float)(pr.Top - display.Top - 2),
                        (float)(pr.Width + 4),
                        (float)(pr.Height + 4));
                }
            }
        }

        var (tw, th) = FitSize(display.WidthPx, display.HeightPx, Math.Max(320, maxEdge));
        Bitmap output = canvas;
        Bitmap? resized = null;
        if (tw != canvas.Width || th != canvas.Height)
        {
            resized = new Bitmap(tw, th, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using var rg = Graphics.FromImage(resized);
            rg.InterpolationMode = InterpolationMode.HighQualityBicubic;
            rg.DrawImage(canvas, 0, 0, tw, th);
            output = resized;
        }

        try
        {
            var (changed, changedRect) = DetectChange(output);
            if (!changed && !forceSend && _prevSample != null)
                return null;
            var jpeg = EncodeJpeg(output, maxEdge <= 960 ? 60L : 70L);
            return new CapturedFrame(jpeg, tw, th, display.Id, region, windowCount, privateTarget, true, capturedTs, changedRect);
        }
        finally
        {
            resized?.Dispose();
        }
    }

    public static CapturedFrame MakeBlankFrame(int width = 1280, int height = 720, double capturedTs = 0)
    {
        using var bmp = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
            g.Clear(System.Drawing.Color.FromArgb(240, 241, 244));
        return new CapturedFrame(EncodeJpeg(bmp, 60L), width, height, 1, [0, 0, width, height], 0, null, true, capturedTs);
    }

    public void ResetChangeState()
    {
        _prevSample = null;
        _prevW = 0;
        _prevH = 0;
    }

    private (bool Changed, int[]? Rect) DetectChange(Bitmap bmp)
    {
        const int gw = 64, gh = 36;
        using var thumb = new Bitmap(gw, gh, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(thumb))
        {
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.DrawImage(bmp, 0, 0, gw, gh);
        }
        var sample = new byte[gw * gh];
        var data = thumb.LockBits(new Rectangle(0, 0, gw, gh), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        try
        {
            var row = new byte[data.Stride];
            for (int y = 0; y < gh; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                for (int x = 0; x < gw; x++)
                    sample[y * gw + x] = (byte)((row[x * 3] + row[x * 3 + 1] + row[x * 3 + 2]) / 3);
            }
        }
        finally
        {
            thumb.UnlockBits(data);
        }

        if (_prevSample == null || _prevW != bmp.Width || _prevH != bmp.Height)
        {
            _prevSample = sample;
            _prevW = bmp.Width;
            _prevH = bmp.Height;
            return (true, null);
        }

        int minX = gw, minY = gh, maxX = -1, maxY = -1;
        for (int y = 0; y < gh; y++)
        {
            for (int x = 0; x < gw; x++)
            {
                int i = y * gw + x;
                if (Math.Abs(sample[i] - _prevSample[i]) > 6)
                {
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }
        }
        _prevSample = sample;
        if (maxX < 0) return (false, null);

        int rx = minX * bmp.Width / gw;
        int ry = minY * bmp.Height / gh;
        int rw = Math.Max(1, (maxX - minX + 1) * bmp.Width / gw);
        int rh = Math.Max(1, (maxY - minY + 1) * bmp.Height / gh);
        return (true, [rx, ry, rw, rh]);
    }

    public static (int W, int H) FitSize(int width, int height, int maxEdge)
    {
        if (width <= 0 || height <= 0) return (1, 1);
        int longer = Math.Max(width, height);
        if (longer <= maxEdge) return (width, height);
        double scale = (double)maxEdge / longer;
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    private static byte[] EncodeJpeg(Bitmap bmp, long quality)
    {
        using var ms = new MemoryStream();
        if (JpegCodec != null)
        {
            using var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(Encoder.Quality, quality);
            bmp.Save(ms, JpegCodec, ep);
        }
        else
        {
            bmp.Save(ms, ImageFormat.Jpeg);
        }
        return ms.ToArray();
    }
}
