using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using Saathi.Windows.Core;

namespace Saathi.Windows.Platform;

public sealed record ExecOutcome(bool Ok, string Via, string? Error = null, List<string>? Planned = null);
public sealed record CursorVisualEvent(double ScreenX, double ScreenY, CursorRole Role, string? Label = null, bool Ripple = false);

/// <summary>
/// Executes Saathi commands across all 4 modes:
/// - DryRun: plans without posting anything.
/// - Guide: allows only explain/point/draw/wait/done/say/note/task.
/// - Background: UIA patterns + PostMessageW to bound target only (never moves cursor).
/// - Drive: tagged SendInput (OUR_TAG) with smooth eased cursor glides, Unicode/surrogate-pair
///   typing pacing, modifier guard, private-mode target enforcement, and held-key release.
/// </summary>
public sealed class InputExecutor
{
    public const int TypeGapMs = 15;

    private readonly HashSet<string> _heldKeys = new(StringComparer.OrdinalIgnoreCase);
    private string? _heldMouseButton;
    private readonly UiAutomationBackend _ax;
    private static readonly uint SelfPid = Win32.GetCurrentProcessId();
    private static List<(string Name, string Path)>? _startMenuCache;

    public Action<CursorVisualEvent>? OnCursorVisual { get; set; }
    public bool SmoothCursor { get; set; } = true;
    public CursorSpeed CursorSpeed { get; set; } = CursorSpeed.Normal;

    public InputExecutor(UiAutomationBackend ax)
    {
        _ax = ax;
    }

    public List<string> HeldNames
    {
        get
        {
            var list = _heldKeys.ToList();
            if (_heldMouseButton != null) list.Add($"mouse:{_heldMouseButton}");
            return list;
        }
    }

    public bool HasHeld => _heldKeys.Count > 0 || _heldMouseButton != null;

    private static readonly Dictionary<string, ushort> VkMap = BuildVkMap();

    private static Dictionary<string, ushort> BuildVkMap()
    {
        var m = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        for (char c = 'a'; c <= 'z'; c++) m[c.ToString()] = (ushort)char.ToUpperInvariant(c);
        for (char c = '0'; c <= '9'; c++) m[c.ToString()] = (ushort)c;
        m["="] = 0xBB; m["+"] = 0xBB; m["-"] = 0xBD; m["["] = 0xDB; m["]"] = 0xDD;
        m["'"] = 0xDE; m[";"] = 0xBA; m["\\"] = 0xDC; m[","] = 0xBC; m["/"] = 0xBF;
        m["."] = 0xBE; m["`"] = 0xC0;
        m["return"] = 0x0D; m["tab"] = 0x09; m["space"] = 0x20;
        m["delete"] = 0x08; m["escape"] = 0x1B; m["forwarddelete"] = 0x2E;
        m["insert"] = 0x2D; m["home"] = 0x24; m["end"] = 0x23;
        m["pageup"] = 0x21; m["pagedown"] = 0x22;
        m["left"] = 0x25; m["up"] = 0x26; m["right"] = 0x27; m["down"] = 0x28;
        m["capslock"] = 0x14;
        for (int i = 1; i <= 12; i++) m[$"f{i}"] = (ushort)(0x6F + i);
        m["volumeup"] = 0xAF; m["volumedown"] = 0xAE; m["mute"] = 0xAD;
        m["cmd"] = 0x5B; m["shift"] = 0xA0; m["option"] = 0xA4; m["control"] = 0xA2;
        m["rightcmd"] = 0x5C; m["rightshift"] = 0xA1; m["rightoption"] = 0xA5; m["rightcontrol"] = 0xA3;
        return m;
    }

    private static readonly HashSet<ushort> ExtendedVks =
        [0x2D, 0x2E, 0x24, 0x23, 0x21, 0x22, 0x25, 0x26, 0x27, 0x28, 0x90, 0x2C, 0x91, 0x5B, 0x5C, 0xA3, 0xA5];

    private static readonly ushort[] GuardedModifiers =
        [0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C];

