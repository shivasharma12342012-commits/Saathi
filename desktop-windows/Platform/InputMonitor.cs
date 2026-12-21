using System.Runtime.InteropServices;
using Saathi.Windows.Core;
using Shortcut = Saathi.Windows.Core.Shortcut;

namespace Saathi.Windows.Platform;

/// <summary>
/// Listen-only WH_KEYBOARD_LL + WH_MOUSE_LL monitor on a dedicated Win32 message loop thread.
/// Never swallows user input (always calls CallNextHookEx), ignores OUR_TAG events.
/// Handles:
/// - Esc once (clear drawings) and Esc twice within 1.0 s (stop everything in every mode)
/// - Push-to-talk hold/release shortcut
/// - Open popover shortcut &amp; optional extra Stop shortcut
/// - User takeover detection while Saathi is acting
/// </summary>
public sealed class InputMonitor : IDisposable
{
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _kbHook, _msHook;
    private Win32.LowLevelHookProc? _kbProc, _msProc;
    private readonly ManualResetEventSlim _ready = new(false);

    private long _lastEscMs;
    private long _userInputCount;
    private int _lastMouseX = int.MinValue, _lastMouseY = int.MinValue;
    private bool _talkHeld;
    private bool _ctrlDown, _altDown, _shiftDown, _winDown;

    public Shortcut TalkShortcut { get; set; } = Shortcut.DefaultTalk;
    public Shortcut? OpenShortcut { get; set; } = Shortcut.DefaultOpen;
    public Shortcut? StopShortcut { get; set; }
    public double MouseTolerancePx { get; set; } = 18.0;
    public string? Error { get; private set; }
    public bool Running { get; private set; }

    public long UserInputCount => Interlocked.Read(ref _userInputCount);

    public event Action? SingleEscape;
    public event Action? DoubleEscape;
    public event Action? UserTakeover;
    public event Action? TalkPressed;
    public event Action? TalkReleased;
    public event Action? OpenPressed;
    public event Action? StopPressed;

