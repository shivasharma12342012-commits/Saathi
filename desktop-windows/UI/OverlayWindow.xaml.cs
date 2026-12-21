using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Shapes;
using System.Windows.Threading;
using Saathi.Windows.Core;
using Saathi.Windows.Platform;
using Color = System.Windows.Media.Color;

namespace Saathi.Windows.UI;

/// <summary>
/// Full virtual-screen transparent, click-through, always-on-top overlay hosting:
/// - The animated Drop companion gliding on curved arcs toward action targets.
/// - The status label pill.
/// - Full Saathi draw shapes (box, highlight, circle, ellipse, line, arrow, stroke,
///   step badge, label, card, text, pen, marker, answer) and legacy ink.draw shapes.
/// </summary>
public partial class OverlayWindow : Window
{
    private sealed class DrawnItem
    {
        public string Id { get; init; } = "";
        public UIElement Element { get; init; } = null!;
        public bool Keep { get; init; }
        public DateTimeOffset ExpiresAt { get; init; }
    }

    private readonly List<DrawnItem> _drawn = [];
    private readonly DispatcherTimer _tickTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly double _originX, _originY;

    private bool _showBuddy = true;
    private bool _followCursor;
    private bool _drawingOn = true;
    private bool _drawingsVisible = true;
    private CursorSpeed _speed = CursorSpeed.Normal;
    private BuddyState _buddyState = BuddyState.Idle;
    private double _micLevel;
    private string _customLabel = "";
    private IntPtr _hwnd;

    // Companion flight kinematics
    private double _curX = 320, _curY = 220;
    private double _startX = 320, _startY = 220;
    private double _targetX = 320, _targetY = 220;
    private double _flightElapsed = 1, _flightDur = 0.5;
    private double _arcLift;
    private double _clock;

    public OverlayWindow()
    {
        InitializeComponent();
        _originX = SystemParameters.VirtualScreenLeft;
        _originY = SystemParameters.VirtualScreenTop;
        Left = _originX;
        Top = _originY;
        Width = Math.Max(SystemParameters.VirtualScreenWidth, 1);
        Height = Math.Max(SystemParameters.VirtualScreenHeight, 1);

        DropBody.Data = AppTheme.CreateSaathiMarkGeometry(28);
        DropBody.Stroke = AppTheme.Ink;
        DropBody.StrokeThickness = 2.0;
        DropBody.Fill = AppTheme.BuddyBrush(BuddyState.Idle);

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Win32.MakeClickThroughOverlay(_hwnd, excludeFromCapture: !_drawingsVisible);
        };