    public ExecOutcome Execute(
        ParsedCommand cmd,
        InputMode mode,
        TargetBinding? target,
        double[] region,
        int frameW,
        int frameH,
        CommandImage? image,
        bool driveConsent,
        Func<bool> shouldAbort,
        Func<long> userInputCount,
        CancellationToken ct)
    {
        if (mode == InputMode.Guide && !cmd.IsGuideSafe)
            return new ExecOutcome(false, "noop", "bad_command: guide mode never acts");

        if (cmd is WaitCmd w)
        {
            var end = Environment.TickCount64 + w.Ms;
            while (Environment.TickCount64 < end && !ct.IsCancellationRequested && !shouldAbort())
                Thread.Sleep(Math.Min(20, (int)Math.Max(1, end - Environment.TickCount64)));
            return new ExecOutcome(true, mode == InputMode.DryRun ? "dry-run" : "noop");
        }

        if (cmd is SayCmd or DoneCmd or NoteCmd or TaskAddCmd or TaskActivateCmd or TaskDoneCmd or InspectCmd)
            return new ExecOutcome(true, mode == InputMode.DryRun ? "dry-run" : "noop");

        if (cmd is PointAtCmd or PointElementCmd or DrawCmd or ClearInkCmd)
            return new ExecOutcome(true, "overlay");

        if (mode == InputMode.DryRun)
            return new ExecOutcome(true, "dry-run", Planned: [DescribePlan(cmd, region, frameW, frameH)]);

        if (cmd is OpenCmd openCmd)
            return ExecuteOpen(openCmd.Target);

        if (cmd is CopyRegionCmd)
            return ExecuteCopy(image);

        if (cmd is ReleaseKeyCmd rk && rk.Key == "all")
        {
            ReleaseAll();
            return new ExecOutcome(true, mode == InputMode.Drive ? "hid-events" : "pid-events");
        }

        if (mode == InputMode.Drive)
        {
            if (!driveConsent)
                return new ExecOutcome(false, "noop", "Drive mode requires consent in Settings > Safety.");
            return ExecuteDrive(cmd, target, region, frameW, frameH, shouldAbort, userInputCount, ct);
        }

        if (mode == InputMode.Background)
        {
            // Whole-screen Background mode: infer the target window from the command
            // point or active non-Saathi foreground window instead of failing with no_target_app.
            var effTarget = target;
            if (effTarget == null && cmd.Point is { } pt)
            {
                var sp = ToScreen(pt.X, pt.Y, region, frameW, frameH);
                effTarget = WindowList.TargetFromHwnd(Win32.WindowFromPoint(new Win32.POINT { X = sp.X, Y = sp.Y }), SelfPid);
            }
            effTarget ??= WindowList.ForegroundNonSelfTarget(SelfPid);
            if (effTarget == null)
                return new ExecOutcome(false, "noop", "no_target_app");
            return ExecuteBackground(cmd, effTarget, region, frameW, frameH, driveConsent, shouldAbort, userInputCount, ct);
        }

        return new ExecOutcome(false, "noop", "bad_command");
    }

    private static string DescribePlan(ParsedCommand cmd, double[] region, int frameW, int frameH)
    {
        (int sx, int sy) ToScreen(int fx, int fy) => (
            (int)Math.Round(region[0] + (double)fx / Math.Max(1, frameW) * region[2]),
            (int)Math.Round(region[1] + (double)fy / Math.Max(1, frameH) * region[3]));
        return cmd switch
        {
            ClickCmd c => $"click {ToScreen(c.X, c.Y).sx} {ToScreen(c.X, c.Y).sy} {c.Button.ToString().ToLowerInvariant()} x{c.Count}",
            DoubleCmd d => $"double {ToScreen(d.X, d.Y).sx} {ToScreen(d.X, d.Y).sy}",
            MoveCmd m => $"mouse_move {ToScreen(m.X, m.Y).sx} {ToScreen(m.X, m.Y).sy}",
            DragCmd dr => $"drag {ToScreen(dr.X1, dr.Y1).sx} {ToScreen(dr.X1, dr.Y1).sy} -> {ToScreen(dr.X2, dr.Y2).sx} {ToScreen(dr.X2, dr.Y2).sy}",
            ScrollCmd sc => $"scroll {ToScreen(sc.X, sc.Y).sx} {ToScreen(sc.X, sc.Y).sy} {sc.Dx} {sc.Dy}",
            TypeCmd t => $"type ({t.Text.Length} chars)",
            PressCmd p => $"press {string.Join("+", p.Keys)}",
            PressElementCmd pe => $"ax_press #{pe.N}",
            TypeElementCmd te => $"ax_value #{te.N} ({te.Text.Length} chars)",
            FocusElementCmd fe => $"ax_focus #{fe.N}",
            _ => cmd.Verb
        };
    }

