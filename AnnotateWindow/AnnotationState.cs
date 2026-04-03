using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace AnnotateWindow;

/// <summary>
/// The current annotation tool.
/// </summary>
public enum Tool
{
    Draw,
    Arrow,
    Line,
    Square,
    Circle,
    Text,
    Callout,
    Triangle,
    Pentagon,
    Hexagon,
    Octagon,
    Select
}

/// <summary>
/// Background mode (whiteboard / blackboard).
/// </summary>
public enum BackgroundMode
{
    None,
    Whiteboard,
    Blackboard
}

/// <summary>
/// Represents a single point in a freehand draw stroke.
/// </summary>
public sealed record StrokePoint(double X, double Y);

/// <summary>
/// Represents a single committed annotation action.
/// </summary>
public abstract record Action
{
    protected Action() { }

    public sealed record Draw(List<StrokePoint> Points, Color Color, double LineWidth) : Action;
    public sealed record Arrow(double X1, double Y1, double X2, double Y2, Color Color, double LineWidth) : Action;
    public sealed record Line(double X1, double Y1, double X2, double Y2, Color Color, double LineWidth) : Action;
    public sealed record Square(double X1, double Y1, double X2, double Y2, Color Color, double LineWidth) : Action;
    public sealed record Circle(double X1, double Y1, double X2, double Y2, Color Color, double LineWidth) : Action;
    public sealed record TextAction(string Text, double X, double Y, double FontSize, Color Color) : Action;
    public sealed record Callout(double X, double Y, int N, Color Color, double Radius) : Action;
    public sealed record Polygon(double CX, double CY, double VX, double VY, int Sides, Color Color, double LineWidth) : Action;
}

/// <summary>
/// Pure state class managing tool selection, color, size, and the annotation action list.
/// Implements undo/redo with per-action granularity and a bulk-undo stack for "clear all".
/// </summary>
public sealed class AnnotationState
{
    // ─── Tool & display state ───────────────────────────────────────────────

    public Tool Tool
    {
        get => _tool;
        set { _tool = value; OnChange?.Invoke(); }
    }
    private Tool _tool = Tool.Draw;

    public BackgroundMode BackgroundMode
    {
        get => _bgMode;
        set { _bgMode = value; OnChange?.Invoke(); }
    }
    private BackgroundMode _bgMode = BackgroundMode.None;

    public Color Color
    {
        get => _color;
        set { _color = value; PersistColor(); OnChange?.Invoke(); }
    }
    private Color _color = Colors.Red;

    public double LineWidth
    {
        get => _lineWidth;
        set { _lineWidth = value; PersistLineWidth(); OnChange?.Invoke(); }
    }
    private double _lineWidth = 3;

    public double FontSize
    {
        get => _fontSize;
        set { _fontSize = value; OnChange?.Invoke(); }
    }
    private double _fontSize = 18;

    // ─── Action list ────────────────────────────────────────────────────────

    public IReadOnlyList<Action> Actions => _actions;
    private readonly List<Action> _actions = new();

    private readonly List<Action> _redoStack = new();
    private readonly List<List<Action>> _bulkUndoStack = new();

    /// Incremented whenever committed actions change — overlay uses this to
    /// decide whether to rebuild its cached render.
    public int CommittedVersion { get; private set; }

    // ─── Callbacks ──────────────────────────────────────────────────────────

    /// Called for any state change — used by the overlay to sync UI.
    public event Action? OnChange;

    /// Called only when the committed action list changes (add/undo/redo/clear).
    /// Used by the overlay to invalidate its cached render.
    public event Action? OnActionListChange;

    // ─── Persistence ───────────────────────────────────────────────────────

    public AnnotationState()
    {
        Restore();
    }

    // ─── Mutation ──────────────────────────────────────────────────────────

    public void Add(Action action)
    {
        _actions.Add(action);
        _redoStack.Clear();
        CommittedVersion++;
        OnActionListChange?.Invoke();
        OnChange?.Invoke();
    }

