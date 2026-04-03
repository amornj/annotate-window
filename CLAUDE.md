# AnnotateWindow — Development Notes

## Project Overview

A Windows WPF (.NET 8) port of the macOS [annotate-macos](https://github.com/amornj/annotate-macos) overlay annotation app. Creates a fullscreen transparent click-through window over all monitors, captures the desktop background, and lets the user draw annotations on top.

## Build Instructions

```bash
# Requires .NET 8 SDK
dotnet build AnnotateWindow.sln -c Release
```

Output: `AnnotateWindow/bin/Release/net8.0-windows/AnnotateWindow.exe`

No external NuGet dependencies — only built-in WPF and Win32 interop.

## Architecture

### File Overview

- **Win32.cs** — All P/Invoke declarations. Handles hotkey registration, screen capture (BitBlt), window style manipulation, and monitor enumeration.
- **AnnotationState.cs** — Pure state class. Holds current tool, color, line width, font size, background mode, and the action list. Implements undo/redo with per-action granularity and a bulk-undo stack for "clear all". Fires `OnChange` (any state) and `OnActionListChange` (action list mutations only).
- **DrawingCanvas.cs** — WPF `Canvas` subclass. Handles all mouse events, keyboard shortcuts, text input (embedded `TextBox`), and selection transforms. Uses a `DrawingImage` cache for committed actions, redrawn only when `CommittedVersion` increments. Live preview (current drag stroke/shape) drawn on top every frame.
- **MainWindow.xaml(.cs)** — `Window` subclass. Creates a borderless, transparent, topmost window spanning all monitors. Manages `Alt+1` global hotkey via `RegisterHotKey`. Captures the desktop background using Win32 BitBlt before showing the overlay. Subscribes to `AnnotationState.OnChange` to update whiteboard/blackboard backgrounds.
- **ToolIndicator.xaml(.cs)** — `UserControl`. Floating draggable tile at bottom-right showing current tool glyph, color ring (clock-style level indicator), and line-width/weight. Clicking shows help panel (handled by `DrawingCanvas`).

### Rendering Strategy

1. **Committed cache**: `RenderCommittedActions()` builds a `DrawingImage` from all `_state.Actions`. Rebuilt only when `_state.CommittedVersion` changes.
2. **Live preview**: `DrawPreview()` renders the in-progress stroke/shape on top of the cache on every `OnRender` call.
3. **Selection overlay**: Drawn last in `DrawSelectionOverlay()`, on top of everything.

### Win32 Interop Notes

- **Global hotkey (Alt+1)**: `RegisterHotKey(hwnd, id=1, MOD_ALT, VK_1)` in `OnLoaded`. Handled in `WndProc` via `WM_HOTKEY`.
- **Screen capture**: Hide window → `BitBlt` from `GetDC(IntPtr.Zero)` into a `CreateCompatibleBitmap` → restore window. Accounts for `SystemParameters.VirtualScreenWidth/Height` for multi-monitor.
- **Click-through**: `WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_TOPMOST` via `SetWindowLong`. Toggled based on drawing state.
- **Monitor enumeration**: `SystemParameters.VirtualScreen*` covers all monitors as a unified virtual screen.

### Action Record Types

```csharp
abstract record Action
{
    sealed record Draw(List<StrokePoint> Points, Color Color, double LineWidth) : Action;
    sealed record Arrow(double X1, double Y1, double X2, double Y2, Color Color, double LineWidth) : Action;
    sealed record Line(...) : Action;
    sealed record Square(...) : Action;
    sealed record Circle(...) : Action;
    sealed record TextAction(string Text, double X, double Y, double FontSize, Color Color) : Action;
    sealed record Callout(double X, double Y, int N, Color Color, double Radius) : Action;
    sealed record Polygon(double CX, double CY, double VX, double VY, int Sides, Color Color, double LineWidth) : Action;
}
```

Pattern matching is used throughout (`a switch { Action.Draw(...) => ... }`). Named record properties are used in deconstruction: `Action.Draw(var pts, var color, var lw)`.

### Selection Transforms

Three transform methods accept an action and return a transformed copy:
- **Translate**: `TranslateAction(a, delta)` — adds `(dx, dy)` to all coordinate fields
- **Scale**: `ScaleAction(a, scaleX, scaleY, anchor, uniformScale)` — scales from top-left anchor. Font sizes and callout radii scale uniformly.
- **Rotate**: `RotateAction(a, angle, center)` — rotates all coordinate points around the center

### Text Input

- `TextBox` with `Background=Transparent`, `BorderBrush` matching current color
- `Enter` → commit text to `_state.Actions`, stay in text mode for next annotation
- `Shift+Enter` → insert newline, resize text box via `ExtentHeight`
- `Escape` → cancel without saving
- `Ctrl+Enter` → naturally handled (default behavior, no conflict)

### Select Mode

- **Move**: drag from anywhere inside the union bounding box
- **Resize**: drag the green square (visual bottom-right)
- **Rotate**: drag the orange circle (visual top-right)
- **Marquee**: click empty area and drag to rubber-band select
- **Paste target**: orange crosshair marks where `Ctrl+V` will paste

### Undo/Redo

- Per-action: `_actions` / `_redoStack` stacks
- Bulk clear: `_bulkUndoStack` saves a snapshot before clearing; `UndoBulkIfAvailable()` restores it when normal undo stack is empty

### Color Palette

| Key | Color | Hex |
|-----|-------|-----|
| 1 | Red | #FF0000 |
| 2 | Blue | #2563EB |
| 3 | Green | #16A34A |
| 4 | Yellow | #EAB308 |
| 5 | Light Grey | #D1D5DB |
| 6 | Dark Grey | #6B7280 |
| 7 | Orange | #EA580C |
| 8 | Purple | #9933FF |

### Shortcut Mapping (macOS → Windows)

| macOS | Windows |
|-------|---------|
| `Cmd` | `Ctrl` |
| `Option` | `Alt` |
| `Esc Esc` | `Esc Esc` (unchanged) |
| Tool/color/size keys | Same (no modifier) |

### Platform Differences from macOS Version

- Uses `RegisterHotKey` / `UnregisterHotKey` instead of `CGEvent` tap for global hotkey
- Uses Win32 `BitBlt` for screen capture instead of `CGWindowListCreateImage`
- WPF's `DrawingContext` / `DrawingImage` replaces Core Graphics `NSImage` cache
- The floating indicator is a WPF `UserControl` instead of an `NSView`
- Text input uses WPF `TextBox` instead of `NSTextView`
- No `NSColor` well — color selection is keyboard-only (keys 1-8)

### Known Limitations

- The indicator's clock-style color ring drawing is simplified compared to the macOS CALayer approach
- Text font is hardcoded to "Segoe UI" — consider allowing font selection
- No save-to-file feature in this version
- No window chrome for moving the indicator window — it uses absolute screen positioning