    public void Start()
    {
        if (Running) return;
        _ready.Reset();
        Error = null;
        _thread = new Thread(HookThread) { IsBackground = true, Name = "saathi-input-monitor" };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    private void HookThread()
    {
        Win32.PeekMessageW(out _, IntPtr.Zero, 0, 0, 0);
        _threadId = Win32.GetCurrentThreadId();
        _kbProc = KeyboardHookCallback;
        _msProc = MouseHookCallback;
        var mod = Win32.GetModuleHandleW(null);
        _kbHook = Win32.SetWindowsHookExW(Win32.WH_KEYBOARD_LL, _kbProc, mod, 0);
        if (_kbHook == IntPtr.Zero)
        {
            Error = $"Could not install keyboard hook (Win32 error {Marshal.GetLastWin32Error()})";
            _ready.Set();
            return;
        }
        _msHook = Win32.SetWindowsHookExW(Win32.WH_MOUSE_LL, _msProc, mod, 0);
        if (_msHook == IntPtr.Zero)
        {
            Error = $"Could not install mouse hook (Win32 error {Marshal.GetLastWin32Error()})";
            Win32.UnhookWindowsHookEx(_kbHook);
            _kbHook = IntPtr.Zero;
            _ready.Set();
            return;
        }
        Running = true;
        _ready.Set();
        try
        {
            while (true)
            {
                int ret = Win32.GetMessageW(out var msg, IntPtr.Zero, 0, 0);
                if (ret == -1)
                {
                    Error = $"Hook message loop failed (Win32 error {Marshal.GetLastWin32Error()})";
                    DoubleEscape?.Invoke(); // fail-safe stop
                    break;
                }
                if (ret == 0) break;
                Win32.TranslateMessage(ref msg);
                Win32.DispatchMessageW(ref msg);
            }
        }
        finally
        {
            Running = false;
            if (_kbHook != IntPtr.Zero) { Win32.UnhookWindowsHookEx(_kbHook); _kbHook = IntPtr.Zero; }
            if (_msHook != IntPtr.Zero) { Win32.UnhookWindowsHookEx(_msHook); _msHook = IntPtr.Zero; }
        }
    }

    private ShortcutMods CurrentMods()
    {
        var m = ShortcutMods.None;
        if (_ctrlDown) m |= ShortcutMods.Ctrl;
        if (_altDown) m |= ShortcutMods.Alt;
        if (_shiftDown) m |= ShortcutMods.Shift;
        if (_winDown) m |= ShortcutMods.Win;
        return m;
    }

    private void TrackModifier(uint vk, bool down)
    {
        switch (vk)
        {
            case 0xA2 or 0xA3 or 0x11: _ctrlDown = down; break;
            case 0xA4 or 0xA5 or 0x12: _altDown = down; break;
            case 0xA0 or 0xA1 or 0x10: _shiftDown = down; break;
            case 0x5B or 0x5C: _winDown = down; break;
        }
    }

    private nint KeyboardHookCallback(int nCode, nuint wParam, nint lParam)
    {
        if (nCode == Win32.HC_ACTION)
        {
            var info = Marshal.PtrToStructure<Win32.KBDLLHOOKSTRUCT>(lParam);
            if (info.dwExtraInfo != Win32.OUR_TAG)
            {
                uint msg = (uint)wParam;
                bool isDown = msg is Win32.WM_KEYDOWN or Win32.WM_SYSKEYDOWN;
                bool isUp = msg is Win32.WM_KEYUP or Win32.WM_SYSKEYUP;
                uint vk = info.vkCode;

                if (isDown || isUp)
                {
                    TrackModifier(vk, isDown);
                    var mods = CurrentMods();

                    if (isDown)
                    {
                        Interlocked.Increment(ref _userInputCount);

                        if (vk == Shortcut.VkEscape)
                        {
                            long now = Environment.TickCount64;
                            long prev = Interlocked.Exchange(ref _lastEscMs, now);
                            if (now - prev <= 1000)
                                ThreadPool.QueueUserWorkItem(_ => DoubleEscape?.Invoke());
                            else
                                ThreadPool.QueueUserWorkItem(_ => SingleEscape?.Invoke());
                            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
                        }

                        if (!_talkHeld && vk == TalkShortcut.VkCode && mods == TalkShortcut.Mods)
                        {
                            _talkHeld = true;
                            ThreadPool.QueueUserWorkItem(_ => TalkPressed?.Invoke());
                            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
                        }

                        if (OpenShortcut is { } open && vk == open.VkCode && mods == open.Mods)
                        {
                            ThreadPool.QueueUserWorkItem(_ => OpenPressed?.Invoke());
                            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
                        }

                        if (StopShortcut is { } stop && vk == stop.VkCode && mods == stop.Mods)
                        {
                            ThreadPool.QueueUserWorkItem(_ => StopPressed?.Invoke());
                            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
                        }

                        if (vk is not (0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x10 or 0x11 or 0x12 or 0x5B or 0x5C))
                            ThreadPool.QueueUserWorkItem(_ => UserTakeover?.Invoke());
                    }
                    else if (isUp && _talkHeld && (vk == TalkShortcut.VkCode || vk is 0xA2 or 0xA3 or 0x11 or 0xA4 or 0xA5 or 0x12 or 0xA0 or 0xA1 or 0x10 or 0x5B or 0x5C))
                    {
                        if (vk == TalkShortcut.VkCode || (TalkShortcut.Mods & CurrentMods()) != TalkShortcut.Mods)
                        {
                            _talkHeld = false;
                            ThreadPool.QueueUserWorkItem(_ => TalkReleased?.Invoke());
                        }
                    }
                }
            }
        }
        return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
    }

    private nint MouseHookCallback(int nCode, nuint wParam, nint lParam)
    {
        if (nCode == Win32.HC_ACTION)
        {
            var info = Marshal.PtrToStructure<Win32.MSLLHOOKSTRUCT>(lParam);
            if (info.dwExtraInfo != Win32.OUR_TAG)
            {
                uint msg = (uint)wParam;
                if (msg is Win32.WM_LBUTTONDOWN or Win32.WM_RBUTTONDOWN or Win32.WM_MBUTTONDOWN or Win32.WM_XBUTTONDOWN or Win32.WM_MOUSEWHEEL or Win32.WM_MOUSEHWHEEL)
                {
                    Interlocked.Increment(ref _userInputCount);
                    ThreadPool.QueueUserWorkItem(_ => UserTakeover?.Invoke());
                }
                else if (msg == Win32.WM_MOUSEMOVE)
                {
                    if (_lastMouseX != int.MinValue)
                    {
                        double dx = info.pt.X - _lastMouseX;
                        double dy = info.pt.Y - _lastMouseY;
                        if (Math.Sqrt(dx * dx + dy * dy) >= MouseTolerancePx)
                        {
                            _lastMouseX = info.pt.X;
                            _lastMouseY = info.pt.Y;
                            ThreadPool.QueueUserWorkItem(_ => UserTakeover?.Invoke());
                        }
                    }
                    else
                    {
                        _lastMouseX = info.pt.X;
                        _lastMouseY = info.pt.Y;
                    }
                }
            }
        }
        return Win32.CallNextHookEx(_msHook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_threadId != 0)
            Win32.PostThreadMessageW(_threadId, Win32.WM_QUIT, 0, 0);
        if (_thread != null && _thread.IsAlive && _thread != Thread.CurrentThread)
            _thread.Join(TimeSpan.FromSeconds(2));
        _ready.Dispose();
    }
}