    private ExecOutcome ExecuteBackground(
        ParsedCommand cmd,
        TargetBinding target,
        double[] region,
        int frameW,
        int frameH,
        bool driveConsent,
        Func<bool> shouldAbort,
        Func<long> userInputCount,
        CancellationToken ct)
    {
        switch (cmd)
        {
            case PressElementCmd pe:
                var pr = _ax.ActOnElement(pe.N, "press", null, target, background: true);
                return pr.Ok ? new ExecOutcome(true, pr.Via ?? "ax-press") : new ExecOutcome(false, "noop", pr.Error);

            case TypeElementCmd te:
                var tr = _ax.ActOnElement(te.N, "type", te.Text, target, background: true);
                return tr.Ok ? new ExecOutcome(true, tr.Via ?? "ax-value") : new ExecOutcome(false, "noop", tr.Error);

            case FocusElementCmd fe:
                var fr = _ax.ActOnElement(fe.N, "focus", null, target, background: true);
                return fr.Ok ? new ExecOutcome(true, fr.Via ?? "ax-focus") : new ExecOutcome(false, "noop", fr.Error);

            case ClickCmd c:
                return PostClicks(ToScreen(c.X, c.Y, region, frameW, frameH), c.Button, c.Count, target);

            case DoubleCmd d:
                return PostClicks(ToScreen(d.X, d.Y, region, frameW, frameH), MouseButton.Left, 2, target);

            case ScrollCmd sc:
                var sp = ToScreen(sc.X, sc.Y, region, frameW, frameH);
                var sh = Win32.WindowFromPoint(new Win32.POINT { X = sp.X, Y = sp.Y });
                if (!WindowList.IsOwnedBy(sh, target))
                    sh = FindTargetFocusWindow(target);
                if (sh == IntPtr.Zero) return new ExecOutcome(false, "noop", "off_target_window");
                nint lp = Win32.MakePointLParam(sp.X, sp.Y);
                // Protocol DY is pixels (>0 = down). Windows WM_MOUSEWHEEL is negative for down, ~120 per notch.
                if (sc.Dy != 0)
                {
                    short wheelY = (short)(-Math.Clamp(sc.Dy, -3600, 3600));
                    if (!Win32.PostMessageW(sh, Win32.WM_MOUSEWHEEL, (nuint)(((ushort)wheelY) << 16), lp))
                        return PostBlocked();
                }
                if (sc.Dx != 0)
                {
                    short wheelX = (short)Math.Clamp(sc.Dx, -3600, 3600);
                    if (!Win32.PostMessageW(sh, Win32.WM_MOUSEHWHEEL, (nuint)(((ushort)wheelX) << 16), lp))
                        return PostBlocked();
                }
                return new ExecOutcome(true, "pid-events");

            case TypeCmd t:
                var targetHwnd = FindTargetFocusWindow(target);
                if (targetHwnd == IntPtr.Zero) return new ExecOutcome(false, "noop", "off_target_window");
                foreach (char ch in t.Text.Replace("\r\n", "\n"))
                {
                    bool ok = ch == '\n'
                        ? PostKey(targetHwnd, 0x0D)
                        : ch == '\t'
                            ? PostKey(targetHwnd, 0x09)
                            : Win32.PostMessageW(targetHwnd, Win32.WM_CHAR, ch, 1);
                    if (!ok) return PostBlocked();
                }
                return new ExecOutcome(true, "pid-events");

            case PressCmd p:
                if (p.Keys.Length > 1)
                {
                    if (driveConsent)
                        return ExecuteDrive(cmd, target: null, region, frameW, frameH, shouldAbort, userInputCount, ct);
                    return new ExecOutcome(false, "noop", "background_focus: shortcuts with modifiers need Drive mode");
                }
                if (!VkMap.TryGetValue(p.Keys[0], out var vk))
                    return new ExecOutcome(false, "noop", $"bad_command: unavailable key {p.Keys[0]}");
                var kh = FindTargetFocusWindow(target);
                if (kh == IntPtr.Zero) return new ExecOutcome(false, "noop", "off_target_window");
                return PostKey(kh, vk) ? new ExecOutcome(true, "pid-events") : PostBlocked();

            case MoveCmd:
                return new ExecOutcome(true, "noop");

            default:
                return new ExecOutcome(false, "noop", "background_focus: this command needs Drive mode");
        }
    }

    private static ExecOutcome PostClicks((int X, int Y) screen, MouseButton btn, int count, TargetBinding target)
    {
        var pt = new Win32.POINT { X = screen.X, Y = screen.Y };
        var h = Win32.WindowFromPoint(pt);
        if (!WindowList.IsOwnedBy(h, target))
            return new ExecOutcome(false, "noop", "off_target_window");
        Win32.ScreenToClient(h, ref pt);
        nint lparam = Win32.MakePointLParam(pt.X, pt.Y);
        var (down, up, wdown) = btn switch
        {
            MouseButton.Right => (Win32.WM_RBUTTONDOWN, Win32.WM_RBUTTONUP, Win32.MK_RBUTTON),
            MouseButton.Middle => (Win32.WM_MBUTTONDOWN, Win32.WM_MBUTTONUP, Win32.MK_MBUTTON),
            _ => (Win32.WM_LBUTTONDOWN, Win32.WM_LBUTTONUP, Win32.MK_LBUTTON)
        };
        for (int i = 0; i < count; i++)
        {
            bool ok = i == 1 && btn == MouseButton.Left
                ? Win32.PostMessageW(h, Win32.WM_LBUTTONDBLCLK, wdown, lparam) && Win32.PostMessageW(h, up, 0, lparam)
                : Win32.PostMessageW(h, down, wdown, lparam) && Win32.PostMessageW(h, up, 0, lparam);
            if (!ok) return PostBlocked();
            if (i + 1 < count) Thread.Sleep(40);
        }
        return new ExecOutcome(true, "pid-events");
    }

    private static IntPtr FindTargetFocusWindow(TargetBinding target)
    {
        var windows = WindowList.WindowsForTarget(target);
        if (windows.Count == 0) return IntPtr.Zero;
        var top = windows[0].InputHwnd;
        uint tid = Win32.GetWindowThreadProcessId(top, out _);
        var gui = new Win32.GUITHREADINFO { cbSize = (uint)Marshal.SizeOf<Win32.GUITHREADINFO>() };
        if (Win32.GetGUIThreadInfo(tid, ref gui))
        {
            foreach (var cand in new[] { gui.hwndFocus, gui.hwndCaret, gui.hwndActive })
            {
                if (cand != IntPtr.Zero && WindowList.IsOwnedBy(cand, target))
                    return cand;
            }
        }
        return WindowList.IsOwnedBy(top, target) ? top : IntPtr.Zero;
    }

