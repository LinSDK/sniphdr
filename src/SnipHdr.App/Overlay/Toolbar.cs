using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using SnipHdr.Core;
using SnipHdr.Platform.Capture;
using SnipHdr.Platform.Displays;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.Direct2D1.Effects;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace SnipHdr.App.Overlay;

internal enum ToolbarPart
{
    None,
    SnipTab,
    RecordTab,
    ShapeDropdown,
    Draw,
    ColorPicker,
    TextExtractor,
    Close,
    MenuRectangle,
    MenuWindow,
    MenuFullScreen,
    MenuFreeform,
    PickerBack,
    PickerFormat,
    PickerClose,
    FormatHex,
    FormatRgb,
    FormatHsl,
}

/// <summary>
/// Windows' snip toolbar and its shape menu, laid out from measurements of Snipping Tool 11.2608.
/// It is drawn into an SDR layer exactly as WinUI would draw it, then placed on the overlay;
/// on HDR monitors the layer is converted to scRGB at the monitor's SDR white.
/// </summary>
internal sealed class Toolbar : IDisposable
{
    // Layout in DIPs, measured at 125% (one DIP = 1.25 px there).
    private const float Width = 330f, Height = 48.8f, TopMargin = 12.8f, Corner = 8f;
    private const float GroupLeft = 8f, GroupTop = 8f, GroupWidth = 76.8f, GroupHeight = 32f, ControlCorner = 4f;
    private const float ButtonSize = 40f, IconSize = 16f, ChevronSize = 11f;
    private const float FlyoutLeft = 92.8f, FlyoutTop = 0.8f, FlyoutWidth = 133.6f, FlyoutPadding = 4.4f, ItemPitch = 36.8f;

    private static readonly (ToolbarPart Part, string Glyph, float CenterX)[] Buttons =
    [
        (ToolbarPart.Draw, "", 167.6f),
        (ToolbarPart.ColorPicker, "", 216.4f),
        (ToolbarPart.TextExtractor, "", 256.4f),
        (ToolbarPart.Close, "", 304.8f),
    ];

    private static readonly float[] Separators = [192.4f, 281.6f];

    private static readonly (ToolbarPart Part, SnipMode Mode, string Glyph, string Label)[] MenuItems =
    [
        (ToolbarPart.MenuRectangle, SnipMode.Rectangle, "", "Rectangle"),
        (ToolbarPart.MenuWindow, SnipMode.Window, "", "Window"),
        (ToolbarPart.MenuFullScreen, SnipMode.FullScreen, "", "Full screen"),
        (ToolbarPart.MenuFreeform, SnipMode.Freeform, "", "Freeform"),
    ];

    private readonly float _scale;
    private readonly ToolbarTheme _theme;
    private readonly UiFonts _fonts;
    private readonly IReadOnlyList<MonitorCapture> _captures;
    private readonly ID2D1Bitmap1 _layer;
    private readonly ID2D1Bitmap1 _toolbarAcrylic;
    private ID2D1Bitmap1? _flyoutAcrylic;
    private readonly PixelRect _layerBounds;
    private readonly PixelRect _toolbarPixels;
    private readonly byte[] _toolbarAcrylicPixels;
    private (SnipMode, ToolbarPart, ToolbarPart, bool)? _drawnState;

    public Toolbar(GraphicsDevice graphics, MonitorInfo monitor, IReadOnlyList<MonitorCapture> captures, ToolbarTheme theme, UiFonts fonts, double dim)
    {
        Monitor = monitor;
        _scale = (float)monitor.Scale;
        _theme = theme;
        _fonts = fonts;
        _captures = captures;
        Dim = dim;

        float left = MathF.Round(monitor.Bounds.Left + (monitor.Bounds.Width - D(Width)) / 2);
        float top = MathF.Round(monitor.Bounds.Top + D(TopMargin));
        Bounds = new RectangleF(left, top, MathF.Round(D(Width)), MathF.Round(D(Height)));
        Flyout = new RectangleF(MathF.Round(left + D(FlyoutLeft)), MathF.Round(top + D(FlyoutTop)),
            MathF.Round(D(FlyoutWidth)), MathF.Round(D(FlyoutPadding * 2 + ItemPitch * MenuItems.Length)));

        RectangleF union = RectangleF.Union(Bounds, Flyout);
        int margin = (int)MathF.Ceiling(D(16)); // room for the menu's shadow
        _layerBounds = new PixelRect((int)union.Left - margin, (int)union.Top - 1, (int)MathF.Ceiling(union.Right) + margin, (int)MathF.Ceiling(union.Bottom) + margin);

        ID2D1DeviceContext dc = graphics.Context;
        _layer = dc.CreateBitmap(new SizeI(_layerBounds.Width, _layerBounds.Height), IntPtr.Zero, 0,
            new BitmapProperties1(new PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96, BitmapOptions.Target));

        _toolbarPixels = ToPixels(Bounds);
        _toolbarAcrylicPixels = Acrylic.Render(captures, _toolbarPixels, dim, theme.AcrylicTint, theme.ToolbarAcrylicOpacity, _scale);
        _toolbarAcrylic = CreateBitmap(dc, _toolbarPixels, _toolbarAcrylicPixels);
    }

