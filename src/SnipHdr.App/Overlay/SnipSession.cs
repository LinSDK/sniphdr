using System.Numerics;
using System.Runtime.InteropServices;
using SnipHdr.Core;
using SnipHdr.Platform.Capture;
using SnipHdr.Platform.Windows;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace SnipHdr.App.Overlay;

internal enum SnipOutcomeKind
{
    Snipped,
    Cancelled,
    HandOff,
    ColorPicked,
}

/// <summary>Toolbar features SnipHDR passes to Snipping Tool instead of doing itself.</summary>
internal enum HandOffTool
{
    Record,
    Draw,
    ColorPicker,
    TextExtractor,
}

/// <summary>
/// What the user picked. <see cref="Outline"/> is set for freeform snips only; <see cref="Text"/> is the colour code
/// for <see cref="SnipOutcomeKind.ColorPicked"/>.
/// </summary>
internal sealed record SnipOutcome(SnipOutcomeKind Kind, SnipMode Mode, PixelRect Area = default, IReadOnlyList<Vector2>? Outline = null,
    HandOffTool Tool = default, string? Text = null);

internal sealed class OverlayOptions
{
    /// <summary>Show only the frozen frame: no dimming, no toolbar. Used to check the overlay is pixel-exact.</summary>
    public bool PlainFrame { get; init; }

    /// <summary>Called once, shortly after the overlay is on screen; the session then ends as cancelled.</summary>
    public Action? WhenShown { get; init; }

    /// <summary>Called right after the overlay windows are put on screen (for timing).</summary>
    public Action? Shown { get; init; }

    /// <summary>The colour picker's format when it opens (Snipping Tool remembers the last one).</summary>
    public ColorFormat PickerFormat { get; init; } = ColorFormat.Hex;

    /// <summary>
    /// Right-click (or the Menu key) in the overlay: shows SnipHDR's menu, owned by the given overlay window, at the
    /// given screen point; returns true when the overlay should close (Exit). Lets the settings be reached with the
    /// tray icon hidden.
    /// </summary>
    public Func<IntPtr, int, int, bool>? ContextMenu { get; init; }
}

/// <summary>
/// The snip overlay: freezes the screen, lets the user pick a rectangle, window, monitor or freeform
/// shape, and reports the choice. Runs its own message loop on the calling thread.
/// </summary>
internal sealed class SnipSession : IDisposable
{
    private const int ShownTimer = 1;
    private static readonly Native.WndProc WindowProcedure = StaticWindowProc;
    private static readonly Dictionary<IntPtr, SnipSession> Sessions = [];
    private static bool _classRegistered;

    private readonly GraphicsDevice _graphics = new();
    private readonly List<OverlayWindow> _windows = [];
    private readonly IReadOnlyList<SnipWindow> _snipWindows;
    private readonly OverlayOptions _options;
    private readonly PixelRect _desktop;
    private readonly Toolbar _toolbar;
    private readonly ColorPicker _picker;
    private readonly UiFonts _fonts = new();
    private readonly IntPtr _crossCursor = Native.LoadCursor(IntPtr.Zero, Native.IDC_CROSS);
    private readonly IntPtr _arrowCursor = Native.LoadCursor(IntPtr.Zero, Native.IDC_ARROW);

    private SnipMode _mode;
    private SnipOutcome? _outcome;
    private ToolbarPart _hoverPart = ToolbarPart.None, _pressedPart = ToolbarPart.None;
    private bool _dragging;
    private Native.POINT _dragStart, _cursor, _openedAt;

    // Like Snipping Tool, Window and Full screen modes light nothing until the mouse moves: the whole screen opens dimmed.
    private bool _pointerMoved;
    private readonly List<Vector2> _freeform = [];
    private PixelRect? _highlight; // hovered window or monitor
    private bool _picking; // colour picker mode

