using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Saathi.Windows.Core;

namespace Saathi.Windows.UI;

/// <summary>
/// Windows System Tray icon (NotifyIcon) with flat geometric Saathi concentric-arcs mark + status dot,
/// left-click popover toggle, and right-click context menu.
/// </summary>
public sealed class TrayIconManager : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly AppState _state;
    private Drawing.Icon? _currentIcon;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public TrayIconManager(AppState state)
    {
        _state = state;
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open Saathi", null, (_, _) => _state.TogglePopoverRequested?.Invoke());
        menu.Items.Add("Control Center", null, (_, _) => _state.OpenControlCenterRequested?.Invoke());
        menu.Items.Add("Settings", null, (_, _) => _state.OpenSettingsRequested?.Invoke());
        menu.Items.Add("History", null, (_, _) => _state.OpenHistoryRequested?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Stop task (Esc x2)", null, (_, _) => _state.StopEverything());
        menu.Items.Add("Copy diagnostic report", null, (_, _) =>
        {
            try { System.Windows.Clipboard.SetText(_state.BuildDiagnosticReport()); } catch { }
        });
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Quit Saathi", null, (_, _) => System.Windows.Application.Current.Shutdown());

        _icon = new WinForms.NotifyIcon
        {
            Text = "Saathi",
            Visible = true,
            ContextMenuStrip = menu
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                _state.TogglePopoverRequested?.Invoke();
        };
        UpdateIcon();
        _state.StatusChanged += UpdateIcon;
    }

    public void UpdateIcon()
    {
        var label = _state.DisplayLabel;
        bool connected = _state.Status.Kind == ConnectionKind.Connected;
        bool error = _state.Status.Kind == ConnectionKind.Unreachable || label == BuddyState.Error;
        bool active = label is BuddyState.Listening or BuddyState.Thinking or BuddyState.Working or BuddyState.Waiting;

        var dot = error
            ? Drawing.Color.FromArgb(229, 72, 77)
            : active
                ? Drawing.Color.FromArgb(224, 109, 59)
                : connected
                    ? Drawing.Color.FromArgb(76, 195, 138)
                    : Drawing.Color.FromArgb(133, 133, 139);

        var next = RenderSaathiIcon(dot);
        var prev = _currentIcon;
        _currentIcon = next;
        _icon.Icon = next;
        var tip = $"Saathi — {_state.StatusText}";
        _icon.Text = tip.Length > 63 ? tip[..63] : tip;
        prev?.Dispose();
    }

    private static Drawing.Icon RenderSaathiIcon(Drawing.Color dotColor)
    {
        using var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);

            using var bg = new SolidBrush(Drawing.Color.FromArgb(20, 20, 21));
            g.FillEllipse(bg, 1f, 1f, 30f, 30f);

            using var ringPen = new Drawing.Pen(Drawing.Color.FromArgb(237, 237, 237), 2.6f)
            {
                StartCap = LineCap.Flat,
                EndCap = LineCap.Flat
            };
            g.DrawArc(ringPen, 5.5f, 5.5f, 21f, 21f, 40f, 275f);
            g.DrawArc(ringPen, 10f, 10f, 12f, 12f, 210f, 250f);

            using var center = new SolidBrush(dotColor);
            g.FillEllipse(center, 13f, 13f, 6f, 6f);
        }
        var hIcon = bmp.GetHicon();
        try
        {
            using var temp = Drawing.Icon.FromHandle(hIcon);
            return (Drawing.Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    public void Dispose()
    {
        _state.StatusChanged -= UpdateIcon;
        _icon.Visible = false;
        _icon.Dispose();
        _currentIcon?.Dispose();
    }
}
