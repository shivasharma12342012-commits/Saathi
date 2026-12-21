using System.Windows.Threading;
using Saathi.Windows.Core;

namespace Saathi.Windows.UI;

public partial class ConfirmWindow : Window
{
    private readonly AppState _state;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private string? _confirmId;
    private double _totalSeconds;
    private DateTimeOffset _deadline;

    public ConfirmWindow(AppState state)
    {
        InitializeComponent();
        _state = state;
        _timer.Tick += OnTick;
    }

    public void Prompt(ConfirmRequest req, double countdownSeconds)
    {
        _confirmId = req.ConfirmId;
        _totalSeconds = Math.Max(1, countdownSeconds);
        _deadline = DateTimeOffset.UtcNow.AddSeconds(_totalSeconds);
        SummaryText.Text = req.Summary;
        UpdateCountdown();

        var work = SystemParameters.WorkArea;
        Left = work.Left + (work.Width - Math.Max(ActualWidth, 380)) / 2;
        Top = work.Top + 28;
        Show();
        _timer.Start();
    }

    public void Dismiss()
    {
        _timer.Stop();
        _confirmId = null;
        Hide();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_confirmId == null) { _timer.Stop(); return; }
        double left = (_deadline - DateTimeOffset.UtcNow).TotalSeconds;
        if (left <= 0)
        {
            var id = _confirmId;
            Dismiss();
            _state.ReplyConfirm(id, approved: false); // timeout always denies
            return;
        }
        UpdateCountdown();
    }

    private void UpdateCountdown()
    {
        double rem = Math.Max(0, (_deadline - DateTimeOffset.UtcNow).TotalSeconds);
        CountdownLabel.Text = Math.Ceiling(rem).ToString("0");
        double frac = Math.Clamp(rem / _totalSeconds, 0, 1);
        double angle = frac * 359.9 * Math.PI / 180.0;
        double cx = 14, cy = 14, r = 12.5;
        var start = new System.Windows.Point(cx, cy - r);
        var end = new System.Windows.Point(cx + r * Math.Sin(angle), cy - r * Math.Cos(angle));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(start, false, false);
            ctx.ArcTo(end, new System.Windows.Size(r, r), 0, frac > 0.5, SweepDirection.Clockwise, true, false);
        }
        RingArc.Data = g;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (_confirmId == null) return;
        var id = _confirmId;
        Dismiss();
        _state.ReplyConfirm(id, approved: false);
    }

    private void OnApprove(object sender, RoutedEventArgs e)
    {
        if (_confirmId == null) return;
        var id = _confirmId;
        Dismiss();
        _state.ReplyConfirm(id, approved: true);
    }
}