    public void Undo()
    {
        if (_actions.Count == 0) return;
        _redoStack.Add(_actions[^1]);
        _actions.RemoveAt(_actions.Count - 1);
        CommittedVersion++;
        OnActionListChange?.Invoke();
        OnChange?.Invoke();
    }

    public void Redo()
    {
        if (_redoStack.Count == 0) return;
        _actions.Add(_redoStack[^1]);
        _redoStack.RemoveAt(_redoStack.Count - 1);
        CommittedVersion++;
        OnActionListChange?.Invoke();
        OnChange?.Invoke();
    }

    public void Clear()
    {
        if (_actions.Count == 0) return;
        _actions.Clear();
        _redoStack.Clear();
        CommittedVersion++;
        OnActionListChange?.Invoke();
        OnChange?.Invoke();
    }

    /// Clears all annotations but saves a snapshot so Ctrl+Z can restore them in one step.
    public void ClearWithUndo()
    {
        if (_actions.Count == 0) return;
        _bulkUndoStack.Add(new List<Action>(_actions));
        _actions.Clear();
        _redoStack.Clear();
        CommittedVersion++;
        OnActionListChange?.Invoke();
        OnChange?.Invoke();
    }

    /// Restores the most recent bulk-cleared snapshot.
    /// Call when normal undo has nothing to pop.
    public void UndoBulkIfAvailable()
    {
        if (_bulkUndoStack.Count == 0) return;
        _actions.Clear();
        foreach (var a in _bulkUndoStack[^1])
            _actions.Add(a);
        _bulkUndoStack.RemoveAt(_bulkUndoStack.Count - 1);
        _redoStack.Clear();
        CommittedVersion++;
        OnActionListChange?.Invoke();
        OnChange?.Invoke();
    }

    public bool HasActions() => _actions.Count > 0;

    public void RemoveAt(int index)
    {
        if (index < 0 || index >= _actions.Count) return;
        _actions.RemoveAt(index);
        CommittedVersion++;
        OnActionListChange?.Invoke();
        OnChange?.Invoke();
    }

    public void RemoveMultiple(IEnumerable<int> indices)
    {
        var sorted = new List<int>(indices);
        sorted.Sort((a, b) => b.CompareTo(a)); // descending
        foreach (var i in sorted)
        {
            if (i >= 0 && i < _actions.Count)
                _actions.RemoveAt(i);
        }
        CommittedVersion++;
        OnActionListChange?.Invoke();
        OnChange?.Invoke();
    }

    public void ReplaceAt(int index, Action action)
    {
        if (index < 0 || index >= _actions.Count) return;
        _actions[index] = action;
        CommittedVersion++;
        OnActionListChange?.Invoke();
        OnChange?.Invoke();
    }

    // ─── Helpers ────────────────────────────────────────────────────────────

    public int CalloutCount()
    {
        int count = 0;
        foreach (var a in _actions)
            if (a is Action.Callout) count++;
        return count;
    }

    public void IncreaseSize()
    {
        if (_tool == Tool.Text)
            FontSize = Math.Min(FontSize + 2, 72);
        else
            LineWidth = Math.Min(LineWidth + 1, 20);
    }

    public void DecreaseSize()
    {
        if (_tool == Tool.Text)
            FontSize = Math.Max(FontSize - 2, 8);
        else
            LineWidth = Math.Max(LineWidth - 1, 1);
    }