    private static bool PostKey(IntPtr hwnd, ushort vk)
    {
        uint scan = Win32.MapVirtualKeyW(vk, Win32.MAPVK_VK_TO_VSC);
        nint ext = ExtendedVks.Contains(vk) ? (1 << 24) : 0;
        nint downLp = 1 | ((nint)(scan & 0xFF) << 16) | ext;
        nint upLp = downLp | (1 << 30) | (unchecked((nint)0x80000000u));
        return Win32.PostMessageW(hwnd, Win32.WM_KEYDOWN, vk, downLp)
            && Win32.PostMessageW(hwnd, Win32.WM_KEYUP, vk, upLp);
    }

    private static ExecOutcome PostBlocked() =>
        new(false, "noop", "Input was blocked by Windows (target window may be elevated/Administrator or closed).");

    private ExecOutcome ExecuteDrive(
        ParsedCommand cmd,
        TargetBinding? target,
        double[] region,
        int frameW,
        int frameH,
        Func<bool> shouldAbort,
        Func<long> userInputCount,
        CancellationToken ct)
    {
        // Modifier guard: refuse while user physically holds a modifier we aren't holding.
        var modErr = CheckModifierGuard();
        if (modErr != null) return new ExecOutcome(false, "noop", modErr);

        // Element commands can still use UIA directly when available
        if (cmd is PressElementCmd pe)
        {
            var r = _ax.ActOnElement(pe.N, "press", null, target, background: false);
            if (r.Ok) return new ExecOutcome(true, r.Via ?? "ax-press");
            var el = _ax.LookupElement(pe.N);
            if (el == null) return new ExecOutcome(false, "noop", r.Error);
            cmd = new ClickCmd(el.X + el.W / 2, el.Y + el.H / 2, MouseButton.Left, 1);
        }
        else if (cmd is TypeElementCmd te)
        {
            var r = _ax.ActOnElement(te.N, "type", te.Text, target, background: false);
            if (r.Ok) return new ExecOutcome(true, r.Via ?? "ax-value");
            var el = _ax.LookupElement(te.N);
            if (el == null) return new ExecOutcome(false, "noop", r.Error);
            SendClick(ToScreen(el.X + el.W / 2, el.Y + el.H / 2, region, frameW, frameH), MouseButton.Left, 1, target);
            cmd = new TypeCmd(te.Text);
        }
        else if (cmd is FocusElementCmd fe)
        {
            var r = _ax.ActOnElement(fe.N, "focus", null, target, background: false);
            return r.Ok ? new ExecOutcome(true, r.Via ?? "ax-focus") : new ExecOutcome(false, "noop", r.Error);
        }

        switch (cmd)
        {
            case MoveCmd m:
                var mp = ToScreen(m.X, m.Y, region, frameW, frameH);
                if (target != null && !IsPointOnTarget(mp.X, mp.Y, target))
                    return new ExecOutcome(false, "noop", "off_target_window");
                return SmoothMoveTo(mp, CursorRole.Pointer, null, shouldAbort, userInputCount, ct)
                    ? new ExecOutcome(true, "hid-events")
                    : new ExecOutcome(false, "noop", ct.IsCancellationRequested || shouldAbort() ? "interrupted" : SendBlocked().Error);

            case ClickCmd c:
                return SendClick(ToScreen(c.X, c.Y, region, frameW, frameH), c.Button, c.Count, target, shouldAbort, userInputCount, ct);

            case DoubleCmd d:
                return SendClick(ToScreen(d.X, d.Y, region, frameW, frameH), MouseButton.Left, 2, target, shouldAbort, userInputCount, ct);

            case DragCmd dr:
                var p1 = ToScreen(dr.X1, dr.Y1, region, frameW, frameH);
                var p2 = ToScreen(dr.X2, dr.Y2, region, frameW, frameH);
                if (target != null && (!IsPointOnTarget(p1.X, p1.Y, target) || !IsPointOnTarget(p2.X, p2.Y, target)))
                    return new ExecOutcome(false, "noop", "off_target_window");
                if (!SmoothMoveTo(p1, CursorRole.Move, "Dragging", shouldAbort, userInputCount, ct))
                    return SendBlocked();
                if (!SendInputs([MouseInput(Win32.MOUSEEVENTF_LEFTDOWN)])) return SendBlocked();
                _heldMouseButton = "left";
                EmitVisual(p1.X, p1.Y, CursorRole.Grabbing, "Dragging");
                double dragDist = Math.Sqrt(Math.Pow(p2.X - p1.X, 2) + Math.Pow(p2.Y - p1.Y, 2));
                int steps = Math.Clamp((int)Math.Ceiling(dragDist / 28.0 / CursorSpeed.Factor()), 12, 30);
                var dragPts = ComputeSmoothPath(p1.X, p1.Y, p2.X, p2.Y, steps, arcScale: 0.0);
                long dragStartUsers = userInputCount();
                int dragSleepMs = Math.Clamp((int)Math.Round(9.0 / CursorSpeed.Factor()), 4, 16);
                foreach (var pt in dragPts)
                {
                    if (ct.IsCancellationRequested || shouldAbort() || userInputCount() != dragStartUsers)
                    {
                        ReleaseAll();
                        return new ExecOutcome(false, "noop", "interrupted");
                    }
                    SendInputs([MoveInput(pt.X, pt.Y)]);
                    EmitVisual(pt.X, pt.Y, CursorRole.Grabbing, "Dragging");
                    Thread.Sleep(dragSleepMs);
                }
                SendInputs([MouseInput(Win32.MOUSEEVENTF_LEFTUP)]);
                _heldMouseButton = null;
                EmitVisual(p2.X, p2.Y, CursorRole.Pointer);
                return new ExecOutcome(true, "hid-events");

            case ScrollCmd sc:
                var sp = ToScreen(sc.X, sc.Y, region, frameW, frameH);
                if (target != null && !IsPointOnTarget(sp.X, sp.Y, target))
                    return new ExecOutcome(false, "noop", "off_target_window");
                if (!SmoothMoveTo(sp, CursorRole.Move, "Scrolling", shouldAbort, userInputCount, ct))
                    return new ExecOutcome(false, "noop", ct.IsCancellationRequested || shouldAbort() ? "interrupted" : SendBlocked().Error);
                var inputs = new List<Win32.INPUT>();
                // Protocol DY is pixels (>0 = down). Windows MOUSEEVENTF_WHEEL is negative for down, ~120 per notch.
                if (sc.Dy != 0) inputs.Add(MouseInput(Win32.MOUSEEVENTF_WHEEL, unchecked((uint)(-Math.Clamp(sc.Dy, -3600, 3600)))));
                if (sc.Dx != 0) inputs.Add(MouseInput(Win32.MOUSEEVENTF_HWHEEL, unchecked((uint)Math.Clamp(sc.Dx, -3600, 3600))));
                return inputs.Count == 0 || SendInputs(inputs) ? new ExecOutcome(true, "hid-events") : SendBlocked();

            case PressCmd p:
                if (target != null && !WindowList.IsOwnedBy(Win32.GetForegroundWindow(), target))
                    return new ExecOutcome(false, "noop", "off_target_window");
                var vks = new List<ushort>();
                foreach (var k in p.Keys)
                {
                    if (!VkMap.TryGetValue(k, out var vk))
                        return new ExecOutcome(false, "noop", $"bad_command: unavailable key {k}");
                    vks.Add(vk);
                }
                var seq = new List<Win32.INPUT>();
                foreach (var vk in vks) seq.Add(VkInput(vk, up: false));
                for (int i = vks.Count - 1; i >= 0; i--) seq.Add(VkInput(vks[i], up: true));
                return SendInputs(seq) ? new ExecOutcome(true, "hid-events") : SendBlocked();

            case HoldKeyCmd hk:
                if (!VkMap.TryGetValue(hk.Key, out var hvk))
                    return new ExecOutcome(false, "noop", $"bad_command: unavailable key {hk.Key}");
                if (!SendInputs([VkInput(hvk, up: false)])) return SendBlocked();
                _heldKeys.Add(hk.Key);
                return new ExecOutcome(true, "hid-events");

            case ReleaseKeyCmd rk:
                if (VkMap.TryGetValue(rk.Key, out var rvk)) SendInputs([VkInput(rvk, up: true)]);
                _heldKeys.Remove(rk.Key);
                return new ExecOutcome(true, "hid-events");

            case HoldMouseCmd hm:
                uint mf = hm.Button switch
                {
                    MouseButton.Right => Win32.MOUSEEVENTF_RIGHTDOWN,
                    MouseButton.Middle => Win32.MOUSEEVENTF_MIDDLEDOWN,
                    _ => Win32.MOUSEEVENTF_LEFTDOWN
                };
                if (!SendInputs([MouseInput(mf)])) return SendBlocked();
                _heldMouseButton = hm.Button.ToString().ToLowerInvariant();
                return new ExecOutcome(true, "hid-events");

            case ReleaseMouseCmd:
                ReleaseHeldMouse();
                return new ExecOutcome(true, "hid-events");

            case TypeCmd t:
                return DriveType(t.Text, target, shouldAbort, userInputCount, ct);

            default:
                return new ExecOutcome(false, "noop", "bad_command");
        }
    }