    public SnipSession(IReadOnlyList<MonitorCapture> captures, IReadOnlyList<SnipWindow> windows, SnipMode mode, OverlayOptions? options = null)
    {
        _snipWindows = windows;
        _mode = mode;
        _options = options ?? new OverlayOptions();

        IntPtr instance = Native.GetModuleHandle(null);
        RegisterClass(instance);
        foreach (MonitorCapture capture in captures)
        {
            var window = new OverlayWindow(_graphics, capture, instance);
            _windows.Add(window);
            Sessions[window.Handle] = this;
            _desktop = _desktop.Union(window.Bounds);
        }

        // The toolbar goes on the monitor the pointer is on, like Windows' own.
        Native.GetCursorPos(out _cursor);
        _openedAt = _cursor;
        MonitorCapture home = captures.FirstOrDefault(c => c.Monitor.Bounds.Contains(_cursor.X, _cursor.Y))
            ?? captures.FirstOrDefault(c => c.Monitor.IsPrimary) ?? captures[0];
        ToolbarTheme theme = ToolbarTheme.Current();
        _toolbar = new Toolbar(_graphics, home.Monitor, captures, theme, _fonts, Palette.DimStrength);
        _picker = new ColorPicker(_graphics, home.Monitor, captures, theme, _fonts) { Format = _options.PickerFormat };
        ColorNames.Warm();
    }

    private bool OverToolbar(int x, int y) => _picking ? _picker.Contains(x, y) : _toolbar.Contains(x, y);

    private ToolbarPart HitTest(int x, int y) => _picking ? _picker.HitTest(x, y) : _toolbar.HitTest(x, y);

    /// <summary>The snip shape selected when the session ended, to start with next time.</summary>
    public SnipMode Mode => _mode;

    /// <summary>The colour picker's format when the session ended.</summary>
    public ColorFormat PickerFormat => _picker.Format;

    public SnipOutcome Run()
    {
        UpdateHover();
        foreach (OverlayWindow window in _windows)
            Render(window);

        foreach (OverlayWindow window in _windows)
            Native.SetWindowPos(window.Handle, new IntPtr(-1), window.Bounds.Left, window.Bounds.Top, window.Bounds.Width, window.Bounds.Height,
                Native.SWP_SHOWWINDOW | (window.Capture.Monitor == _toolbar.Monitor ? 0 : Native.SWP_NOACTIVATE));

        OverlayWindow home = _windows.First(w => w.Capture.Monitor == _toolbar.Monitor);
        Native.SetForegroundWindow(home.Handle);
        Native.SetFocus(home.Handle);
        _options.Shown?.Invoke();
        if (_options.WhenShown is not null)
            Native.SetTimer(home.Handle, ShownTimer, 500, IntPtr.Zero);

        while (_outcome is null && Native.GetMessage(out Native.MSG message, IntPtr.Zero, 0, 0) > 0)
        {
            Native.TranslateMessage(ref message);
            Native.DispatchMessage(ref message);
        }

        return _outcome ?? new SnipOutcome(SnipOutcomeKind.Cancelled, _mode);
    }

    private IntPtr HandleMessage(OverlayWindow window, uint message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            case Native.WM_ERASEBKGND:
                return 1;

            case Native.WM_PAINT:
                Native.BeginPaint(window.Handle, out Native.PAINTSTRUCT paint);
                Native.EndPaint(window.Handle, ref paint);
                Render(window);
                return 0;

            case Native.WM_SETCURSOR:
                Native.GetCursorPos(out Native.POINT p);
                Native.SetCursor(!_options.PlainFrame && OverToolbar(p.X, p.Y) && !_dragging ? _arrowCursor : _crossCursor);
                return 1;

            case Native.WM_MOUSEMOVE:
                OnMouseMove(MessagePoint(window, lParam));
                return 0;

            case Native.WM_LBUTTONDOWN:
                OnMouseDown(window, MessagePoint(window, lParam));
                return 0;

            case Native.WM_LBUTTONUP:
                OnMouseUp(MessagePoint(window, lParam));
                return 0;

            case WM_RBUTTONUP when !_dragging && !_options.PlainFrame && _options.ContextMenu is not null:
                Native.POINT clicked = MessagePoint(window, lParam);
                OpenContextMenu(window, clicked.X, clicked.Y);
                return 0;

            case Native.WM_KEYDOWN when ((int)wParam == VK_APPS || ((int)wParam == VK_F10 && (GetKeyState(VK_SHIFT) & 0x8000) != 0))
                && !_dragging && !_options.PlainFrame && _options.ContextMenu is not null:
                Native.GetCursorPos(out Native.POINT at2);
                OpenContextMenu(window, at2.X, at2.Y);
                return 0;

            case Native.WM_KEYDOWN when (int)wParam == Native.VK_ESCAPE:
                Finish(new SnipOutcome(SnipOutcomeKind.Cancelled, _mode));
                return 0;

            case Native.WM_KEYDOWN when _picking && (int)wParam == Native.VK_RETURN:
                Native.GetCursorPos(out _cursor);
                PickColor();
                return 0;

            case Native.WM_KEYDOWN when _picking && (int)wParam is >= Native.VK_LEFT and <= Native.VK_DOWN:
                // Arrow keys nudge the pointer one pixel, for picking exactly.
                Native.GetCursorPos(out Native.POINT at);
                int key = (int)wParam;
                Native.SetCursorPos(at.X + (key == Native.VK_RIGHT ? 1 : key == Native.VK_LEFT ? -1 : 0), at.Y + (key == Native.VK_DOWN ? 1 : key == Native.VK_UP ? -1 : 0));
                return 0;

            case Native.WM_MOUSEWHEEL when _picking:
                _picker.ZoomBy(Math.Sign((short)((long)wParam >> 16)));
                RenderAll();
                return 0;

            case Native.WM_TIMER when (int)wParam == ShownTimer:
                Native.KillTimer(window.Handle, ShownTimer);
                _options.WhenShown?.Invoke();
                Finish(new SnipOutcome(SnipOutcomeKind.Cancelled, _mode));
                return 0;
        }