    public MonitorInfo Monitor { get; }

    public RectangleF Bounds { get; }

    public RectangleF Flyout { get; }

    public bool FlyoutOpen { get; set; }

    public double Dim { get; }

    public bool Contains(int x, int y)
        => Bounds.Contains(x + 0.5f, y + 0.5f) || (FlyoutOpen && Flyout.Contains(x + 0.5f, y + 0.5f));

    public ToolbarPart HitTest(int x, int y)
    {
        var p = new PointF(x + 0.5f, y + 0.5f);
        if (FlyoutOpen)
        {
            for (int i = 0; i < MenuItems.Length; i++)
            {
                if (MenuItemBounds(i).Contains(p))
                    return MenuItems[i].Part;
            }

            if (Flyout.Contains(p))
                return ToolbarPart.None;
        }

        if (!Bounds.Contains(p))
            return ToolbarPart.None;
        if (TabBounds(0).Contains(p))
            return ToolbarPart.SnipTab;
        if (TabBounds(1).Contains(p))
            return ToolbarPart.RecordTab;
        if (DropdownBounds().Contains(p))
            return ToolbarPart.ShapeDropdown;
        foreach ((ToolbarPart part, _, float centerX) in Buttons)
        {
            if (ButtonBounds(centerX).Contains(p))
                return part;
        }

        return ToolbarPart.None;
    }

    /// <summary>Brings the toolbar layer up to date. Call outside BeginDraw/EndDraw; it leaves no target set.</summary>
    public void Prepare(ID2D1DeviceContext dc, SnipMode mode, ToolbarPart hover, ToolbarPart pressed)
    {
        var state = (mode, hover, pressed, FlyoutOpen);
        if (_drawnState == state)
            return;
        RedrawLayer(dc, mode, hover, pressed);
        dc.Target = null;
        _drawnState = state;
    }

    /// <summary>Places the prepared toolbar (and menu, when open) on the current target, which uses desktop coordinates.</summary>
    public void Draw(ID2D1DeviceContext dc, double sdrWhiteScale, bool hdr)
        => SdrLayer.Draw(dc, _layer, new Vector2(_layerBounds.Left, _layerBounds.Top), sdrWhiteScale, hdr);