    private int EffectiveTypeGapMs => CursorSpeed switch
    {
        CursorSpeed.Slow => 26,
        CursorSpeed.Fast => 6,
        _ => 14
    };

    public static List<Win32.INPUT> BuildKeyEventsForRune(System.Text.Rune rune)
    {
        int val = rune.Value;
        if (val is '\n' or '\r')
            return [VkInput(0x0D, false), VkInput(0x0D, true)];
        if (val == '\t')
            return [VkInput(0x09, false), VkInput(0x09, true)];
        var s = rune.ToString();
        if (s.Length == 1)
            return [UnicodeInput(s[0], up: false), UnicodeInput(s[0], up: true)];
        // Surrogate pair (emoji / supplementary Unicode plane): keep down/up paired cleanly.
        var list = new List<Win32.INPUT>(s.Length * 2);
        foreach (char ch in s) list.Add(UnicodeInput(ch, up: false));
        foreach (char ch in s) list.Add(UnicodeInput(ch, up: true));
        return list;
    }

    public static List<(int X, int Y)> ComputeSmoothPath(double x0, double y0, double x1, double y1, int steps, double arcScale = 0.06)
    {
        var pts = new List<(int, int)>(Math.Max(1, steps));
        int count = Math.Max(1, steps);
        double dx = x1 - x0;
        double dy = y1 - y0;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        double arc = dist > 140 ? Math.Min(dist * arcScale, 36.0) : 0.0;
        double nx = dist > 1e-6 ? -dy / dist : 0.0;
        double ny = dist > 1e-6 ? dx / dist : 0.0;

        for (int i = 1; i <= count; i++)
        {
            double rawT = (double)i / count;
            // Smooth ease-in-out cubic
            double t = rawT < 0.5
                ? 4.0 * rawT * rawT * rawT
                : 1.0 - Math.Pow(-2.0 * rawT + 2.0, 3.0) / 2.0;
            double lift = Math.Sin(rawT * Math.PI) * arc;
            int px = i == count ? (int)Math.Round(x1) : (int)Math.Round(x0 + dx * t + nx * lift);
            int py = i == count ? (int)Math.Round(y1) : (int)Math.Round(y0 + dy * t + ny * lift);
            pts.Add((px, py));
        }
        return pts;
    }