        _tickTimer.Tick += OnFrameTick;
        _tickTimer.Start();
    }

    public void ApplyState(OverlayStateUpdate u)
    {
        _showBuddy = u.ShowBuddy;
        _followCursor = u.FollowCursor;
        _drawingOn = u.DrawingOn;
        _speed = u.Speed;
        _buddyState = u.State;
        _micLevel = u.MicLevel;

        if (_drawingsVisible != u.DrawingsVisible)
        {
            _drawingsVisible = u.DrawingsVisible;
            if (_hwnd != IntPtr.Zero)
                Win32.SetExcludeFromCapture(_hwnd, !_drawingsVisible);
        }

        DropBody.Fill = AppTheme.BuddyBrush(u.State);
        PillDot.Fill = AppTheme.Freeze(new(AppTheme.DotColor(u.State)));
        BuddyGlyph.Text = u.State switch
        {
            BuddyState.Paused or BuddyState.Waiting => "||",
            BuddyState.Error => "!",
            BuddyState.Done => "ok",
            _ => ""
        };
        if (!_drawingOn) ClearDrawings();
        UpdateVisibility();
    }

    public void FlyTo(double screenX, double screenY, string label = "")
    {
        // Convert physical screen coords to WPF DIPs relative to virtual screen origin.
        var dpi = VisualTreeHelper.GetDpi(this);
        double lx = screenX / Math.Max(0.5, dpi.DpiScaleX) - _originX;
        double ly = screenY / Math.Max(0.5, dpi.DpiScaleY) - _originY;
        double dist = Math.Sqrt(Math.Pow(lx - _curX, 2) + Math.Pow(ly - _curY, 2));
        _startX = _curX;
        _startY = _curY;
        _targetX = lx;
        _targetY = ly;
        _flightElapsed = 0;
        _flightDur = Math.Clamp(dist / 900.0, 0.35, 1.0) / _speed.Factor();
        _arcLift = Math.Min(dist * 0.22, 100);
        if (!string.IsNullOrEmpty(label)) _customLabel = label;
        UpdateVisibility();
    }

    public void ShowDraw(DrawSpec spec, Rect? elementRectScreen, string? cmdId)
    {
        if (!_drawingOn) return;
        if (spec.Shape == DrawShape.Erase)
        {
            if (!string.IsNullOrEmpty(spec.Id))
                RemoveById(spec.Id);
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = Math.Max(0.5, dpi.DpiScaleX), sy = Math.Max(0.5, dpi.DpiScaleY);
        Rect ToLocal(double x, double y, double w, double h) => new(x / sx - _originX, y / sy - _originY, w / sx, h / sy);

        var color = AppTheme.ParseDrawColor(spec.Color);
        var brush = AppTheme.Freeze(new(color));
        double strokeW = spec.Width ?? (spec.Shape == DrawShape.Marker ? 16 : 3.2);
        UIElement? visual = null;

        Rect r = elementRectScreen is { } er
            ? ToLocal(er.Left, er.Top, er.Width, er.Height)
            : spec.Nums.Length >= 4
                ? ToLocal(spec.Nums[0], spec.Nums[1], spec.Nums[2], spec.Nums[3])
                : spec.Nums.Length >= 3 && spec.Shape == DrawShape.Circle
                    ? ToLocal(spec.Nums[0] - spec.Nums[2], spec.Nums[1] - spec.Nums[2], spec.Nums[2] * 2, spec.Nums[2] * 2)
                    : spec.Nums.Length >= 2
                        ? ToLocal(spec.Nums[0], spec.Nums[1], 120, 40)
                        : new Rect(80, 80, 260, 80);

        switch (spec.Shape)
        {
            case DrawShape.Box:
            case DrawShape.Highlight:
                visual = MakeLabeledShape(new Rectangle
                {
                    Width = Math.Max(8, r.Width), Height = Math.Max(8, r.Height),
                    RadiusX = 8, RadiusY = 8,
                    Stroke = brush, StrokeThickness = strokeW,
                    Fill = AppTheme.Freeze(new(Color.FromArgb(spec.Shape == DrawShape.Highlight ? (byte)45 : (byte)22, color.R, color.G, color.B)))
                }, r, spec.Text, color);
                break;

            case DrawShape.Circle:
            case DrawShape.Ellipse:
                visual = MakeLabeledShape(new Ellipse
                {
                    Width = Math.Max(12, r.Width), Height = Math.Max(12, r.Height),
                    Stroke = brush, StrokeThickness = strokeW,
                    Fill = AppTheme.Freeze(new(Color.FromArgb(20, color.R, color.G, color.B)))
                }, r, spec.Text, color);
                break;

            case DrawShape.Line:
            case DrawShape.Arrow:
                if (spec.Nums.Length >= 4)
                {
                    var p1 = new System.Windows.Point(spec.Nums[0] / sx - _originX, spec.Nums[1] / sy - _originY);
                    var p2 = new System.Windows.Point(spec.Nums[2] / sx - _originX, spec.Nums[3] / sy - _originY);
                    visual = MakeArrow(p1, p2, brush, strokeW, isArrow: spec.Shape == DrawShape.Arrow, straight: spec.Straight, spec.Text);
                }
                break;

            case DrawShape.Stroke:
            case DrawShape.Pen:
            case DrawShape.Marker:
                if (spec.Nums.Length >= 4)
                {
                    var poly = new Polyline
                    {
                        Stroke = spec.Shape == DrawShape.Marker
                            ? AppTheme.Freeze(new(Color.FromArgb(95, color.R, color.G, color.B)))
                            : brush,
                        StrokeThickness = strokeW,
                        StrokeLineJoin = PenLineJoin.Round,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round
                    };
                    if (spec.Shape is DrawShape.Pen or DrawShape.Marker)
                    {
                        double px = spec.Nums[0], py = spec.Nums[1];
                        poly.Points.Add(new(px / sx - _originX, py / sy - _originY));
                        for (int i = 2; i + 1 < spec.Nums.Length; i += 2)
                        {
                            px += spec.Nums[i]; py += spec.Nums[i + 1];
                            poly.Points.Add(new(px / sx - _originX, py / sy - _originY));
                        }
                    }
                    else
                    {
                        for (int i = 0; i + 1 < spec.Nums.Length; i += 2)
                            poly.Points.Add(new(spec.Nums[i] / sx - _originX, spec.Nums[i + 1] / sy - _originY));
                    }
                    visual = poly;
                }
                break;

            case DrawShape.Step:
                var badge = new Grid { Width = 28, Height = 28 };
                badge.Children.Add(new Ellipse { Fill = brush, Stroke = Brushes.White, StrokeThickness = 2 });
                badge.Children.Add(new TextBlock
                {
                    Text = (spec.Step ?? 1).ToString(), Foreground = Brushes.White,
                    FontSize = 13, FontWeight = FontWeights.Bold,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                });
                var wrap = new StackPanel { Orientation = Orientation.Horizontal };
                wrap.Children.Add(badge);
                if (!string.IsNullOrWhiteSpace(spec.Text))
                    wrap.Children.Add(MakeLabelPill(spec.Text!, color));
                Canvas.SetLeft(wrap, r.Left - 14);
                Canvas.SetTop(wrap, r.Top - 14);
                visual = wrap;
                break;

            case DrawShape.Label:
            case DrawShape.Text:
                if (!string.IsNullOrWhiteSpace(spec.Text))
                {
                    var pill = MakeLabelPill(spec.Text!, color);
                    Canvas.SetLeft(pill, r.Left);
                    Canvas.SetTop(pill, r.Top);
                    visual = pill;
                }
                break;

            case DrawShape.Card:
            case DrawShape.Answer:
                if (!string.IsNullOrWhiteSpace(spec.Text))
                {
                    var card = MakeCard(spec.Text!, spec.Shape == DrawShape.Answer ? 380 : 260, spec.Shape == DrawShape.Answer ? "Saathi Answer" : "Saathi");
                    double cx = spec.Nums.Length >= 2 ? r.Left : Math.Max(24, ActualWidth - 410);
                    double cy = spec.Nums.Length >= 2 ? r.Top : 36;
                    Canvas.SetLeft(card, Math.Clamp(cx, 12, Math.Max(12, ActualWidth - 400)));
                    Canvas.SetTop(card, Math.Clamp(cy, 12, Math.Max(12, ActualHeight - 200)));
                    visual = card;
                }
                break;
        }

        if (visual == null) return;
        var itemId = !string.IsNullOrEmpty(spec.Id) ? spec.Id : (cmdId ?? Guid.NewGuid().ToString());
        RemoveById(itemId);
        DrawCanvas.Children.Add(visual);
        _drawn.Add(new DrawnItem
        {
            Id = itemId,
            Element = visual,
            Keep = spec.Keep,
            ExpiresAt = spec.Keep ? DateTimeOffset.MaxValue : DateTimeOffset.UtcNow.AddSeconds(6)
        });
        while (_drawn.Count > 24)
        {
            var oldest = _drawn.FirstOrDefault(d => !d.Keep) ?? _drawn[0];
            DrawCanvas.Children.Remove(oldest.Element);
            _drawn.Remove(oldest);
        }
        FlyTo(r.Left + r.Width / 2 + _originX, r.Top + r.Height / 2 + _originY);
    }

    public void ShowLegacyInk(InkDraw ink)
    {
        if (!_drawingOn) return;
        if (ink.Shape == "clear") { ClearDrawings(); return; }
        double Get(string k, double d = 0) =>
            ink.Params.TryGetPropertyValue(k, out var n) && n != null && n.AsValue().TryGetValue<double>(out var v) ? v : d;
        var spec = ink.Shape switch
        {
            "circle" => new DrawSpec { Shape = DrawShape.Circle, Color = ink.Color, Nums = [(int)Get("x"), (int)Get("y"), (int)Get("r", 30)] },
            "rect" => new DrawSpec { Shape = DrawShape.Box, Color = ink.Color, Nums = [(int)Get("x"), (int)Get("y"), (int)Get("w", 60), (int)Get("h", 40)] },
            "arrow" => new DrawSpec { Shape = DrawShape.Arrow, Color = ink.Color, Nums = [(int)Get("x1"), (int)Get("y1"), (int)Get("x2"), (int)Get("y2")] },
            "line" => new DrawSpec { Shape = DrawShape.Line, Color = ink.Color, Nums = [(int)Get("x1"), (int)Get("y1"), (int)Get("x2"), (int)Get("y2")] },
            "text" => new DrawSpec { Shape = DrawShape.Text, Color = ink.Color, Nums = [(int)Get("x"), (int)Get("y")], Text = ink.Params["text"]?.ToString() },
            _ => null
        };
        if (spec != null) ShowDraw(spec, null, null);
    }

    public void ClearDrawings()
    {
        DrawCanvas.Children.Clear();
        _drawn.Clear();
    }

    private void RemoveById(string id)
    {
        for (int i = _drawn.Count - 1; i >= 0; i--)
        {
            if (_drawn[i].Id == id)
            {
                DrawCanvas.Children.Remove(_drawn[i].Element);
                _drawn.RemoveAt(i);
            }
        }
    }

    private static UIElement MakeLabeledShape(Shape shape, Rect r, string? text, Color color)
    {
        var canvas = new Canvas();
        Canvas.SetLeft(shape, r.Left);
        Canvas.SetTop(shape, r.Top);
        canvas.Children.Add(shape);
        if (!string.IsNullOrWhiteSpace(text))
        {
            var pill = MakeLabelPill(text!, color);
            Canvas.SetLeft(pill, r.Right + 8);
            Canvas.SetTop(pill, r.Top + r.Height / 2 - 12);
            canvas.Children.Add(pill);
        }
        return canvas;
    }

    private static Border MakeLabelPill(string text, Color accent) => new()
    {
        CornerRadius = new CornerRadius(11),
        Padding = new Thickness(9, 3, 9, 3),
        Margin = new Thickness(6, 0, 0, 0),
        Background = AppTheme.Freeze(new(Color.FromArgb(238, 255, 255, 255))),
        BorderBrush = AppTheme.Freeze(new(Color.FromArgb(160, accent.R, accent.G, accent.B))),
        BorderThickness = new Thickness(1.2),
        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new Border
                {
                    Width = 14, Height = 14, CornerRadius = new CornerRadius(7),
                    Background = AppTheme.Freeze(new(accent)), Margin = new Thickness(0, 0, 5, 0),
                    Child = new TextBlock { Text = "F", Foreground = Brushes.White, FontSize = 9, FontWeight = FontWeights.Bold, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                },
                new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = AppTheme.Freeze(new(Color.FromRgb(21, 23, 28))) }
            }
        }
    };

    private static Border MakeCard(string text, double width, string header) => new()
    {
        Width = width,
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(14),
        Background = AppTheme.Freeze(new(Color.FromArgb(245, 255, 255, 255))),
        BorderBrush = AppTheme.Freeze(new(Color.FromArgb(40, 21, 23, 28))),
        BorderThickness = new Thickness(1),
        Child = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = header, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = AppTheme.Canopy, Margin = new Thickness(0, 0, 0, 6) },
                new TextBlock { Text = text, FontSize = 13, Foreground = AppTheme.Freeze(new(Color.FromRgb(21, 23, 28))), TextWrapping = TextWrapping.Wrap, MaxHeight = 360 }
            }
        }
    };

    private static UIElement MakeArrow(System.Windows.Point a, System.Windows.Point b, SolidColorBrush brush, double width, bool isArrow, bool straight, string? label)
    {
        var canvas = new Canvas();
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(a, false, false);
            if (!straight && isArrow)
            {
                var mx = (a.X + b.X) / 2;
                var my = (a.Y + b.Y) / 2 - Math.Min(60, Math.Abs(b.X - a.X) * 0.16);
                ctx.QuadraticBezierTo(new System.Windows.Point(mx, my), b, true, false);
            }
            else
            {
                ctx.LineTo(b, true, false);
            }
        }
        canvas.Children.Add(new System.Windows.Shapes.Path { Data = g, Stroke = brush, StrokeThickness = width, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        if (isArrow)
        {
            double ang = Math.Atan2(b.Y - a.Y, b.X - a.X);
            double len = 12;
            var h1 = new System.Windows.Point(b.X - len * Math.Cos(ang - 0.45), b.Y - len * Math.Sin(ang - 0.45));
            var h2 = new System.Windows.Point(b.X - len * Math.Cos(ang + 0.45), b.Y - len * Math.Sin(ang + 0.45));
            var hg = new StreamGeometry();
            using (var ctx = hg.Open())
            {
                ctx.BeginFigure(h1, false, false);
                ctx.LineTo(b, true, false);
                ctx.LineTo(h2, true, false);
            }
            canvas.Children.Add(new System.Windows.Shapes.Path { Data = hg, Stroke = brush, StrokeThickness = width, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        }
        if (!string.IsNullOrWhiteSpace(label))
        {
            var pill = MakeLabelPill(label!, brush.Color);
            Canvas.SetLeft(pill, a.X);
            Canvas.SetTop(pill, a.Y - 26);
            canvas.Children.Add(pill);
        }
        return canvas;
    }

    private void OnFrameTick(object? sender, EventArgs e)
    {
        _clock += 0.016;

        // Expire non-kept drawings
        var now = DateTimeOffset.UtcNow;
        for (int i = _drawn.Count - 1; i >= 0; i--)
        {
            if (!_drawn[i].Keep && now >= _drawn[i].ExpiresAt)
            {
                DrawCanvas.Children.Remove(_drawn[i].Element);
                _drawn.RemoveAt(i);
            }
        }

        if (_followCursor && _buddyState == BuddyState.Idle && _flightElapsed >= 1.0)
        {
            var (cx, cy) = ScreenCapture.CursorPosition();
            var dpi = VisualTreeHelper.GetDpi(this);
            _curX = _curX + ((cx / Math.Max(0.5, dpi.DpiScaleX) - _originX + 24) - _curX) * 0.16;
            _curY = _curY + ((cy / Math.Max(0.5, dpi.DpiScaleY) - _originY + 20) - _curY) * 0.16;
        }
        else if (_flightElapsed < 1.0)
        {
            _flightElapsed = Math.Min(1.0, _flightElapsed + 0.016 / Math.Max(0.05, _flightDur));
            double t = 1 - Math.Pow(1 - _flightElapsed, 3); // ease-out cubic
            _curX = _startX + (_targetX - _startX) * t;
            _curY = _startY + (_targetY - _startY) * t - Math.Sin(t * Math.PI) * _arcLift;
        }

        double breath = Math.Sin(_clock * 2 * Math.PI / 3.6) * 1.5;
        Canvas.SetLeft(BuddyContainer, _curX - 3);
        Canvas.SetTop(BuddyContainer, _curY - 3 + breath);
        Canvas.SetLeft(LabelPill, _curX - 10);
        Canvas.SetTop(LabelPill, _curY + 32);

        bool listening = _buddyState == BuddyState.Listening;
        MicRingInner.Visibility = listening ? Visibility.Visible : Visibility.Collapsed;
        MicRingOuter.Visibility = listening ? Visibility.Visible : Visibility.Collapsed;
        if (listening)
        {
            double s1 = 1.0 + _micLevel * 0.9;
            MicRingInner.RenderTransform = new ScaleTransform(s1, s1, 14, 14);
            double s2 = 1.2 + _micLevel * 1.2;
            MicRingOuter.RenderTransform = new ScaleTransform(s2, s2, 17, 17);
        }
    }

    private void UpdateVisibility()
    {
        bool active = _buddyState != BuddyState.Idle || _flightElapsed < 1.0;
        BuddyContainer.Visibility = _showBuddy && (active || _followCursor) ? Visibility.Visible : Visibility.Collapsed;
        var pillText = !string.IsNullOrEmpty(_customLabel) ? _customLabel : _buddyState.Word();
        if (_showBuddy && !string.IsNullOrEmpty(pillText) && _buddyState != BuddyState.Idle)
        {
            PillText.Text = pillText;
            LabelPill.Visibility = Visibility.Visible;
        }
        else
        {
            LabelPill.Visibility = Visibility.Collapsed;
            if (_buddyState == BuddyState.Idle) _customLabel = "";
        }
    }
}
