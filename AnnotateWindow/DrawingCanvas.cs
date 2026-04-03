using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace AnnotateWindow;

/// <summary>
/// The main annotation canvas. Handles mouse input, keyboard shortcuts, text input,
/// selection (move/resize/rotate), copy/paste, and rendering all actions via DrawingContext.
/// 
/// Rendering strategy (matching macOS):
/// - Committed actions are cached in a DrawingImage (rebuilt only when CommittedVersion changes).
/// - In-progress preview (current drag stroke, shape preview) is drawn on top on every frame.
/// - Selection overlay is drawn last.
/// </summary>
public sealed class DrawingCanvas : Canvas
{
    // ─── Parent state ──────────────────────────────────────────────────────

    private readonly AnnotationState _state;

    // ─── Interaction state ─────────────────────────────────────────────────

    private bool _isDrawing;
    private Point _dragStart;
    private Point _dragCurrent;
    private List<StrokePoint> _currentPath = new();

    // Text editing
    private TextBox? _activeTextBox;
    private bool _editingFromSelectMode;
    private Point _textEditAnchor;

    // Selection
    private readonly List<int> _selectedIndices = new();
    private bool _allSelected;
    private bool _isMarqueeSelecting;
    private Point _marqueeStart;
    private Point _marqueeCurrent;

    // Move / resize / rotate
    private bool _isDraggingSelection;
    private Point _selectionMoveOrigin;
    private List<(int Index, Action Action)> _selectionMoveOriginals = new();

    private bool _isResizingSelection;
    private Rect _selectionResizeBBox;
    private List<(int Index, Action Action)> _selectionResizeOriginals = new();

    private bool _isRotatingSelection;
    private Point _selectionRotateCenter;
    private double _selectionRotateStartAngle;
    private List<(int Index, Action Action)> _selectionRotateOriginals = new();

    // Copy / paste
    private readonly List<Action> _clipboard = new();
    private Point? _pasteTargetPoint;

    // Indicator drag
    private bool _isDraggingIndicator;
    private bool _indicatorMoved;
    private Point _indicatorPanOffset;
    private bool _wasDrawingBeforeIndicatorDrag;

    // Double-Esc
    private DateTime? _lastEscTime;

    // Help panel
    private bool _helpVisible;
    private Border? _helpPanel;

    // Cached committed render
    private DrawingImage? _committedCache;
    private int _lastCommittedVersion = -1;

    // Cursor override
    private IntPtr _windowHandle;
    private IntPtr _previousCursor;

    // Indicator control (set by MainWindow)
    public ToolIndicator? Indicator { get; set; }

    // Callbacks to MainWindow
    public Action? OnExitRequested { get; set; }
    public Action? OnToggleRequested { get; set; }

    // ─── Color palette (matching macOS exactly) ────────────────────────────

    private static readonly Color[] Colors =
    {
        Color.FromRgb(0xFF, 0x00, 0x00), // 0 Red
        Color.FromRgb(0x25, 0x63, 0xEB), // 1 Blue
        Color.FromRgb(0x16, 0xA3, 0x4A), // 2 Green
        Color.FromRgb(0xEA, 0xB3, 0x08), // 3 Yellow
        Color.FromRgb(0xD1, 0xD5, 0xDB), // 4 Light Grey
        Color.FromRgb(0x6B, 0x72, 0x80), // 5 Dark Grey
        Color.FromRgb(0xEA, 0x58, 0x0C), // 6 Orange
        Color.FromRgb(0x99, 0x33, 0xFF), // 7 Purple
    };

    // ─── Constructor ──────────────────────────────────────────────────────

    public DrawingCanvas(AnnotationState state)
    {
        _state = state;
        Focusable = true;
        Background = Brushes.Transparent;
        ClipToBounds = false;

        _state.OnActionListChange += () =>
        {
            _committedCache = null;
            InvalidateVisual();
        };
        _state.OnChange += () =>
        {
            UpdateIndicator();
            InvalidateVisual();
        };
    }

    public void SetWindowHandle(IntPtr hwnd)
    {
        _windowHandle = hwnd;
    }

    // ─── Rendering ─────────────────────────────────────────────────────────

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        // Rebuild committed cache if stale
        if (_state.CommittedVersion != _lastCommittedVersion || _committedCache == null)
        {
            _committedCache = null;
            _committedCache = RenderCommittedActions();
            _lastCommittedVersion = _state.CommittedVersion;
        }

        // Draw committed cache
        if (_committedCache != null)
        {
            dc.DrawImage(_committedCache, new Rect(0, 0, ActualWidth, ActualHeight));
        }

        // Draw live preview (current drag)
        DrawPreview(dc);