    private void EmitVisual(double screenX, double screenY, CursorRole role, string? label = null, bool ripple = false)
    {
        try { OnCursorVisual?.Invoke(new CursorVisualEvent(screenX, screenY, role, label, ripple)); }
        catch { }
    }

    private bool SmoothMoveTo(
        (int X, int Y) dest,
        CursorRole role,
        string? label,
        Func<bool>? shouldAbort,
        Func<long>? userInputCount,
        CancellationToken ct)
    {
        if (!SmoothCursor)
        {
            EmitVisual(dest.X, dest.Y, role, label);
            return SendInputs([MoveInput(dest.X, dest.Y)]);
        }

        var (sx, sy) = ScreenCapture.CursorPosition();
        double dist = Math.Sqrt(Math.Pow(dest.X - sx, 2) + Math.Pow(dest.Y - sy, 2));
        if (dist < 10.0)
        {
            EmitVisual(dest.X, dest.Y, role, label);
            return SendInputs([MoveInput(dest.X, dest.Y)]);
        }

        int steps = Math.Clamp((int)Math.Ceiling(dist / 42.0 / CursorSpeed.Factor()), 6, 26);
        int sleepMs = Math.Clamp((int)Math.Round(7.0 / CursorSpeed.Factor()), 3, 14);
        long startUsers = userInputCount?.Invoke() ?? 0;
        var path = ComputeSmoothPath(sx, sy, dest.X, dest.Y, steps);
        foreach (var pt in path)
        {
            if (ct.IsCancellationRequested || shouldAbort?.Invoke() == true || (userInputCount != null && userInputCount() != startUsers))
                return false;
            if (!SendInputs([MoveInput(pt.X, pt.Y)]))
                return false;
            EmitVisual(pt.X, pt.Y, role, label);
            Thread.Sleep(sleepMs);
        }
        return true;
    }