    private void RedrawLayer(ID2D1DeviceContext dc, SnipMode mode, ToolbarPart hover, ToolbarPart pressed)
    {
        dc.Target = _layer;
        dc.BeginDraw();
        dc.Clear(new Color4(0, 0, 0, 0));
        dc.Transform = Matrix3x2.CreateTranslation(-_layerBounds.Left, -_layerBounds.Top);
        dc.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;

        using ID2D1SolidColorBrush brush = dc.CreateSolidColorBrush(_theme.Foreground);
        ID2D1SolidColorBrush Paint(Color4 color)
        {
            brush.Color = color;
            return brush;
        }

        // Surface: acrylic, then a hairline border.
        DrawAcrylic(dc, _toolbarAcrylic, Bounds, D(Corner));
        dc.DrawRoundedRectangle(Rounded(Inset(Bounds, -0.5f), D(Corner) + 0.5f), Paint(_theme.SurfaceBorder), 1);

        // Snip | Record segmented switch. Snip is always the selected half here.
        RectangleF group = GroupBounds();
        dc.FillRoundedRectangle(Rounded(group, D(ControlCorner)), Paint(_theme.GroupFill));
        dc.DrawRoundedRectangle(Rounded(Inset(group, 0.5f), D(ControlCorner)), Paint(_theme.GroupBorder), 1);
        RectangleF snipTab = TabBounds(0), recordTab = TabBounds(1);
        if (hover == ToolbarPart.RecordTab || pressed == ToolbarPart.RecordTab)
            dc.FillRoundedRectangle(Rounded(recordTab, D(ControlCorner)), Paint(pressed == ToolbarPart.RecordTab ? _theme.PressedFill : _theme.HoverFill));
        dc.FillRoundedRectangle(Rounded(snipTab, D(ControlCorner)), Paint(_theme.SelectedFill));
        dc.DrawRoundedRectangle(Rounded(Inset(snipTab, -0.5f), D(ControlCorner)), Paint(_theme.SelectedBorder), 1);
        float pillWidth = MathF.Round(D(16)), pillHeight = MathF.Round(D(3));
        var pill = new RectangleF(MathF.Round(snipTab.X + (snipTab.Width - pillWidth) / 2), snipTab.Bottom - pillHeight, pillWidth, pillHeight);
        dc.FillRoundedRectangle(Rounded(pill, pillHeight / 2), Paint(_theme.Accent));
        DrawGlyph(dc, "", snipTab, D(IconSize), Paint(_theme.Foreground));
        DrawGlyph(dc, "", recordTab, D(IconSize), Paint(_theme.Foreground));

        // Shape dropdown: current shape's icon and a chevron.
        RectangleF dropdown = DropdownBounds();
        if (hover == ToolbarPart.ShapeDropdown || pressed == ToolbarPart.ShapeDropdown || FlyoutOpen)
            dc.FillRoundedRectangle(Rounded(dropdown, D(ControlCorner)), Paint(pressed == ToolbarPart.ShapeDropdown ? _theme.PressedFill : _theme.HoverFill));
        DrawGlyph(dc, MenuItems[(int)mode].Glyph, Centered(Bounds.X + D(111.6f), D(IconSize)), D(IconSize), Paint(_theme.Foreground));
        DrawGlyph(dc, "", Centered(Bounds.X + D(129.6f), D(IconSize)), D(ChevronSize), Paint(_theme.Foreground));

        foreach ((ToolbarPart part, string glyph, float centerX) in Buttons)
        {
            RectangleF button = ButtonBounds(centerX);
            if (hover == part || pressed == part)
                dc.FillRoundedRectangle(Rounded(button, D(ControlCorner)), Paint(pressed == part ? _theme.PressedFill : _theme.HoverFill));
            DrawGlyph(dc, glyph, button, D(IconSize), Paint(_theme.Foreground));
        }

        foreach (float x in Separators)
        {
            float px = MathF.Round(Bounds.X + D(x)) + 0.5f;
            dc.DrawLine(new Vector2(px, Bounds.Y + D(12.4f)), new Vector2(px, Bounds.Y + D(36.4f)), Paint(_theme.Separator), 1);
        }

        if (FlyoutOpen)
            DrawFlyout(dc, mode, hover, pressed, Paint);

        dc.EndDraw();
    }

    private void DrawFlyout(ID2D1DeviceContext dc, SnipMode mode, ToolbarPart hover, ToolbarPart pressed, Func<Color4, ID2D1SolidColorBrush> paint)
    {
        float corner = D(Corner);
        // Soft shadow: a few widening, fading outlines.
        for (int i = 1; i <= 8; i++)
        {
            float spread = i * D(1.5f);
            var ring = new RectangleF(Flyout.X - spread, Flyout.Y - spread + D(4), Flyout.Width + spread * 2, Flyout.Height + spread * 2);
            dc.FillRoundedRectangle(Rounded(ring, corner + spread), paint(new Color4(0, 0, 0, 0.018f)));
        }

        _flyoutAcrylic ??= CreateFlyoutAcrylic(dc);
        // The menu shows no border of its own: its acrylic starts one pixel in from the flyout's edge.
        DrawAcrylic(dc, _flyoutAcrylic, Inset(Flyout, 1), corner - 1);

        for (int i = 0; i < MenuItems.Length; i++)
        {
            (ToolbarPart part, SnipMode itemMode, string glyph, string label) = MenuItems[i];
            RectangleF item = MenuItemBounds(i);
            if (itemMode == mode || hover == part || pressed == part)
                dc.FillRoundedRectangle(Rounded(item, D(ControlCorner)), paint(pressed == part ? _theme.PressedFill : _theme.HoverFill));
            if (itemMode == mode)
            {
                float barHeight = MathF.Round(D(16)), barWidth = MathF.Round(D(3));
                var bar = new RectangleF(MathF.Round(Flyout.X + D(6.4f)), MathF.Round(item.Y + (item.Height - barHeight) / 2), barWidth, barHeight);
                dc.FillRoundedRectangle(Rounded(bar, barWidth / 2), paint(_theme.Accent));
            }

            float centerY = item.Y + item.Height / 2;
            DrawGlyph(dc, glyph, new RectangleF(Flyout.X + D(17.6f), centerY - D(IconSize) / 2, D(IconSize), D(IconSize)), D(IconSize), paint(_theme.Foreground));
            var text = new RectangleF(Flyout.X + D(42.4f), item.Y, Flyout.Right - Flyout.X - D(42.4f), item.Height);
            dc.DrawText(label, _fonts.Label(D(14)), ToRect(text), paint(_theme.Foreground), DrawTextOptions.None, MeasuringMode.Natural);
        }
    }

