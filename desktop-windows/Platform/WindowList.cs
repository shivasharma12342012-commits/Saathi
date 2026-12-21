using System.IO;
using System.Text;
using Saathi.Windows.Core;

namespace Saathi.Windows.Platform;

public sealed record WindowEntry(
    IntPtr Hwnd,
    uint Pid,
    ulong StartTime,
    string ExeName,
    string Title,
    string ClassName,
    IntPtr InputHwnd,
    Rect Bounds,
    bool IsIconic);

public static class WindowList
{
    public const string FrameHostClass = "ApplicationFrameWindow";

    private static readonly HashSet<string> ExcludedAxClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"
    };

    public static ulong? GetProcessStartTime(uint pid)
    {
        if (pid == 0) return null;
        var h = Win32.OpenProcess(Win32.PROCESS_QUERY_LIMITED_INFORMATION | Win32.PROCESS_SYNCHRONIZE, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            if (Win32.WaitForSingleObject(h, 0) != Win32.WAIT_TIMEOUT)
                return null; // exited
            if (!Win32.GetProcessTimes(h, out var created, out _, out _, out _))
                return null;
            ulong t = ((ulong)created.HighDateTime << 32) | created.LowDateTime;
            return t == 0 ? null : t;
        }
        finally
        {
            Win32.CloseHandle(h);
        }
    }

    public static string? GetProcessImagePath(uint pid)
    {
        if (pid == 0) return null;
        var h = Win32.OpenProcess(Win32.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint len = (uint)sb.Capacity;
            return Win32.QueryFullProcessImageNameW(h, 0, sb, ref len) ? sb.ToString(0, (int)len) : null;
        }
        finally
        {
            Win32.CloseHandle(h);
        }
    }

    public static string GetClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        int n = Win32.GetClassNameW(hwnd, sb, sb.Capacity);
        return n > 0 ? sb.ToString(0, n) : "";
    }

    public static string GetTitle(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        int n = Win32.GetWindowTextW(hwnd, sb, sb.Capacity);
        return n > 0 ? sb.ToString(0, n) : "";
    }

    public static uint GetPid(IntPtr hwnd)
    {
        Win32.GetWindowThreadProcessId(hwnd, out var pid);
        return pid;
    }

    public static (uint Pid, IntPtr Root) ResolveOwner(IntPtr hwnd, string className)
    {
        uint pid = GetPid(hwnd);
        if (className == FrameHostClass)
        {
            var path = GetProcessImagePath(pid);
            if (path != null && Path.GetFileName(path).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            {
                var found = (Pid: pid, Root: hwnd);
                Win32.EnumChildWindows(hwnd, (child, _) =>
                {
                    uint cpid = GetPid(child);
                    if (cpid != 0 && cpid != pid && GetClassName(child) == "Windows.UI.Core.CoreWindow")
                    {
                        found = (cpid, child);
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
                return found;
            }
        }
        return (pid, hwnd);
    }

    public static List<WindowEntry> EnumerateVisible(bool includeSelf = false)
    {
        uint myPid = Win32.GetCurrentProcessId();
        var startCache = new Dictionary<uint, ulong?>();
        ulong? StartOf(uint pid) => startCache.TryGetValue(pid, out var s) ? s : (startCache[pid] = GetProcessStartTime(pid));

        var result = new List<WindowEntry>();
        Win32.EnumWindows((hwnd, _) =>
        {
            if (!Win32.IsWindowVisible(hwnd)) return true;
            if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0)
                return true;
            nint ex = Win32.GetWindowLongPtrW(hwnd, Win32.GWL_EXSTYLE);
            if ((ex & Win32.WS_EX_TOOLWINDOW) != 0 && (ex & Win32.WS_EX_APPWINDOW) == 0)
                return true;

            bool iconic = Win32.IsIconic(hwnd);
            Win32.RECT r;
            if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_EXTENDED_FRAME_BOUNDS, out r, System.Runtime.InteropServices.Marshal.SizeOf<Win32.RECT>()) != 0)
                Win32.GetWindowRect(hwnd, out r);
            if (!iconic && (r.Right <= r.Left || r.Bottom <= r.Top)) return true;

            var cls = GetClassName(hwnd);
            var (pid, inputHwnd) = ResolveOwner(hwnd, cls);
            if (!includeSelf && pid == myPid) return true;
            var start = StartOf(pid);
            if (start == null) return true;

            var img = GetProcessImagePath(pid);
            var exe = img != null ? Path.GetFileNameWithoutExtension(img) : "";
            result.Add(new WindowEntry(
                hwnd,
                pid,
                start.Value,
                exe,
                GetTitle(hwnd),
                cls,
                inputHwnd,
                new Rect(r.Left, r.Top, Math.Max(0, r.Right - r.Left), Math.Max(0, r.Bottom - r.Top)),
                iconic));
            return true;
        }, IntPtr.Zero);

        return result;
    }

    public static bool IsAxWindow(WindowEntry w) => !ExcludedAxClasses.Contains(w.ClassName);

    public static TargetBinding? FindTarget(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var wanted = name.Trim();
        if (wanted.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) wanted = wanted[..^4];
        var windows = EnumerateVisible();
        var match = windows.FirstOrDefault(w =>
            !w.IsIconic && (string.Equals(w.ExeName, wanted, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(w.Title, wanted, StringComparison.OrdinalIgnoreCase)));
        match ??= windows.FirstOrDefault(w =>
            !w.IsIconic && !string.IsNullOrEmpty(w.Title) &&
            w.Title.Contains(wanted, StringComparison.OrdinalIgnoreCase));
        if (match == null) return null;
        return new TargetBinding(match.Pid, match.StartTime, match.ExeName.Length > 0 ? match.ExeName : wanted);
    }

    public static List<WindowEntry> WindowsForTarget(TargetBinding target)
    {
        if (GetProcessStartTime(target.Pid) != target.StartTime) return [];
        return EnumerateVisible()
            .Where(w => w.Pid == target.Pid && w.StartTime == target.StartTime && !w.IsIconic)
            .ToList();
    }

    public static bool IsOwnedBy(IntPtr hwnd, TargetBinding target)
    {
        if (hwnd == IntPtr.Zero) return false;
        var (pid, _) = ResolveOwner(hwnd, GetClassName(hwnd));
        if (pid != target.Pid)
        {
            uint rawPid = GetPid(hwnd);
            if (rawPid != target.Pid) return false;
        }
        return GetProcessStartTime(target.Pid) == target.StartTime;
    }

    public static TargetBinding? ForegroundNonSelfTarget(uint selfPid)
    {
        var fg = Win32.GetForegroundWindow();
        var t = TargetFromHwnd(fg, selfPid);
        if (t != null) return t;
        var first = EnumerateVisible().FirstOrDefault(w =>
            w.Pid != selfPid && !w.IsIconic && IsAxWindow(w) &&
            !w.ExeName.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase) &&
            !w.ExeName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase));
        return first == null ? null : new TargetBinding(first.Pid, first.StartTime, first.ExeName.Length > 0 ? first.ExeName : "app");
    }

    public static TargetBinding? TargetFromHwnd(IntPtr hwnd, uint selfPid)
    {
        if (hwnd == IntPtr.Zero) return null;
        var cls = GetClassName(hwnd);
        if (ExcludedAxClasses.Contains(cls)) return null;
        var (pid, _) = ResolveOwner(hwnd, cls);
        if (pid == 0 || pid == selfPid) return null;
        var start = GetProcessStartTime(pid);
        if (start == null) return null;
        var img = GetProcessImagePath(pid);
        var exe = img != null ? Path.GetFileNameWithoutExtension(img) : "app";
        return new TargetBinding(pid, start.Value, exe);
    }

    public static string? ForegroundAppName(TargetBinding? bound)
    {
        var fg = Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero) return null;
        var (pid, _) = ResolveOwner(fg, GetClassName(fg));
        if (bound != null)
            return pid == bound.Pid && GetProcessStartTime(pid) == bound.StartTime ? bound.Name : null;
        var img = GetProcessImagePath(pid);
        return img != null ? Path.GetFileNameWithoutExtension(img) : null;
    }

    public static List<string> RunningAppNames()
    {
        return EnumerateVisible()
            .Where(w => !string.IsNullOrWhiteSpace(w.ExeName) &&
                        !w.ExeName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) &&
                        !w.ExeName.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase) &&
                        !w.ExeName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase))
            .Select(w => w.ExeName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