    /// Returns the bounding rectangle of an action, including stroke padding.
    public Rect BoundingRect(Action action)
    {
        switch (action)
        {
            case Action.Draw(var points, _, var lw):
            {
                if (points.Count == 0) return Rect.Empty;
                double minX = points[0].X, maxX = points[0].X, minY = points[0].Y, maxY = points[0].Y;
                foreach (var p in points)
                {
                    if (p.X < minX) minX = p.X;
                    if (p.X > maxX) maxX = p.X;
                    if (p.Y < minY) minY = p.Y;
                    if (p.Y > maxY) maxY = p.Y;
                }
                double pad = lw / 2 + 2;
                return new Rect(minX - pad, minY - pad, (maxX - minX) + pad * 2, (maxY - minY) + pad * 2);
            }
            case Action.Arrow(var x1, var y1, var x2, var y2, _, var lw):
            {
                double pad = lw / 2 + 16;
                return new Rect(Math.Min(x1, x2) - pad, Math.Min(y1, y2) - pad,
                    Math.Abs(x2 - x1) + pad * 2, Math.Abs(y2 - y1) + pad * 2);
            }
            case Action.Line(var x1, var y1, var x2, var y2, _, var lw):
            {
                double pad = lw / 2 + 4;
                return new Rect(Math.Min(x1, x2) - pad, Math.Min(y1, y2) - pad,
                    Math.Abs(x2 - x1) + pad * 2, Math.Abs(y2 - y1) + pad * 2);
            }
            case Action.Square(var x1, var y1, var x2, var y2, _, var lw):
            {
                double pad = lw / 2;
                return new Rect(Math.Min(x1, x2) - pad, Math.Min(y1, y2) - pad,
                    Math.Abs(x2 - x1) + pad * 2, Math.Abs(y2 - y1) + pad * 2);
            }
            case Action.Circle(var x1, var y1, var x2, var y2, _, var lw):
            {
                double pad = lw / 2;
                return new Rect(Math.Min(x1, x2) - pad, Math.Min(y1, y2) - pad,
                    Math.Abs(x2 - x1) + pad * 2, Math.Abs(y2 - y1) + pad * 2);
            }
            case Action.TextAction(var text, var x, var y, var fontSize, _):
            {
                // Approximate text size
                double w = Math.Max(text.Length * fontSize * 0.6, 40);
                double h = Math.Max(fontSize * 1.5, fontSize * 1.5);
                return new Rect(x, y, w, h);
            }
            case Action.Callout(var x, var y, _, _, var radius):
                return new Rect(x - radius, y - radius, radius * 2, radius * 2);
            case Action.Polygon(var cx, var cy, var vx, var vy, _, _, var lw):
            {
                double r = Math.Sqrt((vx - cx) * (vx - cx) + (vy - cy) * (vy - cy)) + lw / 2;
                return new Rect(cx - r, cy - r, r * 2, r * 2);
            }
            default:
                return Rect.Empty;
        }
    }

    // ─── Persistence ───────────────────────────────────────────────────────

    private const string KeyColor = "annotate_color";
    private const string KeyLineWidth = "annotate_lineWidth";

    private void PersistColor()
    {
        var s = $"{_color.R},{_color.G},{_color.B},{_color.A}";
        System.IO.File.WriteAllText(System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AnnotateWindow", "color.txt"), s);
    }

    private void PersistLineWidth()
    {
        var dir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AnnotateWindow");
        System.IO.Directory.CreateDirectory(dir);
        System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "lineWidth.txt"), _lineWidth.ToString());
    }

    private void Restore()
    {
        try
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AnnotateWindow");
            var colorFile = System.IO.Path.Combine(dir, "color.txt");
            if (System.IO.File.Exists(colorFile))
            {
                var parts = System.IO.File.ReadAllText(colorFile).Split(',');
                if (parts.Length == 4 &&
                    byte.TryParse(parts[0], out var r) &&
                    byte.TryParse(parts[1], out var g) &&
                    byte.TryParse(parts[2], out var b) &&
                    byte.TryParse(parts[3], out var a))
                {
                    _color = Color.FromArgb(a, r, g, b);
                }
            }
            var lwFile = System.IO.Path.Combine(dir, "lineWidth.txt");
            if (System.IO.File.Exists(lwFile) && double.TryParse(System.IO.File.ReadAllText(lwFile).Trim(), out var lw))
            {
                _lineWidth = lw;
            }
        }
        catch { }
    }
}
