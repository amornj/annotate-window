# AnnotateWindow

A fullscreen overlay annotation tool for Windows 10/11. Press `Alt+1` to toggle the overlay, then draw, write, and annotate over any application.

## Features

- **Drawing Tools**: Freehand draw, arrow, line, square, circle
- **Polygon Tools**: Triangle, pentagon, hexagon, octagon
- **Text & Callouts**: Multi-line text input with numbered callout bubbles
- **Background Modes**: Whiteboard and blackboard with grid overlay
- **Selection Mode**: Click to select, move, resize (drag corner), rotate (drag top-right)
- **Copy/Paste**: Copy selected annotations and paste them elsewhere
- **Undo/Redo**: Full per-action undo/redo history + bulk undo for clear
- **8 Colors**: Red, blue, green, yellow, light grey, dark grey, orange, purple
- **Adjustable Size**: Line width or font size via R/E keys
- **Global Hotkey**: `Alt+1` toggles the overlay on/off from anywhere
- **Screen Capture**: Captures the desktop background so annotations appear on top
- **Multi-Monitor**: Covers all screens in a single seamless overlay
- **Draggable Indicator**: The floating tool indicator can be repositioned anywhere

## Requirements

- Windows 10 or Windows 11
- .NET 8 Runtime

## Build

```bash
dotnet build AnnotateWindow.sln -c Release
```

The output executable will be at:
```
AnnotateWindow/bin/Release/net8.0-windows/AnnotateWindow.exe
```

## Usage

Run `AnnotateWindow.exe`. The overlay appears immediately, covering all screens. Press `Alt+1` to hide/show the overlay.

## Keyboard Shortcuts

| Key | Action |
|-----|--------|
| `Alt+1` | Toggle overlay on/off |
| `D` | Draw (freehand) |
| `A` | Arrow |
| `L` | Line |
| `S` | Square |
| `C` | Circle |
| `T` | Triangle |
| `P` | Pentagon |
| `H` | Hexagon |
| `O` | Octagon |
| `F` | Text (click to place, Enter to commit, Shift+Enter for new line) |
| `N` | Numbered callout |
| `V` | Select mode |
| `W` | Whiteboard background |
| `B` | Blackboard background |
| `1` | Red |
| `2` | Blue |
| `3` | Green |
| `4` | Yellow |
| `5` | Light Grey |
| `6` | Dark Grey |
| `7` | Orange |
| `8` | Purple |
| `R` | Increase line width / font size |
| `E` | Decrease line width / font size |
| `Ctrl+Z` | Undo |
| `Ctrl+Y` / `Ctrl+Shift+Z` | Redo |
| `Ctrl+A` | Select all |
| `Ctrl+C` | Copy selected annotations |
| `Ctrl+V` | Paste annotations |
| `Delete` | Delete selected annotations |
| `Esc` | Clear all annotations |
| `Esc Esc` | Exit the app |
| `Enter` | Commit text and stay in text mode |
| `Shift+Enter` | New line in text box |

## Select Mode Details

- **Click** an annotation to select it
- **Click empty space** to start a marquee/rectangle selection
- **Drag selected** annotations to move them
- **Drag the green square** (bottom-right of selection) to resize
- **Drag the orange circle** (top-right of selection) to rotate
- **Ctrl+C / Ctrl+V** to copy and paste
- **Delete** to remove selected annotations
- **Click a selected text annotation** to edit it

## Architecture

```
AnnotateWindow/
├── AnnotateWindow.csproj   # .NET 8 WPF project
├── App.xaml / App.xaml.cs  # Application entry, exception handling
├── MainWindow.xaml(.cs)    # Fullscreen overlay window, screen capture, hotkey
├── AnnotationState.cs      # Tool/color/size state, action list, undo/redo
├── DrawingCanvas.cs        # Main canvas: mouse/keyboard, rendering, selection
├── ToolIndicator.xaml(.cs) # Floating draggable tool indicator
└── Win32.cs                # P/Invoke: hotkeys, screen capture, window styles
```

## License

MIT