        // Draw selection overlay
        if (_state.Tool == Tool.Select || _allSelected)
            DrawSelectionOverlay(dc);
    }

    private void DrawPreview(DrawingContext dc)
    {
        var color = new SolidColorBrush(_state.Color);
        color.Freeze();
        var pen = new Pen(color, _state.LineWidth);
        pen.Freeze();

        if (_isDrawing && _state.Tool == Tool.Draw && _currentPath.Count >= 1)
        {
            DrawStroke(dc, _currentPath, color, _state.LineWidth);
        }

        if (_isDrawing && _dragStart != _dragCurrent)
        {
            DrawShapePreview(dc, _dragStart, _dragCurrent);
        }
    }

    private void DrawShapePreview(DrawingContext dc, Point start, Point end)
    {
        var color = new SolidColorBrush(_state.Color);
        color.Freeze();
        var pen = new Pen(color, _state.LineWidth);
        pen.Freeze();

        switch (_state.Tool)
        {
            case Tool.Arrow:   DrawArrow(dc, start, end, color, pen); break;
            case Tool.Line:    DrawLine(dc, start, end, pen); break;
            case Tool.Square:  DrawSquare(dc, start, end, pen); break;
            case Tool.Circle:  DrawCircle(dc, start, end, pen); break;
            case Tool.Triangle: DrawPolygon(dc, start, end, 3, color, pen); break;
            case Tool.Pentagon: DrawPolygon(dc, start, end, 5, color, pen); break;
            case Tool.Hexagon:  DrawPolygon(dc, start, end, 6, color, pen); break;
            case Tool.Octagon:  DrawPolygon(dc, start, end, 8, color, pen); break;
        }
    }

    private DrawingImage RenderCommittedActions()
    {
        var dg = new DrawingGroup();
        using (var ctx = dg.Open())
        {
            foreach (var action in _state.Actions)
                RenderAction(ctx, action);
        }
        dg.Freeze();
        return new DrawingImage(dg);
    }

    private void RenderAction(DrawingContext ctx, Action action)
    {
        ctx.Save();
        switch (action)
        {
            case Action.Draw(var points, var color, var lw):
                var c = new SolidColorBrush(color); c.Freeze();
                DrawStroke(ctx, points, c, lw);
                break;

            case Action.Arrow(var x1, var y1, var x2, var y2, var color, var lw):
                var ac = new SolidColorBrush(color); ac.Freeze();
                var ap = new Pen(ac, lw); ap.Freeze();
                DrawArrow(ctx, new Point(x1, y1), new Point(x2, y2), ac, ap);
                break;

            case Action.Line(var x1, var y1, var x2, var y2, var color, var lw):
                var lc = new SolidColorBrush(color); lc.Freeze();
                var lp = new Pen(lc, lw); lp.Freeze();
                DrawLine(ctx, new Point(x1, y1), new Point(x2, y2), lp);
                break;

            case Action.Square(var x1, var y1, var x2, var y2, var color, var lw):
                var sc = new SolidColorBrush(color); sc.Freeze();
                var sp = new Pen(sc, lw); sp.Freeze();
                var sr = new Rect(Math.Min(x1, x2), Math.Min(y1, y2), Math.Abs(x2 - x1), Math.Abs(y2 - y1));
                ctx.DrawRectangle(null, sp, sr);
                break;

            case Action.Circle(var x1, var y1, var x2, var y2, var color, var lw):
                var cc = new SolidColorBrush(color); cc.Freeze();
                var cp = new Pen(cc, lw); cp.Freeze();
                var cr = new Rect(Math.Min(x1, x2), Math.Min(y1, y2), Math.Abs(x2 - x1), Math.Abs(y2 - y1));
                ctx.DrawEllipse(null, cp, new Point(cr.X + cr.Width / 2, cr.Y + cr.Height / 2), cr.Width / 2, cr.Height / 2);
                break;

            case Action.TextAction(var text, var x, var y, var fontSize, var color):
                var tc = new SolidColorBrush(color); tc.Freeze();
                var ft = new Typeface("Segoe UI");
                var fs = new FontFamily("Segoe UI");
                var formatted = new FormattedText(
                    text,
                    System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(fs, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                    fontSize,
                    tc,
                    VisualTreeHelper.GetDpi(this).PixelsPerDip);
                ctx.DrawText(formatted, new Point(x, y));
                break;

            case Action.Callout(var x, var y, var n, var color, var radius):
                var bc = new SolidColorBrush(color); bc.Freeze();
                ctx.DrawEllipse(bc, null, new Point(x, y), radius, radius);
                var nc = Brushes.White; // white number on colored circle
                var nf = new FormattedText(
                    n.ToString(),
                    System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                    radius * 1.1,
                    nc,
                    VisualTreeHelper.GetDpi(this).PixelsPerDip);
                nf.TextAlignment = TextAlignment.Center;
                ctx.DrawText(nf, new Point(x - nf.Width / 2, y - nf.Height / 2));
                break;

            case Action.Polygon(var cx, var cy, var vx, var vy, var sides, var color, var lw):
                var pc = new SolidColorBrush(color); pc.Freeze();
                var pp = new Pen(pc, lw); pp.Freeze();
                DrawPolygon(ctx, new Point(cx, cy), new Point(vx, vy), sides, pc, pp);
                break;
        }
        ctx.Restore();
    }

    private void DrawStroke(DrawingContext ctx, List<StrokePoint> points, Brush brush, double lw)
    {
        if (points.Count == 0) return;
        var pen = new Pen(brush, lw) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();

        if (points.Count == 1)
        {
            var p = points[0];
            var r = lw / 2;
            ctx.DrawEllipse(brush, null, new Point(p.X, p.Y), r, r);
            return;
        }

        var geometry = new StreamGeometry();
        using (var gc = geometry.Open())
        {
            gc.BeginFigure(new Point(points[0].X, points[0].Y), false, false);
            for (int i = 1; i < points.Count; i++)
                gc.LineTo(new Point(points[i].X, points[i].Y), true, true);
        }
        geometry.Freeze();
        ctx.DrawGeometry(null, pen, geometry);
    }

    private void DrawArrow(DrawingContext ctx, Point start, Point end, Brush brush, Pen pen)
    {
        ctx.DrawLine(pen, start, end);
        var headLen = Math.Max(_state.LineWidth * 4, 12);
        var angle = Math.Atan2(end.Y - start.Y, end.X - start.X);
        var p1 = new Point(end.X - headLen * Math.Cos(angle - Math.PI / 6), end.Y - headLen * Math.Sin(angle - Math.PI / 6));
        var p2 = new Point(end.X - headLen * Math.Cos(angle + Math.PI / 6), end.Y - headLen * Math.Sin(angle + Math.PI / 6));
        var triangle = new StreamGeometry();
        using (var gc = triangle.Open())
        {
            gc.BeginFigure(end, true, true);
            gc.LineTo(p1, true, false);
            gc.LineTo(p2, true, false);
        }
        triangle.Freeze();
        ctx.DrawGeometry(brush, null, triangle);
    }

    private void DrawLine(DrawingContext ctx, Point start, Point end, Pen pen)
    {
        ctx.DrawLine(pen, start, end);
    }

    private void DrawSquare(DrawingContext ctx, Point start, Point end, Pen pen)
    {
        ctx.DrawRectangle(null, pen, new Rect(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y),
            Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y)));
    }

    private void DrawCircle(DrawingContext ctx, Point start, Point end, Pen pen)
    {
        var rx = Math.Abs(end.X - start.X) / 2;
        var ry = Math.Abs(end.Y - start.Y) / 2;
        var cx = Math.Min(start.X, end.X) + rx;
        var cy = Math.Min(start.Y, end.Y) + ry;
        ctx.DrawEllipse(null, pen, new Point(cx, cy), rx, ry);
    }

    private void DrawPolygon(DrawingContext ctx, Point center, Point vertex, int sides, Brush brush, Pen pen)
    {
        var radius = Math.Sqrt((vertex.X - center.X) * (vertex.X - center.X) + (vertex.Y - center.Y) * (vertex.Y - center.Y));
        if (radius < 1) return;
        var baseAngle = Math.Atan2(vertex.Y - center.Y, vertex.X - center.X);
        var step = 2 * Math.PI / sides;

        var geometry = new StreamGeometry();
        using (var gc = geometry.Open())
        {
            var first = true;
            for (int i = 0; i < sides; i++)
            {
                var a = baseAngle + i * step;
                var pt = new Point(center.X + radius * Math.Cos(a), center.Y + radius * Math.Sin(a));
                if (first) { gc.BeginFigure(pt, false, true); first = false; }
                else gc.LineTo(pt, true, true);
            }
            gc.LineTo(new Point(center.X + radius * Math.Cos(baseAngle), center.Y + radius * Math.Sin(baseAngle)), true, false);
        }
        geometry.Freeze();
        ctx.DrawGeometry(null, pen, geometry);
    }

    // ─── Selection overlay ─────────────────────────────────────────────────

    private void DrawSelectionOverlay(DrawingContext ctx)
    {
        // Paste target crosshair
        if (_pasteTargetPoint is Point pt)
        {
            ctx.Save();
            var yellowPen = new Pen(new SolidColorBrush(Color.FromArgb(0xDD, 0xFF, 0xA5, 0x00)), 1.5);
            yellowPen.Freeze();
            ctx.DrawLine(yellowPen, new Point(pt.X - 10, pt.Y), new Point(pt.X + 10, pt.Y));
            ctx.DrawLine(yellowPen, new Point(pt.X, pt.Y - 10), new Point(pt.X, pt.Y + 10));
            ctx.DrawEllipse(null, yellowPen, pt, 4, 4);
            ctx.Restore();
        }

        // Live marquee
        if (_isMarqueeSelecting && _marqueeStart != _marqueeCurrent)
        {
            ctx.Save();
            var r = new Rect(
                Math.Min(_marqueeStart.X, _marqueeCurrent.X),
                Math.Min(_marqueeStart.Y, _marqueeCurrent.Y),
                Math.Abs(_marqueeCurrent.X - _marqueeStart.X),
                Math.Abs(_marqueeCurrent.Y - _marqueeStart.Y));
            var dash = new DoubleCollection { 6, 3 };
            var whitePen = new Pen(new SolidColorBrush(Color.FromArgb(0xDD, 0xFF, 0xFF, 0xFF)), 1.5) { DashStyle = new DashStyle(dash, 0) };
            var bluePen = new Pen(new SolidColorBrush(Color.FromArgb(0xB3, 0x25, 0x63, 0xEB)), 1.5) { DashStyle = new DashStyle(dash, 4.5) };
            whitePen.Freeze(); bluePen.Freeze();
            ctx.DrawRectangle(null, whitePen, r);
            ctx.DrawRectangle(null, bluePen, r);
            ctx.Restore();
            return;
        }

        var valid = _selectedIndices.FindAll(i => i < _state.Actions.Count);
        if (valid.Count == 0) return;

        // Union bounding box with 4px inset
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var i in valid)
        {
            var br = _state.BoundingRect(_state.Actions[i]);
            if (br.Left < minX) minX = br.Left;
            if (br.Top < minY) minY = br.Top;
            if (br.Right > maxX) maxX = br.Right;
            if (br.Bottom > maxY) maxY = br.Bottom;
        }
        var bbox = new Rect(minX - 4, minY - 4, maxX - minX + 8, maxY - minY + 8);

        ctx.Save();

        // Per-item blue tint
        var blueFill = new SolidColorBrush(Color.FromArgb(0x14, 0x25, 0x63, 0xEB));
        blueFill.Freeze();
        foreach (var i in valid)
            ctx.DrawRectangle(blueFill, null, _state.BoundingRect(_state.Actions[i]));

        // Union bbox double-pass dashed border
        var dash2 = new DoubleCollection { 6, 3 };
        var whitePen2 = new Pen(new SolidColorBrush(Color.FromArgb(0xDD, 0xFF, 0xFF, 0xFF)), 1.5) { DashStyle = new DashStyle(dash2, 0) };
        var bluePen2 = new Pen(new SolidColorBrush(Color.FromArgb(0xE6, 0x25, 0x63, 0xEB)), 1.5) { DashStyle = new DashStyle(dash2, 4.5) };
        whitePen2.Freeze(); bluePen2.Freeze();
        ctx.DrawRectangle(null, whitePen2, bbox);
        ctx.DrawRectangle(null, bluePen2, bbox);

        // Move handle — top-left, blue square
        var moveHandle = new Rect(bbox.Left - 6, bbox.Top - 6, 12, 12);
        ctx.DrawRectangle(Brushes.DodgerBlue, new Pen(Brushes.White, 1), moveHandle);

        // Resize handle — bottom-right, green square
        var resizeHandle = new Rect(bbox.Right - 6, bbox.Bottom - 6, 12, 12);
        ctx.DrawRectangle(Brushes.Green, new Pen(Brushes.White, 1), resizeHandle);

        // Rotate handle — top-right, orange circle
        var rotateHandleCenter = new Point(bbox.Right, bbox.Top);
        ctx.DrawEllipse(Brushes.Orange, new Pen(Brushes.White, 1), rotateHandleCenter, 6, 6);

        ctx.Restore();
    }

    // ─── Hit testing ───────────────────────────────────────────────────────

    private int? HitTestAnnotation(Point pt)
    {
        for (int i = _state.Actions.Count - 1; i >= 0; i--)
        {
            var br = _state.BoundingRect(_state.Actions[i]);
            br.Inflate(8, 8);
            if (br.Contains(pt)) return i;
        }
        return null;
    }

    private Rect? SelectionBBox()
    {
        var valid = _selectedIndices.FindAll(i => i < _state.Actions.Count);
        if (valid.Count == 0) return null;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var i in valid)
        {
            var br = _state.BoundingRect(_state.Actions[i]);
            if (br.Left < minX) minX = br.Left;
            if (br.Top < minY) minY = br.Top;
            if (br.Right > maxX) maxX = br.Right;
            if (br.Bottom > maxY) maxY = br.Bottom;
        }
        return new Rect(minX - 4, minY - 4, maxX - minX + 8, maxY - minY + 8);
    }

    // ─── Transform helpers (select mode) ─────────────────────────────────

    private Action TranslateAction(Action a, Vector delta)
    {
        var dx = delta.X; var dy = delta.Y;
        return a switch
        {
            Action.Draw(var pts, var color, var lw) =>
                new Action.Draw(pts.ConvertAll(p => new StrokePoint(p.X + dx, p.Y + dy)), color, lw),
            Action.Arrow(var x1, var y1, var x2, var y2, var c, var l) =>
                new Action.Arrow(x1 + dx, y1 + dy, x2 + dx, y2 + dy, c, l),
            Action.Line(var x1, var y1, var x2, var y2, var c, var l) =>
                new Action.Line(x1 + dx, y1 + dy, x2 + dx, y2 + dy, c, l),
            Action.Square(var x1, var y1, var x2, var y2, var c, var l) =>
                new Action.Square(x1 + dx, y1 + dy, x2 + dx, y2 + dy, c, l),
            Action.Circle(var x1, var y1, var x2, var y2, var c, var l) =>
                new Action.Circle(x1 + dx, y1 + dy, x2 + dx, y2 + dy, c, l),
            Action.TextAction(var t, var x, var y, var fs, var c) =>
                new Action.TextAction(t, x + dx, y + dy, fs, c),
            Action.Callout(var x, var y, var n, var c, var r) =>
                new Action.Callout(x + dx, y + dy, n, c, r),
            Action.Polygon(var cx, var cy, var vx, var vy, var s, var c, var l) =>
                new Action.Polygon(cx + dx, cy + dy, vx + dx, vy + dy, s, c, l),
            _ => a
        };
    }

    private Action ScaleAction(Action a, double scaleX, double scaleY, Point anchor, double uniformScale)
    {
        Point S(Point p) => new Point(anchor.X + (p.X - anchor.X) * scaleX, anchor.Y + (p.Y - anchor.Y) * scaleY);
        return a switch
        {
            Action.Draw(var pts, var color, var lw) =>
                new Action.Draw(pts.ConvertAll(p => { var q = S(new Point(p.X, p.Y)); return new StrokePoint(q.X, q.Y); }), color, lw),
            Action.Arrow(var x1, var y1, var x2, var y2, var c, var l) =>
                new Action.Arrow(S(new Point(x1, y1)).X, S(new Point(x1, y1)).Y, S(new Point(x2, y2)).X, S(new Point(x2, y2)).Y, c, l),
            Action.Line(var x1, var y1, var x2, var y2, var c, var l) =>
                new Action.Line(S(new Point(x1, y1)).X, S(new Point(x1, y1)).Y, S(new Point(x2, y2)).X, S(new Point(x2, y2)).Y, c, l),
            Action.Square(var x1, var y1, var x2, var y2, var c, var l) =>
                new Action.Square(S(new Point(x1, y1)).X, S(new Point(x1, y1)).Y, S(new Point(x2, y2)).X, S(new Point(x2, y2)).Y, c, l),
            Action.Circle(var x1, var y1, var x2, var y2, var c, var l) =>
                new Action.Circle(S(new Point(x1, y1)).X, S(new Point(x1, y1)).Y, S(new Point(x2, y2)).X, S(new Point(x2, y2)).Y, c, l),
            Action.TextAction(var t, var x, var y, var fs, var col) =>
                new Action.TextAction(t, S(new Point(x, y)).X, S(new Point(x, y)).Y, Math.Max(6, fs * uniformScale), col),
            Action.Callout(var x, var y, var n, var col, var r) =>
                new Action.Callout(S(new Point(x, y)).X, S(new Point(x, y)).Y, n, col, Math.Max(6, r * uniformScale)),
            Action.Polygon(var cx, var cy, var vx, var vy, var s, var col, var l) =>
                new Action.Polygon(S(new Point(cx, cy)).X, S(new Point(cx, cy)).Y, S(new Point(vx, vy)).X, S(new Point(vx, vy)).Y, s, col, l),
            _ => a
        };
    }

    private Action RotateAction(Action a, double angle, Point center)
    {
        Point R(Point p)
        {
            var dx = p.X - center.X; var dy = p.Y - center.Y;
            return new Point(center.X + dx * Math.Cos(angle) - dy * Math.Sin(angle),
                              center.Y + dx * Math.Sin(angle) + dy * Math.Cos(angle));
        }
        return a switch
        {
            Action.Draw(var pts, var color, var lw) =>
                new Action.Draw(pts.ConvertAll(p => { var q = R(new Point(p.X, p.Y)); return new StrokePoint(q.X, q.Y); }), color, lw),
            Action.Arrow(var x1, var y1, var x2, var y2, var c, var l) =>
                new Action.Arrow(R(new Point(x1, y1)).X, R(new Point(x1, y1)).Y, R(new Point(x2, y2)).X, R(new Point(x2, y2)).Y, c, l),
            Action.Line(var x1, var y1, var x2, var y2, var c, var l) =>
                new Action.Line(R(new Point(x1, y1)).X, R(new Point(x1, y1)).Y, R(new Point(x2, y2)).X, R(new Point(x2, y2)).Y, c, l),
            Action.Square(var x1, var y1, var x2, var y2, var c, var l) =>
                new Action.Square(R(new Point(x1, y1)).X, R(new Point(x1, y1)).Y, R(new Point(x2, y2)).X, R(new Point(x2, y2)).Y, c, l),
            Action.Circle(var x1, var y1, var x2, var y2, var c, var l) =>
                new Action.Circle(R(new Point(x1, y1)).X, R(new Point(x1, y1)).Y, R(new Point(x2, y2)).X, R(new Point(x2, y2)).Y, c, l),
            Action.TextAction(var t, var x, var y, var fs, var col) =>
                new Action.TextAction(t, R(new Point(x, y)).X, R(new Point(x, y)).Y, fs, col),
            Action.Callout(var x, var y, var n, var col, var rad) =>
                new Action.Callout(R(new Point(x, y)).X, R(new Point(x, y)).Y, n, col, rad),
            Action.Polygon(var cx, var cy, var vx, var vy, var s, var col, var l) =>
                new Action.Polygon(R(new Point(cx, cy)).X, R(new Point(cx, cy)).Y, R(new Point(vx, vy)).X, R(new Point(vx, vy)).Y, s, col, l),
            _ => a
        };
    }

    // ─── Mouse events ──────────────────────────────────────────────────────

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var location = e.GetPosition(this);

        if (_state.Tool == Tool.Select)
        {
            if (SelectionBBox() is Rect bbox)
            {
                // Move handle — top-left
                var moveHandle = new Rect(bbox.Left - 6, bbox.Top - 6, 12, 12);
                if (moveHandle.Contains(location))
                {
                    _isDraggingSelection = true;
                    _selectionMoveOrigin = location;
                    _selectionMoveOriginals = _selectedIndices
                        .FindAll(i => i < _state.Actions.Count)
                        .ConvertAll(i => (i, _state.Actions[i]));
                    return;
                }
                // Resize handle — bottom-right
                var resizeHandle = new Rect(bbox.Right - 6, bbox.Bottom - 6, 12, 12);
                if (resizeHandle.Contains(location))
                {
                    _isResizingSelection = true;
                    _selectionResizeBBox = bbox;
                    _selectionResizeOriginals = _selectedIndices
                        .FindAll(i => i < _state.Actions.Count)
                        .ConvertAll(i => (i, _state.Actions[i]));
                    return;
                }
                // Rotate handle — top-right
                var rotateHandleCenter = new Point(bbox.Right, bbox.Top);
                var rotateHandle = new Rect(rotateHandleCenter.X - 6, rotateHandleCenter.Y - 6, 12, 12);
                if (rotateHandle.Contains(location))
                {
                    _isRotatingSelection = true;
                    _selectionRotateCenter = new Point(bbox.Left + bbox.Width / 2, bbox.Top + bbox.Height / 2);
                    _selectionRotateStartAngle = Math.Atan2(location.Y - _selectionRotateCenter.Value.Y,
                                                             location.X - _selectionRotateCenter.Value.X);
                    _selectionRotateOriginals = _selectedIndices
                        .FindAll(i => i < _state.Actions.Count)
                        .ConvertAll(i => (i, _state.Actions[i]));
                    return;
                }
            }

            // Hit-test single annotation
            if (HitTestAnnotation(location) is int hitIdx)
            {
                // Double-click on selected text → edit it
                if (_selectedIndices.Count == 1 && _selectedIndices[0] == hitIdx
                    && _state.Actions[hitIdx] is Action.TextAction ta)
                {
                    var savedIdx = _selectedIndices[0];
                    _selectedIndices.Clear();
                    _state.RemoveAt(savedIdx);
                    _editingFromSelectMode = true;
                    StartTextInput(new Point(ta.X, ta.Y + ta.FontSize * 1.8), ta.Text, ta.FontSize, ta.Color);
                    return;
                }
                _pasteTargetPoint = null;
                _selectedIndices.Clear();
                _selectedIndices.Add(hitIdx);
                InvalidateVisual();
                return;
            }

            // Empty space
            if (_clipboard.Count > 0)
            {
                _pasteTargetPoint = location;
                InvalidateVisual();
                return;
            }
            _selectedIndices.Clear();
            _pasteTargetPoint = null;
            _isMarqueeSelecting = true;
            _marqueeStart = location;
            _marqueeCurrent = location;
            InvalidateVisual();
            return;
        }

        if (_state.Tool == Tool.Text) { StartTextInput(location); return; }
        if (_state.Tool == Tool.Callout) { PlaceCallout(location); return; }

        _isDrawing = true;
        _dragStart = location;
        _dragCurrent = location;
        if (_state.Tool == Tool.Draw)
            _currentPath = new List<StrokePoint> { new(location.X, location.Y) };
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var location = e.GetPosition(this);

        if (_isDraggingSelection)
        {
            var delta = new Vector(location.X - _selectionMoveOrigin.X, location.Y - _selectionMoveOrigin.Y);
            foreach (var (i, orig) in _selectionMoveOriginals)
                _state.ReplaceAt(i, TranslateAction(orig, delta));
            InvalidateVisual();
            return;
        }

        if (_isResizingSelection)
        {
            // Anchor: top-left stays fixed
            var anchor = new Point(_selectionResizeBBox.Left, _selectionResizeBBox.Top);
            var origW = Math.Max(1, _selectionResizeBBox.Width);
            var origH = Math.Max(1, _selectionResizeBBox.Height);
            var newW = Math.Max(origW * 0.05, location.X - anchor.X);
            var newH = Math.Max(origH * 0.05, anchor.Y - location.Y);
            var scaleX = newW / origW;
            var scaleY = newH / origH;
            var uniformScale = Math.Sqrt(scaleX * scaleY);
            foreach (var (i, orig) in _selectionResizeOriginals)
                _state.ReplaceAt(i, ScaleAction(orig, scaleX, scaleY, anchor, uniformScale));
            InvalidateVisual();
            return;
        }

        if (_isRotatingSelection)
        {
            var center = _selectionRotateCenter;
            var startAngle = _selectionRotateStartAngle;
            var currentAngle = Math.Atan2(location.Y - center.Y, location.X - center.X);
            var deltaAngle = currentAngle - startAngle;
            foreach (var (i, orig) in _selectionRotateOriginals)
                _state.ReplaceAt(i, RotateAction(orig, deltaAngle, center));
            InvalidateVisual();
            return;
        }

        if (_isMarqueeSelecting)
        {
            _marqueeCurrent = location;
            InvalidateVisual();
            return;
        }

        if (_isDraggingIndicator)
        {
            _indicatorMoved = true;
            Indicator?.SetPosition(location.X - _indicatorPanOffset.X, location.Y - _indicatorPanOffset.Y);
            return;
        }

        if (!_isDrawing) return;

        _dragCurrent = location;
        if (_state.Tool == Tool.Draw)
            _currentPath.Add(new StrokePoint(location.X, location.Y));
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var location = e.GetPosition(this);

        if (_isDraggingSelection)
        {
            _isDraggingSelection = false;
            _selectionMoveOriginals.Clear();
            return;
        }
        if (_isResizingSelection)
        {
            _isResizingSelection = false;
            _selectionResizeOriginals.Clear();
            return;
        }
        if (_isRotatingSelection)
        {
            _isRotatingSelection = false;
            _selectionRotateOriginals.Clear();
            return;
        }

        if (_isMarqueeSelecting)
        {
            _isMarqueeSelecting = false;
            var r = new Rect(
                Math.Min(_marqueeStart.X, _marqueeCurrent.X),
                Math.Min(_marqueeStart.Y, _marqueeCurrent.Y),
                Math.Abs(_marqueeCurrent.X - _marqueeStart.X),
                Math.Abs(_marqueeCurrent.Y - _marqueeStart.Y));
            if (r.Width > 4 || r.Height > 4)
            {
                _selectedIndices.Clear();
                for (int i = 0; i < _state.Actions.Count; i++)
                {
                    if (r.IntersectsWith(_state.BoundingRect(_state.Actions[i])))
                        _selectedIndices.Add(i);
                }
            }
            _marqueeStart = default;
            _marqueeCurrent = default;
            InvalidateVisual();
            return;
        }

        if (_isDraggingIndicator)
        {
            _isDraggingIndicator = false;
            _isDrawing = _wasDrawingBeforeIndicatorDrag;
            if (!_indicatorMoved) ShowHelpPanel();
            return;
        }

        if (!_isDrawing) return;
        _isDrawing = false;

        if (_dragStart == _dragCurrent)
        {
            _dragStart = default;
            _dragCurrent = default;
            _currentPath.Clear();
            InvalidateVisual();
            return;
        }

        var start = _dragStart;
        Action? action = null;
        switch (_state.Tool)
        {
            case Tool.Draw:
                var pts = _currentPath.Count >= 2 ? _currentPath :
                    new List<StrokePoint> { new(start.X, start.Y), new(location.X, location.Y) };
                action = new Action.Draw(pts, _state.Color, _state.LineWidth);
                break;
            case Tool.Arrow:
                action = new Action.Arrow(start.X, start.Y, location.X, location.Y, _state.Color, _state.LineWidth);
                break;
            case Tool.Line:
                action = new Action.Line(start.X, start.Y, location.X, location.Y, _state.Color, _state.LineWidth);
                break;
            case Tool.Square:
                action = new Action.Square(start.X, start.Y, location.X, location.Y, _state.Color, _state.LineWidth);
                break;
            case Tool.Circle:
                action = new Action.Circle(start.X, start.Y, location.X, location.Y, _state.Color, _state.LineWidth);
                break;
            case Tool.Triangle:
                action = new Action.Polygon(start.X, start.Y, location.X, location.Y, 3, _state.Color, _state.LineWidth);
                break;
            case Tool.Pentagon:
                action = new Action.Polygon(start.X, start.Y, location.X, location.Y, 5, _state.Color, _state.LineWidth);
                break;
            case Tool.Hexagon:
                action = new Action.Polygon(start.X, start.Y, location.X, location.Y, 6, _state.Color, _state.LineWidth);
                break;
            case Tool.Octagon:
                action = new Action.Polygon(start.X, start.Y, location.X, location.Y, 8, _state.Color, _state.LineWidth);
                break;
        }
        if (action != null) _state.Add(action);
        _dragStart = default;
        _dragCurrent = default;
        _currentPath.Clear();
        InvalidateVisual();
    }

    // ─── Keyboard events ───────────────────────────────────────────────────

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // If a text box is active, let WPF handle all input naturally
        if (_activeTextBox != null && _activeTextBox.IsFocused)
        {
            e.Handled = false;
            return;
        }

        var key = e.Key;
        var mods = Keyboard.Modifiers;

        bool HasCtrl() => (mods & ModifierKeys.Control) != 0;
        bool HasShift() => (mods & ModifierKeys.Shift) != 0;
        bool HasAlt() => (mods & ModifierKeys.Alt) != 0;

        // Alt+1 — toggle overlay
        if (HasAlt() && key == Key.D1)
        {
            OnToggleRequested?.Invoke();
            e.Handled = true;
            return;
        }

        // Ctrl+A — select all
        if (HasCtrl() && key == Key.A)
        {
            if (_state.HasActions()) EnterSelectAll();
            e.Handled = true;
            return;
        }

        // Ctrl+C — copy selected
        if (HasCtrl() && key == Key.C)
        {
            if (_state.Tool == Tool.Select && _selectedIndices.Count > 0)
            {
                _clipboard.Clear();
                foreach (var i in _selectedIndices)
                    if (i < _state.Actions.Count)
                        _clipboard.Add(_state.Actions[i]);
                _pasteTargetPoint = null;
            }
            e.Handled = true;
            return;
        }

        // Ctrl+V — paste
        if (HasCtrl() && key == Key.V)
        {
            if (_clipboard.Count > 0)
            {
                if (_pasteTargetPoint.HasValue)
                    PasteAtPoint(_pasteTargetPoint.Value);
                else
                    PasteNearby();
                _pasteTargetPoint = null;
            }
            e.Handled = true;
            return;
        }

        // Delete / Backspace
        if (key == Key.Delete || key == Key.Back)
        {
            if (_allSelected)
            {
                _state.Clear();
                ExitSelectAll();
            }
            else if (_state.Tool == Tool.Select && _selectedIndices.Count > 0)
            {
                var toRemove = new List<int>(_selectedIndices);
                _selectedIndices.Clear();
                _state.RemoveMultiple(toRemove);
                InvalidateVisual();
            }
            e.Handled = true;
            return;
        }

        // Escape
        if (key == Key.Escape)
        {
            if (_allSelected) { ExitSelectAll(); e.Handled = true; return; }
            if (_state.Tool == Tool.Select && _selectedIndices.Count > 0)
            {
                _selectedIndices.Clear();
                _pasteTargetPoint = null;
                InvalidateVisual();
                e.Handled = true;
                return;
            }
            var now = DateTime.Now;
            if (_lastEscTime.HasValue && (now - _lastEscTime.Value).TotalSeconds < 0.5)
            {
                _lastEscTime = null;
                _state.ClearWithUndo();
                OnExitRequested?.Invoke();
            }
            else
            {
                _lastEscTime = now;
                _state.ClearWithUndo();
                InvalidateVisual();
            }
            e.Handled = true;
            return;
        }

        // Ctrl+Z — undo
        if (HasCtrl() && key == Key.Z && !HasShift())
        {
            if (_state.HasActions()) _state.Undo(); else _state.UndoBulkIfAvailable();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        // Ctrl+Y or Ctrl+Shift+Z — redo
        if ((HasCtrl() && key == Key.Y) || (HasCtrl() && HasShift() && key == Key.Z))
        {
            _state.Redo();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        // No-modifier shortcuts (tool, color, size)
        if (!HasCtrl() && !HasShift() && !HasAlt())
        {
            switch (key)
            {
                case Key.D: SetTool(Tool.Draw); break;
                case Key.A: SetTool(Tool.Arrow); break;
                case Key.L: SetTool(Tool.Line); break;
                case Key.S: SetTool(Tool.Square); break;
                case Key.C: SetTool(Tool.Circle); break;
                case Key.F: SetTool(Tool.Text); break;
                case Key.N: SetTool(Tool.Callout); break;
                case Key.T: SetTool(Tool.Triangle); break;
                case Key.P: SetTool(Tool.Pentagon); break;
                case Key.H: SetTool(Tool.Hexagon); break;
                case Key.O: SetTool(Tool.Octagon); break;
                case Key.V: SetTool(Tool.Select); break;
                case Key.W: _state.BackgroundMode = _state.BackgroundMode == BackgroundMode.Whiteboard ? BackgroundMode.None : BackgroundMode.Whiteboard; break;
                case Key.B: _state.BackgroundMode = _state.BackgroundMode == BackgroundMode.Blackboard ? BackgroundMode.None : BackgroundMode.Blackboard; break;
                case Key.D1: _state.Color = Colors[0]; break;
                case Key.D2: _state.Color = Colors[1]; break;
                case Key.D3: _state.Color = Colors[2]; break;
                case Key.D4: _state.Color = Colors[3]; break;
                case Key.D5: _state.Color = Colors[4]; break;
                case Key.D6: _state.Color = Colors[5]; break;
                case Key.D7: _state.Color = Colors[6]; break;
                case Key.D8: _state.Color = Colors[7]; break;
                case Key.R: _state.IncreaseSize(); break;
                case Key.E: _state.DecreaseSize(); break;
                default: UpdateIndicator(); base.OnKeyDown(e); return;
            }
            UpdateIndicator();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    private void SetTool(Tool t)
    {
        _state.Tool = t;
        _selectedIndices.Clear();
        _pasteTargetPoint = null;
        UpdateIndicator();
    }

    // ─── Text input ────────────────────────────────────────────────────────

    private void StartTextInput(Point pt, string? prefill = null, double? overrideFontSize = null, Color? overrideColor = null)
    {
        CommitTextIfNeeded();

        var fontSize = overrideFontSize ?? _state.FontSize;
        var color = overrideColor ?? _state.Color;
        _textEditAnchor = pt;

        var tb = new TextBox
        {
            FontSize = fontSize,
            Foreground = new SolidColorBrush(color),
            Background = Brushes.Transparent,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x80, color.R, color.G, color.B)),
            BorderThickness = new Thickness(1),
            AcceptsReturn = true,
            AcceptsTab = false,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 300,
            MinWidth = 30,
            MinHeight = fontSize * 1.5,
            CaretBrush = new SolidColorBrush(color),
            FontFamily = new FontFamily("Segoe UI"),
        };
        tb.GotFocus += (s, e) => { };
        tb.TextChanged += (s, e) =>
        {
            tb.MinHeight = Math.Max(fontSize * 1.5, tb.ExtentHeight + 4);
        };
        tb.KeyDown += TextBox_KeyDown;

        SetLeft(tb, pt.X);
        SetTop(tb, pt.Y - fontSize * 1.4);
        Children.Add(tb);
        _activeTextBox = tb;
        tb.Focus();
        if (prefill != null)
        {
            tb.Text = prefill;
            tb.Select(tb.Text.Length, 0);
            tb.MinHeight = Math.Max(fontSize * 1.5, tb.ExtentHeight + 4);
        }
    }

    private void TextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.IsKeyDown(Key.LeftShift) && !Keyboard.IsKeyDown(Key.RightShift))
        {
            // Enter: commit and stay in text mode
            CommitTextIfNeeded();
            UpdateIndicator();
            InvalidateVisual();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CancelTextInput();
            e.Handled = true;
        }
        else
        {
            e.Handled = false;
        }
    }

    private void CommitTextIfNeeded()
    {
        var tb = _activeTextBox;
        if (tb == null) return;
        var text = tb.Text?.Trim() ?? "";
        if (!string.IsNullOrEmpty(text))
        {
            var fontSize = tb.FontSize;
            var color = ((SolidColorBrush)tb.Foreground).Color;
            _state.Add(new Action.TextAction(text, GetLeft(tb), GetTop(tb) + fontSize * 0.4, fontSize, color));
        }
        Children.Remove(tb);
        _activeTextBox = null;
        if (_editingFromSelectMode)
        {
            _editingFromSelectMode = false;
            _state.Tool = Tool.Select;
        }
        InvalidateVisual();
    }

    private void CancelTextInput()
    {
        var tb = _activeTextBox;
        if (tb == null) return;
        Children.Remove(tb);
        _activeTextBox = null;
        _editingFromSelectMode = false;
        InvalidateVisual();
    }

    private void PlaceCallout(Point pt)
    {
        var count = _state.CalloutCount() + 1;
        var radius = Math.Max(12, _state.LineWidth * 3);
        _state.Add(new Action.Callout(pt.X, pt.Y, count, _state.Color, radius));
        InvalidateVisual();
    }

    // ─── Copy / Paste ──────────────────────────────────────────────────────

    private void PasteAtPoint(Point pt)
    {
        if (_clipboard.Count == 0) return;
        double minX = double.MaxValue, minY = double.MaxValue;
        foreach (var a in _clipboard)
        {
            var br = _state.BoundingRect(a);
            if (br.Left < minX) minX = br.Left;
            if (br.Top < minY) minY = br.Top;
        }
        var delta = new Vector(pt.X - minX, pt.Y - minY);
        var firstNew = _state.Actions.Count;
        foreach (var a in _clipboard)
            _state.Add(TranslateAction(a, delta));
        _selectedIndices.Clear();
        for (int i = firstNew; i < _state.Actions.Count; i++)
            _selectedIndices.Add(i);
        _state.Tool = Tool.Select;
        InvalidateVisual();
    }

    private void PasteNearby()
    {
        if (_clipboard.Count == 0) return;
        var delta = new Vector(20, -20);
        var firstNew = _state.Actions.Count;
        foreach (var a in _clipboard)
            _state.Add(TranslateAction(a, delta));
        _selectedIndices.Clear();
        for (int i = firstNew; i < _state.Actions.Count; i++)
            _selectedIndices.Add(i);
        _state.Tool = Tool.Select;
        InvalidateVisual();
    }

    // ─── Select all ───────────────────────────────────────────────────────

    private void EnterSelectAll()
    {
        _allSelected = true;
        // Note: select-all visual hint is shown via a help panel or the overlay's tint
        InvalidateVisual();
    }

    private void ExitSelectAll()
    {
        _allSelected = false;
        InvalidateVisual();
    }

    // ─── Indicator ────────────────────────────────────────────────────────

    public void UpdateIndicator()
    {
        if (Indicator == null) return;
        Indicator.Tool = _state.Tool;
        Indicator.Color = _state.Color;
        var weight = _state.Tool == Tool.Text
            ? Math.Max(1, (_state.FontSize - 8) / 3.5)
            : _state.LineWidth;
        Indicator.Weight = weight;
    }

    // ─── Help panel ────────────────────────────────────────────────────────

    public void ShowHelpPanel()
    {
        if (_helpPanel != null) return;

        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x1E, 0x1E, 0x1E)),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20, 16, 20, 16),
            MaxWidth = 320,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var panel = new StackPanel { Orientation = Orientation.Vertical };

        panel.Children.Add(new TextBlock
        {
            Text = "Annotate — Shortcuts",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            Margin = new Thickness(0, 0, 0, 12)
        });

        // Tools section
        AddHelpRow(panel, "D / A / L / S / C", "Draw / Arrow / Line / Square / Circle");
        AddHelpRow(panel, "T / P / H / O", "Triangle / Pentagon / Hexagon / Octagon");
        AddHelpRow(panel, "F / N", "Text / Numbered Callout");
        AddHelpRow(panel, "V", "Select (click to select)");
        AddHelpRow(panel, "W / B", "Whiteboard / Blackboard");
        panel.Children.Add(new Separator { Margin = new Thickness(0, 8, 0, 8), Background = Brushes.Gray });

        // Colors
        AddHelpRow(panel, "1-8", "Red / Blue / Green / Yellow / Lt Grey / Dk Grey / Orange / Purple");
        AddHelpRow(panel, "R / E", "Increase / Decrease size");
        panel.Children.Add(new Separator { Margin = new Thickness(0, 8, 0, 8), Background = Brushes.Gray });

        // Actions
        AddHelpRow(panel, "Ctrl+Z", "Undo");
        AddHelpRow(panel, "Ctrl+Y / Ctrl+Shift+Z", "Redo");
        AddHelpRow(panel, "Ctrl+A", "Select all");
        AddHelpRow(panel, "Ctrl+C / Ctrl+V", "Copy / Paste");
        AddHelpRow(panel, "Delete", "Delete selected");
        AddHelpRow(panel, "Esc Esc", "Exit app");
        panel.Children.Add(new Separator { Margin = new Thickness(0, 8, 0, 8), Background = Brushes.Gray });

        panel.Children.Add(new TextBlock
        {
            Text = "Select mode: ■ move  ■ resize  ◉ rotate",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)),
            TextAlignment = TextAlignment.Center
        });

        panel.Children.Add(new TextBlock
        {
            Text = "Click anywhere to dismiss",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x66)),
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0)
        });

        border.Child = panel;

        // Close on click
        border.MouseLeftButtonDown += (s, e) =>
        {
            _helpVisible = false;
            Children.Remove(border);
            _helpPanel = null;
            e.Handled = true;
        };

        // Also close on Escape
        border.KeyDown += (s, e) =>
        {
            if (e.Key == Key.Escape)
            {
                _helpVisible = false;
                Children.Remove(border);
                _helpPanel = null;
            }
        };

        SetLeft(border, (ActualWidth - 320) / 2);
        SetTop(border, (ActualHeight - 400) / 2);
        Children.Add(border);
        _helpPanel = border;
        _helpVisible = true;
        border.Focus();
    }

    private void AddHelpRow(StackPanel panel, string key, string desc)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
        row.Children.Add(new TextBlock
        {
            Text = key,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)),
            Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5, 1, 5, 1),
            FontFamily = new FontFamily("Consolas"),
            MinWidth = 80,
            Margin = new Thickness(0, 0, 16, 0)
        });
        row.Children.Add(new TextBlock
        {
            Text = desc,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)),
            VerticalAlignment = VerticalAlignment.Center
        });
        panel.Children.Add(row);
    }

    // ─── Indicator drag (called from MainWindow) ──────────────────────────

    public void StartIndicatorDrag(Point location)
    {
        _isDraggingIndicator = true;
        _indicatorMoved = false;
        _wasDrawingBeforeIndicatorDrag = _isDrawing;
        _isDrawing = false;
        _indicatorPanOffset = location;
    }

    public void EndIndicatorDrag()
    {
        _isDraggingIndicator = false;
        _isDrawing = _wasDrawingBeforeIndicatorDrag;
        if (!_indicatorMoved) ShowHelpPanel();
    }

    // ─── Show / Hide ───────────────────────────────────────────────────────

    public void ShowIndicator()
    {
        Indicator?.Show();
    }

    public void HideIndicator()
    {
        CommitTextIfNeeded();
        Indicator?.Hide();
    }
}

