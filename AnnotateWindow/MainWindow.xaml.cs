using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AnnotateWindow;

/// <summary>
/// The main overlay window. Creates a fullscreen transparent borderless window,
/// captures the desktop background, manages the Alt+1 global hotkey, and
/// shows/hides the floating tool indicator.
/// </summary>
public partial class MainWindow : Window
{
    // ─── State ────────────────────────────────────────────────────────────

    private readonly AnnotationState _state;
    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private bool _isOverlayVisible = true;
    private bool _appExiting;
    private DispatcherTimer? _escTimer;
    private int _escCount;

    // ─── Constructor ───────────────────────────────────────────────────────

    public MainWindow()
    {
        _state = new AnnotationState();
        InitializeComponent();
        Canvas.Indicator = Indicator;
        Canvas.OnExitRequested += ExitApp;
        Canvas.OnToggleRequested += ToggleOverlay;
        Indicator.OnDragStarted += () => Canvas.StartIndicatorDrag(new Point(22, 22));
        Indicator.OnDragEnded += () => Canvas.EndIndicatorDrag();
    }

    // ─── Lifecycle ────────────────────────────────────────────────────────

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        Canvas.SetWindowHandle(_hwnd);

        // Register Alt+1 global hotkey
        var success = Win32.RegisterHotKey(_hwnd, 1, Win32.MOD_ALT, Win32.VK_1);
        if (!success)
            System.Diagnostics.Debug.WriteLine("Failed to register Alt+1 hotkey");

        // Make window click-through by default (WS_EX_TRANSPARENT)
        MakeClickThrough(true);