    /// <summary>The menu's acrylic sees the toolbar under it, so blend over the dimmed screen with the toolbar pasted in.</summary>
    private ID2D1Bitmap1 CreateFlyoutAcrylic(ID2D1DeviceContext dc)
    {
        PixelRect area = ToPixels(Flyout);
        byte[] pixels = Acrylic.Render(_captures, area, Dim, _theme.FlyoutAcrylicTint, _theme.FlyoutAcrylicOpacity, _scale,
            _toolbarPixels, _toolbarAcrylicPixels);
        return CreateBitmap(dc, area, pixels);
    }

    private void DrawAcrylic(ID2D1DeviceContext dc, ID2D1Bitmap1 acrylic, RectangleF bounds, float corner)
    {
        using ID2D1BitmapBrush1 fill = dc.CreateBitmapBrush(acrylic);
        fill.Transform = Matrix3x2.CreateTranslation(bounds.X, bounds.Y);
        fill.InterpolationMode = BitmapInterpolationMode.NearestNeighbor;
        dc.FillRoundedRectangle(Rounded(bounds, corner), fill);
    }

    private void DrawGlyph(ID2D1DeviceContext dc, string glyph, RectangleF box, float size, ID2D1Brush brush)
        => dc.DrawText(glyph, _fonts.Icon(size), ToRect(box), brush, DrawTextOptions.None, MeasuringMode.Natural);

    private RectangleF GroupBounds() => Snap(new RectangleF(Bounds.X + D(GroupLeft), Bounds.Y + D(GroupTop), D(GroupWidth), D(GroupHeight)));

    private RectangleF TabBounds(int index)
    {
        RectangleF group = GroupBounds();
        float inset = 1, half = (group.Width - inset * 2) / 2;
        return Snap(new RectangleF(group.X + inset + half * index, group.Y + inset, half, group.Height - inset * 2));
    }

    private RectangleF DropdownBounds() => Snap(new RectangleF(Bounds.X + D(FlyoutLeft), Bounds.Y + (Bounds.Height - D(ButtonSize)) / 2, D(52), D(ButtonSize)));

    private RectangleF ButtonBounds(float centerX)
        => Snap(new RectangleF(Bounds.X + D(centerX - ButtonSize / 2), Bounds.Y + (Bounds.Height - D(ButtonSize)) / 2, D(ButtonSize), D(ButtonSize)));

    private RectangleF MenuItemBounds(int index)
        => Snap(new RectangleF(Flyout.X + D(5.6f), Flyout.Y + D(FlyoutPadding + ItemPitch * index + 2), Flyout.Width - D(11.2f), D(ItemPitch - 4)));

    private RectangleF Centered(float centerX, float size) => new(centerX - size / 2, Bounds.Y + Bounds.Height / 2 - size / 2, size, size);

    private float D(float dip) => dip * _scale;

    internal static RectangleF Snap(RectangleF r)
    {
        float left = MathF.Round(r.Left), top = MathF.Round(r.Top);
        return new RectangleF(left, top, MathF.Round(r.Right) - left, MathF.Round(r.Bottom) - top);
    }

    internal static RectangleF Inset(RectangleF r, float by) => new(r.X + by, r.Y + by, r.Width - by * 2, r.Height - by * 2);

    internal static RoundedRectangle Rounded(RectangleF r, float radius) => new(r, radius, radius);

    internal static Rect ToRect(RectangleF r) => new(r.X, r.Y, r.Width, r.Height);

    internal static PixelRect ToPixels(RectangleF r)
        => new((int)MathF.Floor(r.Left), (int)MathF.Floor(r.Top), (int)MathF.Ceiling(r.Right), (int)MathF.Ceiling(r.Bottom));

    internal static ID2D1Bitmap1 CreateBitmap(ID2D1DeviceContext dc, PixelRect area, byte[] bgra)
    {
        GCHandle pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
        try
        {
            return dc.CreateBitmap(new SizeI(area.Width, area.Height), pin.AddrOfPinnedObject(), (uint)(area.Width * 4),
                new BitmapProperties1(new PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96, BitmapOptions.None));
        }
        finally
        {
            pin.Free();
        }
    }

    public void Dispose()
    {
        _layer.Dispose();
        _toolbarAcrylic.Dispose();
        _flyoutAcrylic?.Dispose();
    }
}
