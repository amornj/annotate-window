using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AnnotateWindow;

/// <summary>
/// The floating draggable tool indicator shown at the bottom-right of the overlay.
/// Displays the current tool glyph, color ring (clock-style level), and line width.
/// Clicking it shows the help panel.
/// </summary>
public partial class ToolIndicator : UserControl
{
    // ─── Properties ───────────────────────────────────────────────────────

    public Tool Tool
    {
        get => _tool;
        set { _tool = value; UpdateGlyph(); }
    }
    private Tool _tool = Tool.Draw;

    public Color Color
    {
        get => _color;
        set { _color = value; UpdateColorRing(); }
    }
    private Color _color = Colors.Red;

    public double Weight
    {
        get => _weight;
        set { _weight = value; UpdateColorRing(); }
    }
    private double _weight = 3;

    // ─── Drag state ────────────────────────────────────────────────────────

    private bool _isDragging;
    private Point _panOffset;
    private bool _moved;
    private bool _wasDraggingBeforeMouseDown;

    // ─── Callbacks ────────────────────────────────────────────────────────

    public event Action? OnDragStarted;
    public event Action? OnDragEnded;
    public event Action? OnClicked;

    // ─── Constructor ──────────────────────────────────────────────────────

    public ToolIndicator()
    {
        InitializeComponent();
        UpdateGlyph();
        UpdateColorRing();
        Loaded += (_, _) =>
        {
            var w = Window.GetWindow(this);
            if (w != null)
            {
                w.LocationChanged += (_, _) => { };
            }
        };
    }

    // ─── Show / Hide ──────────────────────────────────────────────────────

    private Window? GetOverlayWindow() => Window.GetWindow(this);

    public void Show()
    {
        var w = GetOverlayWindow();
        if (w == null) return;
        // Position at bottom-right initially
        var screenH = SystemParameters.PrimaryScreenHeight;
        var screenW = SystemParameters.PrimaryScreenWidth;
        var left = screenW - Width - 24;
        var top = screenH - Height - 24;
        // Adjust for the overlay window position on multi-monitor
        var transform = PresentationSource.FromVisual(w).CompositionTarget.TransformFromDevice;
        var screenPoint = transform.Transform(new Point(left, top));
        // Account for window position
        Left = screenPoint.X - w.Left;
        Top = screenPoint.Y - w.Top;
        Visibility = Visibility.Visible;
    }

    public void Hide() => Visibility = Visibility.Collapsed;

    public void SetPosition(double left, double top)
    {
        Left = left;
        Top = top;
    }