        // Capture background and show
        CaptureAndShow();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _appExiting = true;
        if (_hwnd != IntPtr.Zero)
        {
            Win32.UnregisterHotKey(_hwnd, 1);
            _hwndSource?.RemoveHook(WndProc);
        }
    }

    // ─── Window procedure (WM_HOTKEY, etc.) ─────────────────────────────

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_HOTKEY && wParam.ToInt32() == 1)
        {
            ToggleOverlay();
            handled = true;
        }
        return IntPtr.Zero;
    }

    // ─── Alt+1 toggle ─────────────────────────────────────────────────────

    private void ToggleOverlay()
    {
        if (_isOverlayVisible)
        {
            // Hide
            MakeClickThrough(false);
            Hide();
            Indicator.Visibility = Visibility.Collapsed;
            _isOverlayVisible = false;
        }
        else
        {
            // Show
            CaptureAndShow();
            _isOverlayVisible = true;
        }
    }

    // ─── Background capture ───────────────────────────────────────────────

    private void CaptureAndShow()
    {
        Show();
        Activate();
        Focus();

        // Hide window briefly so it doesn't capture itself in the screenshot
        Hide();

        // Capture all screens into a single bitmap
        var bitmap = CaptureAllScreens();

        // Restore window and configure
        Show();
        MakeClickThrough(true);
        Activate();
        Focus();

        var virtualLeft = (int)SystemParameters.VirtualScreenLeft;
        var virtualTop = (int)SystemParameters.VirtualScreenTop;
        var virtualWidth = (int)SystemParameters.VirtualScreenWidth;
        var virtualHeight = (int)SystemParameters.VirtualScreenHeight;

        if (bitmap != null)
        {
            BackgroundImage.Source = bitmap;
            BackgroundImage.Width = virtualWidth;
            BackgroundImage.Height = virtualHeight;
            // Negative margin aligns the image with virtual screen origin
            BackgroundImage.Margin = new Thickness(-virtualLeft, -virtualTop, virtualLeft, virtualTop);
        }

        Canvas.Width = virtualWidth;
        Canvas.Height = virtualHeight;
        RootGrid.Width = virtualWidth;
        RootGrid.Height = virtualHeight;

        // Apply whiteboard/blackboard background if active
        UpdateBackgroundMode();

        // Show indicator and give canvas keyboard focus
        Indicator.Visibility = Visibility.Visible;
        Indicator.Show();
        Canvas.ShowIndicator();
        Canvas.Focus();
    }

    private void UpdateBackgroundMode()
    {
        switch (_state.BackgroundMode)
        {
            case BackgroundMode.Whiteboard:
                BackgroundImage.Source = null;
                BackgroundImage.Background = Brushes.White;
                DrawWhiteboardGrid();
                break;
            case BackgroundMode.Blackboard:
                BackgroundImage.Source = null;
                BackgroundImage.Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A));
                DrawBlackboardGrid();
                break;
            default:
                BackgroundImage.Background = null;
                break;
        }
    }

    private void DrawWhiteboardGrid()
    {
        var dv = new DrawingVisual();
        using (var ctx = dv.RenderOpen())
        {
            ctx.DrawRectangle(Brushes.White, null, new Rect(0, 0, RootGrid.Width, RootGrid.Height));
            var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(0x26, 0x80, 0x80, 0x80)), 0.5);
            gridPen.Freeze();
            var spacing = 40.0;
            for (var x = spacing; x < RootGrid.Width; x += spacing)
                ctx.DrawLine(gridPen, new Point(x, 0), new Point(x, RootGrid.Height));
            for (var y = spacing; y < RootGrid.Height; y += spacing)
                ctx.DrawLine(gridPen, new Point(0, y), new Point(RootGrid.Width, y));
        }
        var rtb = new RenderTargetBitmap(
            (int)RootGrid.Width, (int)RootGrid.Height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        BackgroundImage.Source = rtb;
    }

    private void DrawBlackboardGrid()
    {
        var dv = new DrawingVisual();
        using (var ctx = dv.RenderOpen())
        {
            ctx.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A)), null,
                new Rect(0, 0, RootGrid.Width, RootGrid.Height));
            var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(0x26, 0x80, 0x80, 0x80)), 0.5);
            gridPen.Freeze();
            var spacing = 40.0;
            for (var x = spacing; x < RootGrid.Width; x += spacing)
                ctx.DrawLine(gridPen, new Point(x, 0), new Point(x, RootGrid.Height));
            for (var y = spacing; y < RootGrid.Height; y += spacing)
                ctx.DrawLine(gridPen, new Point(0, y), new Point(RootGrid.Width, y));
        }
        var rtb = new RenderTargetBitmap(
            (int)RootGrid.Width, (int)RootGrid.Height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        BackgroundImage.Source = rtb;
    }

    private BitmapSource? CaptureAllScreens()
    {
        try
        {
            var virtualLeft = (int)SystemParameters.VirtualScreenLeft;
            var virtualTop = (int)SystemParameters.VirtualScreenTop;
            var virtualWidth = (int)SystemParameters.VirtualScreenWidth;
            var virtualHeight = (int)SystemParameters.VirtualScreenHeight;

            if (virtualWidth <= 0 || virtualHeight <= 0)
                return null;

            var screenDC = Win32.GetDC(IntPtr.Zero);
            if (screenDC == IntPtr.Zero) return null;

            var memDC = Win32.CreateCompatibleDC(screenDC);
            var bitmap = Win32.CreateCompatibleBitmap(screenDC, virtualWidth, virtualHeight);
            var oldBitmap = Win32.SelectObject(memDC, bitmap);

            Win32.BitBlt(memDC, 0, 0, virtualWidth, virtualHeight,
                screenDC, virtualLeft, virtualTop, Win32.SRCCOPY);

            Win32.SelectObject(memDC, oldBitmap);

            var bmpSource = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                bitmap, IntPtr.Zero, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());

            Win32.DeleteObject(bitmap);
            Win32.DeleteDC(memDC);
            Win32.ReleaseDC(IntPtr.Zero, screenDC);

            bmpSource.Freeze();
            return bmpSource;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Screen capture failed: {ex.Message}");
            return null;
        }
    }

    // ─── Click-through ─────────────────────────────────────────────────────

    private void MakeClickThrough(bool clickThrough)
    {
        if (_hwnd == IntPtr.Zero) return;
        var exStyle = Win32.GetWindowLong(_hwnd, Win32.GWL_EXSTYLE);
        if (clickThrough)
        {
            // WS_EX_TRANSPARENT = mouse events pass through
            // WS_EX_TOOLWINDOW = hidden from Alt+Tab
            // WS_EX_TOPMOST = always on top
            Win32.SetWindowLong(_hwnd, Win32.GWL_EXSTYLE,
                exStyle | Win32.WS_EX_TRANSPARENT | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST);
        }
        else
        {
            Win32.SetWindowLong(_hwnd, Win32.GWL_EXSTYLE,
                exStyle & ~Win32.WS_EX_TRANSPARENT);
        }
    }

    // ─── Keyboard input ───────────────────────────────────────────────────

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        // Route all keyboard input to the canvas
        Canvas.Focus();
        Canvas.RaiseEvent(e);
    }

    // ─── Indicator callbacks ──────────────────────────────────────────────

    private void Indicator_DragStarted()
    {
        Canvas.StartIndicatorDrag(new Point(22, 22));
    }

    private void Indicator_DragEnded()
    {
        Canvas.EndIndicatorDrag();
    }

    private void Indicator_Clicked()
    {
        // Show help panel when indicator is clicked
        Canvas?.ShowHelpPanel();
    }

    // ─── Exit ─────────────────────────────────────────────────────────────

    private void ExitApp()
    {
        _appExiting = true;
        Application.Current.Shutdown();
    }

    // ─── Subscribe to background mode changes ────────────────────────────

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _state.OnChange += () =>
        {
            if (!_appExiting)
                UpdateBackgroundMode();
        };
    }
}