    private ExecOutcome DriveType(string raw, TargetBinding? target, Func<bool> shouldAbort, Func<long> userInputCount, CancellationToken ct)
    {
        var text = raw.Replace("\r\n", "\n");
        if (text.Length > 1000)
            return new ExecOutcome(false, "noop", "bad_command: type line over 1000 chars on Windows; split it into shorter parts");
        if (target != null && !WindowList.IsOwnedBy(Win32.GetForegroundWindow(), target))
            return new ExecOutcome(false, "noop", "off_target_window");

        var (cx, cy) = ScreenCapture.CursorPosition();
        var preview = text.Replace('\n', ' ').Trim();
        if (preview.Length > 26) preview = preview[..26] + "…";
        var label = preview.Length > 0 ? $"Typing: {preview}" : "Typing";
        EmitVisual(cx, cy, CursorRole.Text, label);

        int gap = EffectiveTypeGapMs;
        long startUserCount = userInputCount();
        int idx = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (idx > 0)
            {
                Thread.Sleep(gap);
                if (ct.IsCancellationRequested || shouldAbort() || userInputCount() != startUserCount)
                {
                    ReleaseAll();
                    return new ExecOutcome(false, "noop", "interrupted");
                }
                if (CheckModifierGuard() != null)
                {
                    ReleaseAll();
                    return new ExecOutcome(false, "noop", "interrupted: modifier pressed");
                }
                if (target != null && !WindowList.IsOwnedBy(Win32.GetForegroundWindow(), target))
                {
                    ReleaseAll();
                    return new ExecOutcome(false, "noop", "off_target_window");
                }
            }

            var recs = BuildKeyEventsForRune(rune);
            if (!SendInputs(recs))
            {
                ReleaseAll();
                return SendBlocked();
            }
            idx++;
        }
        EmitVisual(cx, cy, CursorRole.Pointer);
        return new ExecOutcome(true, "hid-events");
    }

    private ExecOutcome SendClick(
        (int X, int Y) p,
        MouseButton btn,
        int count,
        TargetBinding? target,
        Func<bool>? shouldAbort = null,
        Func<long>? userInputCount = null,
        CancellationToken ct = default)
    {
        if (target != null && !IsPointOnTarget(p.X, p.Y, target))
            return new ExecOutcome(false, "noop", "off_target_window");
        if (!SmoothMoveTo(p, CursorRole.Link, null, shouldAbort, userInputCount, ct))
            return new ExecOutcome(false, "noop", ct.IsCancellationRequested || shouldAbort?.Invoke() == true ? "interrupted" : SendBlocked().Error);
        var (down, up) = btn switch
        {
            MouseButton.Right => (Win32.MOUSEEVENTF_RIGHTDOWN, Win32.MOUSEEVENTF_RIGHTUP),
            MouseButton.Middle => (Win32.MOUSEEVENTF_MIDDLEDOWN, Win32.MOUSEEVENTF_MIDDLEUP),
            _ => (Win32.MOUSEEVENTF_LEFTDOWN, Win32.MOUSEEVENTF_LEFTUP)
        };
        for (int i = 0; i < count; i++)
        {
            EmitVisual(p.X, p.Y, CursorRole.Link, ripple: true);
            if (!SendInputs([MouseInput(down)]))
                return SendBlocked();
            Thread.Sleep(18);
            if (!SendInputs([MouseInput(up)]))
                return SendBlocked();
            if (i + 1 < count) Thread.Sleep(45);
        }
        return new ExecOutcome(true, "hid-events");
    }

    public List<string> ReleaseAll()
    {
        var released = new List<string>();
        foreach (var k in _heldKeys.ToList())
        {
            if (VkMap.TryGetValue(k, out var vk)) SendInputs([VkInput(vk, up: true)]);
            released.Add(k);
        }
        _heldKeys.Clear();
        if (_heldMouseButton != null)
        {
            released.Add($"mouse:{_heldMouseButton}");
            ReleaseHeldMouse();
        }
        return released;
    }

    private void ReleaseHeldMouse()
    {
        if (_heldMouseButton == null) return;
        uint f = _heldMouseButton switch
        {
            "right" => Win32.MOUSEEVENTF_RIGHTUP,
            "middle" => Win32.MOUSEEVENTF_MIDDLEUP,
            _ => Win32.MOUSEEVENTF_LEFTUP
        };
        SendInputs([MouseInput(f)]);
        _heldMouseButton = null;
    }

    private string? CheckModifierGuard()
    {
        var heldVks = _heldKeys.Select(k => VkMap.TryGetValue(k, out var vk) ? vk : (ushort)0).ToHashSet();
        foreach (var vk in GuardedModifiers)
        {
            if (heldVks.Contains(vk)) continue;
            if ((Win32.GetAsyncKeyState(vk) & 0x8000) != 0)
                return "A modifier key is held down. Release it and try again.";
        }
        return null;
    }

    private static bool IsPointOnTarget(int sx, int sy, TargetBinding target) =>
        WindowList.IsOwnedBy(Win32.WindowFromPoint(new Win32.POINT { X = sx, Y = sy }), target);

    private static (int X, int Y) ToScreen(int fx, int fy, double[] region, int frameW, int frameH) => (
        (int)Math.Round(region[0] + (double)fx / Math.Max(1, frameW) * region[2]),
        (int)Math.Round(region[1] + (double)fy / Math.Max(1, frameH) * region[3]));

    private static Win32.INPUT MoveInput(int x, int y)
    {
        int left = Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN);
        int top = Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN);
        int w = Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN);
        int h = Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN);
        int nx = w <= 1 ? 0 : Math.Clamp((int)Math.Round((x - left) * 65535.0 / (w - 1)), 0, 65535);
        int ny = h <= 1 ? 0 : Math.Clamp((int)Math.Round((y - top) * 65535.0 / (h - 1)), 0, 65535);
        return MouseInput(Win32.MOUSEEVENTF_MOVE | Win32.MOUSEEVENTF_ABSOLUTE | Win32.MOUSEEVENTF_VIRTUALDESK, data: 0, dx: nx, dy: ny);
    }

    private static Win32.INPUT MouseInput(uint flags, uint data = 0, int dx = 0, int dy = 0) => new()
    {
        type = Win32.INPUT_MOUSE,
        u = new Win32.INPUTUNION
        {
            mi = new Win32.MOUSEINPUT
            {
                dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = Win32.OUR_TAG
            }
        }
    };

    private static Win32.INPUT VkInput(ushort vk, bool up)
    {
        ushort scan = (ushort)(Win32.MapVirtualKeyW(vk, Win32.MAPVK_VK_TO_VSC) & 0xFF);
        uint flags = (up ? Win32.KEYEVENTF_KEYUP : 0) | (ExtendedVks.Contains(vk) ? Win32.KEYEVENTF_EXTENDEDKEY : 0);
        return new Win32.INPUT
        {
            type = Win32.INPUT_KEYBOARD,
            u = new Win32.INPUTUNION
            {
                ki = new Win32.KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags, dwExtraInfo = Win32.OUR_TAG }
            }
        };
    }

    private static Win32.INPUT UnicodeInput(char ch, bool up) => new()
    {
        type = Win32.INPUT_KEYBOARD,
        u = new Win32.INPUTUNION
        {
            ki = new Win32.KEYBDINPUT
            {
                wVk = 0,
                wScan = ch,
                dwFlags = Win32.KEYEVENTF_UNICODE | (up ? Win32.KEYEVENTF_KEYUP : 0),
                dwExtraInfo = Win32.OUR_TAG
            }
        }
    };

    private static bool SendInputs(List<Win32.INPUT> inputs)
    {
        if (inputs.Count == 0) return true;
        var arr = inputs.ToArray();
        uint sent = Win32.SendInput((uint)arr.Length, arr, Marshal.SizeOf<Win32.INPUT>());
        return sent == arr.Length;
    }

    private static ExecOutcome SendBlocked() =>
        new(false, "noop", "SendInput was blocked by Windows (target window may be running as administrator).");

    private static ExecOutcome ExecuteOpen(string target)
    {
        try
        {
            var trimmed = target.Trim();
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            {
                if (uri.Scheme is not ("http" or "https" or "mailto"))
                    return new ExecOutcome(false, "noop", "open_scheme_refused: only http, https and mailto links are allowed");
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                return new ExecOutcome(true, "noop");
            }

            // Common folders
            var folder = trimmed.ToLowerInvariant() switch
            {
                "downloads" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
                "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                _ => null
            };
            if (folder != null && Directory.Exists(folder))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
                return new ExecOutcome(true, "noop");
            }

            // Safe app launch lookup (friendly Windows aliases, PATH, Start Menu shortcuts, bare domains)
            var exeAlias = trimmed.ToLowerInvariant() switch
            {
                "notepad" => "notepad.exe",
                "calculator" or "calc" => "calc.exe",
                "explorer" or "files" or "file explorer" => "explorer.exe",
                "paint" => "mspaint.exe",
                "settings" or "windows settings" => "ms-settings:",
                "terminal" or "windows terminal" => "wt.exe",
                "cmd" or "command prompt" => "cmd.exe",
                "powershell" => "powershell.exe",
                "browser" or "edge" or "microsoft edge" => "msedge.exe",
                "chrome" or "google chrome" => "chrome.exe",
                "firefox" or "mozilla firefox" => "firefox.exe",
                "vscode" or "vs code" or "visual studio code" or "code" => "code.cmd",
                "word" or "microsoft word" => "winword.exe",
                "excel" or "microsoft excel" => "excel.exe",
                "powerpoint" or "microsoft powerpoint" => "powerpnt.exe",
                "outlook" => "outlook.exe",
                "task manager" => "taskmgr.exe",
                "control panel" => "control.exe",
                _ => null
            };
            if (exeAlias != null)
            {
                Process.Start(new ProcessStartInfo(exeAlias) { UseShellExecute = true });
                return new ExecOutcome(true, "noop");
            }

            var onPath = BrainLaunch.FindOnPath(trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed : trimmed + ".exe")
                         ?? BrainLaunch.FindOnPath(trimmed + ".cmd");
            if (onPath != null)
            {
                Process.Start(new ProcessStartInfo(onPath) { UseShellExecute = true });
                return new ExecOutcome(true, "noop");
            }

            // Start Menu shortcut lookup (finds Comet, ChatGPT, LibreOffice, Antigravity, etc.)
            var lnk = FindStartMenuShortcut(trimmed);
            if (lnk != null)
            {
                Process.Start(new ProcessStartInfo(lnk) { UseShellExecute = true });
                return new ExecOutcome(true, "noop");
            }

            // Bare domain fallback (e.g., open "youtube.com")
            if (!trimmed.Contains(' ') && trimmed.Contains('.') && !trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                Uri.TryCreate("https://" + trimmed, UriKind.Absolute, out var webUri))
            {
                Process.Start(new ProcessStartInfo(webUri.AbsoluteUri) { UseShellExecute = true });
                return new ExecOutcome(true, "noop");
            }

            return new ExecOutcome(false, "noop", $"Could not find app \"{trimmed}\"");
        }
        catch (Exception ex)
        {
            return new ExecOutcome(false, "noop", $"open failed: {ex.Message}");
        }
    }

    private static string? FindStartMenuShortcut(string name)
    {
        if (_startMenuCache == null)
        {
            var found = new List<(string Name, string Path)>();
            foreach (var dir in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            })
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories))
                        found.Add((System.IO.Path.GetFileNameWithoutExtension(f), f));
                }
                catch { }
            }
            _startMenuCache = found;
        }
        var q = name.Trim();
        return _startMenuCache.FirstOrDefault(x => string.Equals(x.Name, q, StringComparison.OrdinalIgnoreCase)).Path
               ?? _startMenuCache.FirstOrDefault(x => x.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).Path;
    }

    private static ExecOutcome ExecuteCopy(CommandImage? image)
    {
        if (image == null || string.IsNullOrEmpty(image.Png))
            return new ExecOutcome(false, "noop", "bad_command: copy missing image");
        try
        {
            var bytes = Convert.FromBase64String(image.Png);
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                using var ms = new MemoryStream(bytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                System.Windows.Clipboard.SetImage(bmp);
            });
            return new ExecOutcome(true, "noop");
        }
        catch (Exception ex)
        {
            return new ExecOutcome(false, "noop", $"copy failed: {ex.Message}");
        }
    }
}