        return Native.DefWindowProc(window.Handle, message, wParam, lParam);
    }

    /// <summary>
    /// The screen point a mouse message is about. By the time the message is handled, a moving pointer is already
    /// further on, so asking where it is now would start a quick selection past the point where the button went down.
    /// </summary>
    private static Native.POINT MessagePoint(OverlayWindow window, IntPtr lParam) => new()
    {
        // Relative to the window, and signed: a drag can go on over monitors to the left of it or above it.
        X = window.Bounds.Left + (short)(long)lParam,
        Y = window.Bounds.Top + (short)((long)lParam >> 16),
    };

    private void OnMouseMove(Native.POINT at)
    {
        _cursor = at;
        _pointerMoved |= _cursor.X != _openedAt.X || _cursor.Y != _openedAt.Y; // windows send a move when they appear
        if (_options.PlainFrame)
            return;

        if (_dragging && _mode == SnipMode.Freeform)
        {
            Vector2 point = new(_cursor.X, _cursor.Y);
            if (_freeform.Count == 0 || Vector2.DistanceSquared(_freeform[^1], point) >= 1)
                _freeform.Add(point);
        }

        _hoverPart = _dragging ? ToolbarPart.None : HitTest(_cursor.X, _cursor.Y);
        UpdateHover();
        RenderAll();
    }

    private void OnMouseDown(OverlayWindow window, Native.POINT at)
    {
        _cursor = at;
        if (_options.PlainFrame)
            return;

        ToolbarPart part = HitTest(_cursor.X, _cursor.Y);
        if (part != ToolbarPart.None)
        {
            _pressedPart = part;
            RenderAll();
            return;
        }

        if (_picking)
        {
            if (_picker.Contains(_cursor.X, _cursor.Y))
                return;
            if (_picker.MenuOpen)
            {
                _picker.MenuOpen = false;
                RenderAll();
                return;
            }

            PickColor();
            return;
        }

        if (_toolbar.Contains(_cursor.X, _cursor.Y))
            return;

        if (_toolbar.FlyoutOpen)
        {
            // A click outside the open menu only closes it, as in Windows.
            _toolbar.FlyoutOpen = false;
            UpdateHover();
            RenderAll();
            return;
        }

        switch (_mode)
        {
            case SnipMode.Rectangle or SnipMode.Freeform:
                _dragging = true;
                _dragStart = _cursor;
                _freeform.Clear();
                _freeform.Add(new Vector2(_cursor.X, _cursor.Y));
                Native.SetCapture(window.Handle);
                RenderAll();
                break;

            case SnipMode.Window or SnipMode.FullScreen when _highlight is { } area:
                Finish(new SnipOutcome(SnipOutcomeKind.Snipped, _mode, area));
                break;
        }
    }

    private void OnMouseUp(Native.POINT at)
    {
        _cursor = at;
        if (_pressedPart != ToolbarPart.None)
        {
            ToolbarPart pressed = _pressedPart;
            _pressedPart = ToolbarPart.None;
            if (HitTest(_cursor.X, _cursor.Y) == pressed)
                OnToolbarPart(pressed);
            else
                RenderAll();
            return;
        }

        if (!_dragging)
            return;

        _dragging = false;
        Native.ReleaseCapture();
        if (_mode == SnipMode.Rectangle)
        {
            PixelRect area = DragRectangle().Intersect(_desktop);
            if (area.Width >= 2 && area.Height >= 2)
            {
                Finish(new SnipOutcome(SnipOutcomeKind.Snipped, _mode, area));
                return;
            }
        }
        else if (_freeform.Count >= 3)
        {
            PixelRect area = Bounds(_freeform).Intersect(_desktop);
            if (area.Width >= 2 && area.Height >= 2)
            {
                Finish(new SnipOutcome(SnipOutcomeKind.Snipped, _mode, area, _freeform.ToArray()));
                return;
            }
        }

        _freeform.Clear();
        RenderAll();
    }

    private void OnToolbarPart(ToolbarPart part)
    {
        switch (part)
        {
            case ToolbarPart.Close:
                Finish(new SnipOutcome(SnipOutcomeKind.Cancelled, _mode));
                return;
            case ToolbarPart.RecordTab:
                Finish(new SnipOutcome(SnipOutcomeKind.HandOff, _mode, Tool: HandOffTool.Record));
                return;
            case ToolbarPart.Draw:
                Finish(new SnipOutcome(SnipOutcomeKind.HandOff, _mode, Tool: HandOffTool.Draw));
                return;
            case ToolbarPart.ColorPicker:
                _picking = true;
                _toolbar.FlyoutOpen = false;
                break;
            case ToolbarPart.PickerBack:
                _picking = false;
                _picker.MenuOpen = false;
                break;
            case ToolbarPart.PickerClose:
                Finish(new SnipOutcome(SnipOutcomeKind.Cancelled, _mode));
                return;
            case ToolbarPart.PickerFormat:
                _picker.MenuOpen = !_picker.MenuOpen;
                break;
            case ToolbarPart.FormatHex or ToolbarPart.FormatRgb or ToolbarPart.FormatHsl:
                _picker.Format = (ColorFormat)(part - ToolbarPart.FormatHex);
                _picker.MenuOpen = false;
                break;
            case ToolbarPart.TextExtractor:
                Finish(new SnipOutcome(SnipOutcomeKind.HandOff, _mode, Tool: HandOffTool.TextExtractor));
                return;
            case ToolbarPart.ShapeDropdown:
                _toolbar.FlyoutOpen = !_toolbar.FlyoutOpen;
                break;
            case ToolbarPart.MenuRectangle or ToolbarPart.MenuWindow or ToolbarPart.MenuFullScreen or ToolbarPart.MenuFreeform:
                _mode = (SnipMode)(part - ToolbarPart.MenuRectangle);
                _toolbar.FlyoutOpen = false;
                if (_mode == SnipMode.FullScreen && _windows.Count == 1)
                {
                    // With one monitor there is nothing to choose: snip it straight away, as Windows does.
                    Finish(new SnipOutcome(SnipOutcomeKind.Snipped, SnipMode.FullScreen, _windows[0].Bounds));
                    return;
                }

                break;
        }

        UpdateHover();
        RenderAll();
    }

    private const uint WM_RBUTTONUP = 0x205;
    private const int VK_APPS = 0x5D, VK_F10 = 0x79, VK_SHIFT = 0x10;
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);

    /// <summary>SnipHDR's menu over the overlay; any open flyout closes first, as a click outside it would.</summary>
    private void OpenContextMenu(OverlayWindow window, int x, int y)
    {
        _toolbar.FlyoutOpen = false;
        _picker.MenuOpen = false;
        _hoverPart = ToolbarPart.None;
        RenderAll();
        if (_options.ContextMenu!(window.Handle, x, y))
        {
            Finish(new SnipOutcome(SnipOutcomeKind.Cancelled, _mode));
            return;
        }

        Native.GetCursorPos(out _cursor);
        UpdateHover();
        RenderAll();
    }

    private void PickColor()
    {
        if (_picker.Contains(_cursor.X, _cursor.Y) || !_desktop.Contains(_cursor.X, _cursor.Y))
            return;
        Finish(new SnipOutcome(SnipOutcomeKind.ColorPicked, _mode, PixelRect.FromSize(_cursor.X, _cursor.Y, 1, 1), Text: _picker.CodeAt(_cursor.X, _cursor.Y)));
    }

    private void UpdateHover()
    {
        _highlight = null;
        if (_picking || _dragging || _toolbar.Contains(_cursor.X, _cursor.Y))
            return;

        if (!_pointerMoved)
            return;

        if (_mode == SnipMode.Window)
        {
            SnipWindow? window = _snipWindows.FirstOrDefault(w => w.Bounds.Contains(_cursor.X, _cursor.Y));
            if (window is not null)
                _highlight = window.Bounds.Intersect(_desktop);
        }
        else if (_mode == SnipMode.FullScreen)
        {
            _highlight = _windows.FirstOrDefault(w => w.Bounds.Contains(_cursor.X, _cursor.Y))?.Bounds;
        }
    }

    private void RenderAll()
    {
        foreach (OverlayWindow window in _windows)
            Render(window);
    }

    private void Render(OverlayWindow window)
    {
        RenderTo(window, window.Target);
        window.Present();
    }

    private void RenderTo(OverlayWindow window, ID2D1Image target)
    {
        ID2D1DeviceContext dc = _graphics.Context;
        PixelRect b = window.Bounds;
        var monitor = new Rect(b.Left, b.Top, b.Width, b.Height);
        // Windows hides the toolbar while a rectangle is dragged, but keeps it during a freeform drag.
        bool showToolbar = !_options.PlainFrame && window.Capture.Monitor == _toolbar.Monitor && !(_dragging && _mode == SnipMode.Rectangle);
        bool showCard = _picking && !_options.PlainFrame && b.Contains(_cursor.X, _cursor.Y) && !_picker.Contains(_cursor.X, _cursor.Y);
        if (showToolbar && _picking)
            _picker.PrepareToolbar(dc, _hoverPart, _pressedPart);
        else if (showToolbar)
            _toolbar.Prepare(dc, _mode, _hoverPart, _pressedPart);
        if (showCard)
            _picker.PrepareCard(dc, _cursor.X, _cursor.Y, b);

        dc.Target = target;
        dc.BeginDraw();
        dc.Transform = Matrix3x2.CreateTranslation(-b.Left, -b.Top); // draw in desktop pixel coordinates
        dc.DrawBitmap(window.Frozen, monitor, 1f, BitmapInterpolationMode.NearestNeighbor, null);

        if (!_options.PlainFrame && _picking)
        {
            // The colour picker shows the screen as it is: no dimming, just its toolbar and the card.
            if (showCard)
                _picker.DrawCard(dc, window.Capture.SdrWhiteScale, window.Capture.IsHdr);
            if (showToolbar)
                _picker.DrawToolbar(dc, window.Capture.SdrWhiteScale, window.Capture.IsHdr);
        }
        else if (!_options.PlainFrame)
        {
            dc.FillRectangle(monitor, window.DimBrush);

            // Rectangle drag: the selection shows undimmed inside a white dashed border just outside it.
            // Window mode: the window under the cursor shows undimmed, with no border.
            bool draggingRectangle = _dragging && _mode == SnipMode.Rectangle;
            PixelRect? lit = draggingRectangle ? DragRectangle() : _highlight;
            if (lit is { } area && !(area = area.Intersect(b)).IsEmpty)
            {
                var clip = new Rect(area.Left, area.Top, area.Width, area.Height);
                dc.PushAxisAlignedClip(clip, AntialiasMode.Aliased);
                dc.DrawBitmap(window.Frozen, monitor, 1f, BitmapInterpolationMode.NearestNeighbor, null);
                dc.PopAxisAlignedClip();

                if (draggingRectangle)
                    DrawSelectionBorder(dc, window, area);
            }

            // Freeform: a white line with a thin black edge on each side; the area stays dimmed.
            if (_dragging && _mode == SnipMode.Freeform && _freeform.Count >= 2)
            {
                float w = 1.6f * (float)window.Capture.Monitor.Scale;
                using ID2D1PathGeometry path = _graphics.D2DFactory.CreatePathGeometry();
                using (ID2D1GeometrySink sink = path.Open())
                {
                    sink.BeginFigure(_freeform[0], FigureBegin.Hollow);
                    for (int i = 1; i < _freeform.Count; i++)
                        sink.AddLine(_freeform[i]);
                    sink.EndFigure(FigureEnd.Open);
                    sink.Close();
                }

                dc.DrawGeometry(path, window.EdgeBrush, w * 2, _graphics.RoundStroke);
                dc.DrawGeometry(path, window.BorderBrush, w, _graphics.RoundStroke);
            }

            // Windows fades the toolbar out while a selection is being dragged.
            if (showToolbar)
                _toolbar.Draw(dc, window.Capture.SdrWhiteScale, window.Capture.IsHdr);
        }

        dc.EndDraw();
        dc.Target = null;
    }

    /// <summary>
    /// Draws the toolbar monitor's overlay offscreen, in the given state, and returns its raw pixels
    /// (same format as that monitor's capture). Lets the overlay be checked without showing it.
    /// </summary>
    public (MonitorCapture Capture, byte[] Pixels) RenderPreview(SnipMode mode, bool menuOpen, ToolbarPart hover = ToolbarPart.None,
        IReadOnlyList<Vector2>? drag = null, Vector2? picker = null, int zoomSteps = 0, bool formatMenu = false)
    {
        _mode = mode;
        _picking = picker is not null;
        if (picker is { } at)
        {
            _cursor = new Native.POINT { X = (int)at.X, Y = (int)at.Y };
            _picker.ZoomBy(-100);
            _picker.ZoomBy(zoomSteps);
            _picker.MenuOpen = formatMenu;
        }

        _freeform.Clear();
        _dragging = drag is { Count: >= 2 };
        if (drag is { Count: >= 2 })
        {
            _dragStart = new Native.POINT { X = (int)drag[0].X, Y = (int)drag[0].Y };
            _cursor = new Native.POINT { X = (int)drag[^1].X, Y = (int)drag[^1].Y };
            _freeform.AddRange(drag);
        }

        _toolbar.FlyoutOpen = menuOpen;
        _hoverPart = hover;
        OverlayWindow window = _windows.First(w => w.Capture.Monitor == _toolbar.Monitor);
        PixelRect b = window.Bounds;
        Vortice.DXGI.Format format = window.Capture.IsHdr ? Vortice.DXGI.Format.R16G16B16A16_Float : Vortice.DXGI.Format.B8G8R8A8_UNorm;
        var size = new SizeI(b.Width, b.Height);
        var pixelFormat = new Vortice.DCommon.PixelFormat(format, Vortice.DCommon.AlphaMode.Premultiplied);

        using ID2D1Bitmap1 target = _graphics.Context.CreateBitmap(size, IntPtr.Zero, 0, new BitmapProperties1(pixelFormat, 96, 96, BitmapOptions.Target));
        using ID2D1Bitmap1 readback = _graphics.Context.CreateBitmap(size, IntPtr.Zero, 0,
            new BitmapProperties1(pixelFormat, 96, 96, BitmapOptions.CpuRead | BitmapOptions.CannotDraw));
        RenderTo(window, target);
        readback.CopyFromBitmap(target);
        _dragging = false;
        _freeform.Clear();
        _picking = false;

        int rowBytes = window.Capture.Frame.Stride;
        var pixels = new byte[rowBytes * b.Height];
        Vortice.Direct2D1.MappedRectangle mapped = readback.Map(MapOptions.Read);
        try
        {
            for (int y = 0; y < b.Height; y++)
                Marshal.Copy(mapped.Bits + y * (int)mapped.Pitch, pixels, y * rowBytes, rowBytes);
        }
        finally
        {
            readback.Unmap();
        }

        return (window.Capture, pixels);
    }

    /// <summary>
    /// Snipping Tool's selection border, as measured at 125%: white dashes of 4 DIP with 3 DIP gaps, phased from
    /// the top-left corner, all outside the selection. Top and left are a full pixel plus a faint second pixel;
    /// bottom and right are one pixel.
    /// </summary>
    private void DrawSelectionBorder(ID2D1DeviceContext dc, OverlayWindow window, PixelRect area)
    {
        float scale = (float)window.Capture.Monitor.Scale;
        float on = 4 * scale, off = 3 * scale, period = on + off, phase = 0.96f * scale;
        var bounds = new Rect(area.Left - 2, area.Top - 2, area.Width + 3, area.Height + 3);
        dc.PushAxisAlignedClip(bounds, AntialiasMode.Aliased);

        void Dashed(Vector2 from, Vector2 to, float width)
        {
            using ID2D1StrokeStyle style = _graphics.D2DFactory.CreateStrokeStyle(
                new StrokeStyleProperties { DashStyle = DashStyle.Custom, StartCap = CapStyle.Flat, EndCap = CapStyle.Flat, DashCap = CapStyle.Flat },
                [on / width, off / width]);
            dc.DrawLine(from, to, window.BorderBrush, width, style);
        }

        float x0 = area.Left + phase - period, y0 = area.Top + phase - period;
        const float near = 1.28f; // covers the outer pixel fully and the next one partly
        Dashed(new Vector2(x0, area.Top - 2 + near / 2), new Vector2(area.Right + 1, area.Top - 2 + near / 2), near);
        Dashed(new Vector2(area.Left - 2 + near / 2, y0), new Vector2(area.Left - 2 + near / 2, area.Bottom + 1), near);
        Dashed(new Vector2(x0, area.Bottom + 0.5f), new Vector2(area.Right + 1, area.Bottom + 0.5f), 1);
        Dashed(new Vector2(area.Right + 0.5f, y0), new Vector2(area.Right + 0.5f, area.Bottom + 1), 1);
        dc.PopAxisAlignedClip();
    }

    // Like Snipping Tool, the pixel under the cursor at the far corner is not included (a 2600 -> 3300 drag is 700 wide).
    private PixelRect DragRectangle() => new(
        Math.Min(_dragStart.X, _cursor.X), Math.Min(_dragStart.Y, _cursor.Y), Math.Max(_dragStart.X, _cursor.X), Math.Max(_dragStart.Y, _cursor.Y));

    private static PixelRect Bounds(IReadOnlyList<Vector2> points)
    {
        float left = points.Min(p => p.X), top = points.Min(p => p.Y), right = points.Max(p => p.X), bottom = points.Max(p => p.Y);
        return new PixelRect((int)MathF.Floor(left), (int)MathF.Floor(top), (int)MathF.Ceiling(right) + 1, (int)MathF.Ceiling(bottom) + 1);
    }

    private void Finish(SnipOutcome outcome)
    {
        _outcome ??= outcome;
        Native.PostMessage(IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero); // wake the loop so it sees the outcome
    }

    public void Dispose()
    {
        foreach (OverlayWindow window in _windows)
        {
            Sessions.Remove(window.Handle);
            window.Dispose();
        }

        _toolbar.Dispose();
        _picker.Dispose();
        _fonts.Dispose();
        _graphics.Dispose();
        if (LeakedReferences > 0)
            Program.Log($"overlay: {LeakedReferences} graphics reference(s) were not released; SnipHDR's memory use will grow with every snip");
    }

    /// <summary>What the user picked; null while the overlay is open.</summary>
    internal SnipOutcome? Outcome => _outcome;

    /// <summary>The overlay's windows, one per monitor.</summary>
    internal IReadOnlyList<IntPtr> Handles => _windows.ConvertAll(w => w.Handle);

    /// <summary>Graphics references left after <see cref="Dispose"/>; must be 0 (see <see cref="GraphicsDevice.LeftoverReferences"/>).</summary>
    internal int LeakedReferences => _graphics.LeftoverReferences;

    private static void RegisterClass(IntPtr instance)
    {
        if (_classRegistered)
            return;

        var windowClass = new Native.WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<Native.WNDCLASSEX>(),
            lpfnWndProc = WindowProcedure,
            hInstance = instance,
            lpszClassName = OverlayWindow.ClassName,
        };
        if (Native.RegisterClassEx(ref windowClass) == 0)
            throw new InvalidOperationException($"Could not register the overlay window class (error {Marshal.GetLastWin32Error()}).");
        _classRegistered = true;
    }

    private static IntPtr StaticWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (Sessions.TryGetValue(hwnd, out SnipSession? session))
        {
            OverlayWindow? window = session._windows.FirstOrDefault(w => w.Handle == hwnd);
            if (window is not null)
                return session.HandleMessage(window, message, wParam, lParam);
        }

        return Native.DefWindowProc(hwnd, message, wParam, lParam);
    }
}