    // ─── Mouse events ─────────────────────────────────────────────────────

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var location = e.GetPosition(this);
        _isDragging = true;
        _moved = false;
        _panOffset = location;
        CaptureMouse();
        OnDragStarted?.Invoke();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging) return;
        var location = e.GetPosition(this);
        var rootLocation = e.GetPosition(Root);
        _moved = true;

        var w = GetOverlayWindow();
        if (w == null) return;

        var screenPos = e.GetPosition(w);
        SetPosition(screenPos.X - _panOffset.X, screenPos.Y - _panOffset.Y);
        e.Handled = true;
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        ReleaseMouseCapture();
        OnDragEnded?.Invoke();
        if (!_moved)
            OnClicked?.Invoke();
        e.Handled = true;
    }

    // ─── Tool glyph drawing ───────────────────────────────────────────────

    private void UpdateGlyph()
    {
        ToolGlyph.Stroke = new SolidColorBrush(_color);
        ToolGlyph.Fill = null;

        var midX = 22.0;
        var midY = 22.0;

        switch (_tool)
        {
            case Tool.Draw:
                // Wavy bezier line
                var geo = new StreamGeometry();
                using (var gc = geo.Open())
                {
                    gc.BeginFigure(8, midY, false, false);
                    gc.BezierTo(
                        new Point(13, midY + 6),
                        new Point(19, midY - 6),
                        new Point(25, midY - 6),
                        true, true);
                    gc.BezierTo(
                        new Point(31, midY - 6),
                        new Point(37, midY + 6),
                        new Point(36, midY),
                        true, true);
                }
                geo.Freeze();
                ToolGlyph.Data = geo;
                break;

            case Tool.Arrow:
                var ag = new StreamGeometry();
                using (var gc = ag.Open())
                {
                    gc.BeginFigure(8, midY + 8, false, false);
                    gc.LineTo(36, midY - 8, true, false);
                    gc.BeginFigure(36, midY - 8, false, true);
                    gc.LineTo(28, midY - 8, true, false);
                    gc.LineTo(36, midY - 8, false, false);
                    gc.LineTo(36, midY - 0, true, false);
                }
                ag.Freeze();
                ToolGlyph.Data = ag;
                break;

            case Tool.Line:
                var lg = new StreamGeometry();
                using (var gc = lg.Open())
                {
                    gc.BeginFigure(8, midY + 8, false, false);
                    gc.LineTo(36, midY - 8, true, false);
                }
                lg.Freeze();
                ToolGlyph.Data = lg;
                break;

            case Tool.Square:
                var sg = new StreamGeometry();
                using (var gc = sg.Open())
                {
                    gc.BeginFigure(8, 8, false, true);
                    gc.LineTo(36, 8, true, false);
                    gc.LineTo(36, 36, true, false);
                    gc.LineTo(8, 36, true, false);
                    gc.LineTo(8, 8, true, false);
                }
                sg.Freeze();
                ToolGlyph.Data = sg;
                break;

            case Tool.Circle:
                var cg = new StreamGeometry();
                using (var gc = cg.Open())
                {
                    gc.BeginFigure(8, midY, true, true);
                    gc.BezierTo(
                        new Point(8, midY - 13),
                        new Point(36, midY - 13),
                        new Point(36, midY),
                        true, true);
                    gc.BezierTo(
                        new Point(36, midY + 13),
                        new Point(8, midY + 13),
                        new Point(8, midY),
                        true, true);
                }
                cg.Freeze();
                ToolGlyph.Data = cg;
                break;

            case Tool.Text:
                // Draw "T" as a simple path
                var tg = new StreamGeometry();
                using (var gc = tg.Open())
                {
                    gc.BeginFigure(8, 8, false, false);
                    gc.LineTo(36, 8, true, false);
                    gc.BeginFigure(20, 8, false, false);
                    gc.LineTo(20, 36, true, false);
                }
                tg.Freeze();
                ToolGlyph.Data = tg;
                ToolGlyph.Fill = null;
                break;

            case Tool.Callout:
                var cug = new StreamGeometry();
                using (var gc = cug.Open())
                {
                    gc.BeginFigure(midX, midY - 9, true, true);
                    gc.ArcTo(new Point(midX + 9, midY), new Size(9, 9), 0, false, SweepDirection.Clockwise, true, false);
                    gc.ArcTo(new Point(midX, midY + 9), new Size(9, 9), 0, false, SweepDirection.Clockwise, true, false);
                    gc.ArcTo(new Point(midX - 9, midY), new Size(9, 9), 0, false, SweepDirection.Clockwise, true, false);
                    gc.ArcTo(new Point(midX, midY - 9), new Size(9, 9), 0, false, SweepDirection.Clockwise, true, false);
                }
                cug.Freeze();
                ToolGlyph.Data = cug;
                ToolGlyph.Fill = new SolidColorBrush(_color);
                ToolGlyph.Stroke = null;
                break;

            case Tool.Triangle:
                DrawPolygon(3);
                break;
            case Tool.Pentagon:
                DrawPolygon(5);
                break;
            case Tool.Hexagon:
                DrawPolygon(6);
                break;
            case Tool.Octagon:
                DrawPolygon(8);
                break;

            case Tool.Select:
                var selg = new StreamGeometry();
                using (var gc = selg.Open())
                {
                    // Dashed selection rect
                    var dash = new DoubleCollection { 4, 2.5 };
                    gc.BeginFigure(9, 9, false, true);
                    gc.LineTo(35, 9, true, false);
                    gc.LineTo(35, 35, true, false);
                    gc.LineTo(9, 35, true, false);
                    gc.LineTo(9, 9, true, false);
                    // Handle square at top-left
                    gc.BeginFigure(6, 6, true, true);
                    gc.LineTo(13, 6, true, false);
                    gc.LineTo(13, 13, true, false);
                    gc.LineTo(6, 13, true, false);
                }
                selg.Freeze();
                ToolGlyph.Data = selg;
                ToolGlyph.Stroke = new SolidColorBrush(_color);
                ToolGlyph.StrokeDashArray = new DoubleCollection { 4, 2.5 };
                break;
        }
    }

    private void DrawPolygon(int sides)
    {
        var midX = 22.0;
        var midY = 22.0;
        var r = 13.0;
        var startAngle = -Math.PI / 2;
        var step = 2 * Math.PI / sides;
        var geo = new StreamGeometry();
        using (var gc = geo.Open())
        {
            var first = true;
            for (int i = 0; i < sides; i++)
            {
                var a = startAngle + i * step;
                var pt = new Point(midX + r * Math.Cos(a), midY + r * Math.Sin(a));
                if (first) { gc.BeginFigure(pt, false, true); first = false; }
                else gc.LineTo(pt, true, true);
            }
            gc.LineTo(new Point(midX + r * Math.Cos(startAngle), midY + r * Math.Sin(startAngle)), true, false);
        }
        geo.Freeze();
        ToolGlyph.Data = geo;
        ToolGlyph.Stroke = new SolidColorBrush(_color);
        ToolGlyph.Fill = null;
    }

    // ─── Color ring (clock-style level indicator) ─────────────────────────

    private void UpdateColorRing()
    {
        // Map weight (1–20) to clock level 1–12
        var level = Math.Max(1, Math.Min(12, (int)Math.Round(_weight)));
        var colorBrush = new SolidColorBrush(_color);
        colorBrush.Freeze();

        // Build a clock-style arc using a simple approach:
        // Draw a circular arc from ~30deg (position 1) going clockwise to `level/12` fraction.
        var cx = 22.0; var cy = 22.0; var r = 16.0;
        // Start at ~30 degrees (1 o'clock position), full circle is 360
        var startAngleDeg = 30.0; // degrees from top-right going clockwise
        var filledFraction = level / 12.0;
        var sweepAngleDeg = 360.0 * filledFraction;

        var path = new StreamGeometry();
        using (var ctx = path.Open())
        {
            var sa = (startAngleDeg - 90) * Math.PI / 180.0; // adjust for WPF 0° = right
            var sx = cx + r * Math.Cos(sa);
            var sy = cy + r * Math.Sin(sa);

            ctx.BeginFigure(new Point(sx, sy), false, false);
            ctx.ArcTo(
                new Point(cx + r * Math.Cos(sa + sweepAngleDeg * Math.PI / 180.0),
                          cy + r * Math.Sin(sa + sweepAngleDeg * Math.PI / 180.0)),
                new Size(r, r),
                0,
                false,
                SweepDirection.Clockwise,
                true, true);
        }
        path.Freeze();

        ColorRing.Stroke = colorBrush;
        ColorRing.Data = path;

        // Update shadow glow to match the current color
        if (Root.Effect is System.Windows.Media.Effects.DropShadowEffect shadow)
        {
            shadow.Color = _color;
            shadow.BlurRadius = 5 * (_weight / 3);
        }
        else
        {
            Root.Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = _color,
                BlurRadius = 5 * (_weight / 3),
                ShadowDepth = 0,
                Opacity = 0.55
            };
        }
    }
}
