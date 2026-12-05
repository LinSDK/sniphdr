using System.Drawing;
using System.Numerics;
using SnipHdr.Core;
using SnipHdr.Platform.Capture;
using SnipHdr.Platform.Displays;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace SnipHdr.App.Overlay;

/// <summary>
/// The overlay's colour picker, laid out from measurements of Snipping Tool 11.2608's own: a small toolbar
/// (back, format, close) in place of the snip toolbar, and a card under the pointer with a swatch, the colour's
/// code and its name. Scrolling up opens a loupe that magnifies the pixels around the pointer.
/// Colours are read from the frozen capture after SnipHDR's exact HDR-to-SDR conversion.
/// </summary>
internal sealed class ColorPicker : IDisposable
{
    // Toolbar, in DIPs measured at 125%.
    private const float Width = 174.4f, Height = 41.6f, TopMargin = 12.8f, Corner = 8f, ControlCorner = 4f;
    private const float IconSize = 16f, ChevronSize = 11f, ButtonWidth = 40f, ButtonHeight = 32f;
    private const float BackCenter = 24.4f, FirstSeparator = 48.8f, FormatLeft = 52.8f, FormatRight = 120.8f, SecondSeparator = 124.8f, CloseCenter = 148f;
    private const float FormatTextLeft = 66.4f, FormatChevronCenter = 101.4f, SeparatorHeight = 24f;

    // Format menu: a dropdown laid over the format button with the chosen format's row centred on it.
    private const float MenuWidth = 188f, MenuPadding = 4.4f, MenuItemPitch = 36.8f, MenuItemInset = 4.8f, MenuItemTop = 6.4f;
    private const float MenuAccentLeft = 5.6f, MenuLabelLeft = 17.6f, MenuTemplateRight = 16f;
    private static readonly string[] Templates = ["#RRGGBB", "rgb(RRR, GGG, BBB)", "hsl(HHH, SSS%, LLL%)"];

    // Card and loupe.
    private const float CardHeight = 48f, CardPadding = 8f, SwatchSize = 32f, CardGap = 24f;
    private const float ValueSize = 14f, NameSize = 12f, ValueBaseline = 22.4f, NameBaseline = 38.4f;
    // Each scroll step magnifies 0.5x more and grows the loupe by a quarter (measured: 1.5x/100 px, 2x/125, 2.5x/155, 3x/195 at 125%).
    private const float LoupeSize = 80f, LoupeGrowth = 1.25f, MagnificationStep = 0.5f;
    private const int MaxZoomLevel = 6;

    private readonly GraphicsDevice _graphics;
    private readonly IReadOnlyList<MonitorCapture> _captures;
    private readonly List<MonitorImage> _images;
    private readonly ToolbarTheme _theme;
    private readonly UiFonts _fonts;
    private readonly float _scale;
    private readonly ID2D1Bitmap1 _toolbarLayer;
    private readonly ID2D1Bitmap1 _toolbarAcrylic;
    private readonly PixelRect _toolbarLayerBounds;
    private readonly Dictionary<ColorFormat, ID2D1Bitmap1> _menuAcrylic = [];
    private readonly float _monitorTop;
    private ID2D1Bitmap1? _cardLayer;
    private PixelRect _cardLayerBounds;
    private (ColorFormat, ToolbarPart, ToolbarPart, bool)? _drawnState;

    public ColorPicker(GraphicsDevice graphics, MonitorInfo monitor, IReadOnlyList<MonitorCapture> captures, ToolbarTheme theme, UiFonts fonts)
    {
        _graphics = graphics;
        _captures = captures;
        _images = captures.Select(c => c.ToMonitorImage()).ToList();
        _theme = theme;
        _fonts = fonts;
        Monitor = monitor;
        _scale = (float)monitor.Scale;

        float left = MathF.Round(monitor.Bounds.Left + (monitor.Bounds.Width - D(Width)) / 2);
        float top = MathF.Round(monitor.Bounds.Top + D(TopMargin));
        Bounds = new RectangleF(left, top, MathF.Round(D(Width)), MathF.Round(D(Height)));
        _monitorTop = monitor.Bounds.Top;

        RectangleF union = Bounds;
        foreach (ColorFormat format in Enum.GetValues<ColorFormat>())
            union = RectangleF.Union(union, MenuFor(format));
        int margin = 2;
        _toolbarLayerBounds = new PixelRect((int)union.Left - margin, Math.Min((int)union.Top - 1, monitor.Bounds.Top), (int)MathF.Ceiling(union.Right) + margin, (int)MathF.Ceiling(union.Bottom) + margin);
        ID2D1DeviceContext dc = graphics.Context;
        _toolbarLayer = CreateLayer(dc, _toolbarLayerBounds.Width, _toolbarLayerBounds.Height);
        PixelRect pixels = Toolbar.ToPixels(Bounds);
        _toolbarAcrylic = Toolbar.CreateBitmap(dc, pixels, Acrylic.Render(captures, pixels, 0, theme.PickerAcrylicTint, theme.PickerAcrylicOpacity, _scale));
    }

    public MonitorInfo Monitor { get; }

    public RectangleF Bounds { get; }

    public RectangleF Menu => MenuFor(Format);

    public bool MenuOpen { get; set; }

    public ColorFormat Format { get; set; } = ColorFormat.Hex;

    /// <summary>0 when the loupe is closed; each scroll step up adds one.</summary>
    public int ZoomLevel { get; private set; }

    private float Magnification => 1 + MagnificationStep * ZoomLevel;

    private int LoupePixels => (int)MathF.Round(D(LoupeSize) * MathF.Pow(LoupeGrowth, ZoomLevel - 1));

    public bool Contains(int x, int y)
        => Bounds.Contains(x + 0.5f, y + 0.5f) || (MenuOpen && Menu.Contains(x + 0.5f, y + 0.5f));

    public ToolbarPart HitTest(int x, int y)
    {
        var p = new PointF(x + 0.5f, y + 0.5f);
        if (MenuOpen)
        {
            for (int i = 0; i < 3; i++)
            {
                if (MenuItemBounds(i).Contains(p))
                    return ToolbarPart.FormatHex + i;
            }

            if (Menu.Contains(p))
                return ToolbarPart.None;
        }

        if (!Bounds.Contains(p))
            return ToolbarPart.None;
        if (ButtonBounds(BackCenter).Contains(p))
            return ToolbarPart.PickerBack;
        if (FormatBounds().Contains(p))
            return ToolbarPart.PickerFormat;
        if (ButtonBounds(CloseCenter).Contains(p))
            return ToolbarPart.PickerClose;
        return ToolbarPart.None;
    }

    /// <summary>Steps the loupe's magnification; <paramref name="steps"/> &gt; 0 zooms in.</summary>
    public void ZoomBy(int steps) => ZoomLevel = Math.Clamp(ZoomLevel + steps, 0, MaxZoomLevel);

    /// <summary>The converted (SDR) colour of one desktop pixel.</summary>
    public (byte R, byte G, byte B) ColorAt(int x, int y)
    {
        byte[] bgra = SnipComposer.Compose(_images, PixelRect.FromSize(x, y, 1, 1));
        return (bgra[2], bgra[1], bgra[0]);
    }

    public string CodeAt(int x, int y)
    {
        (byte r, byte g, byte b) = ColorAt(x, y);
        return ColorText.Format(r, g, b, Format);
    }

    public void PrepareToolbar(ID2D1DeviceContext dc, ToolbarPart hover, ToolbarPart pressed)
    {
        var state = (Format, hover, pressed, MenuOpen);
        if (_drawnState == state)
            return;

        dc.Target = _toolbarLayer;
        dc.BeginDraw();
        dc.Clear(new Color4(0, 0, 0, 0));
        dc.Transform = Matrix3x2.CreateTranslation(-_toolbarLayerBounds.Left, -_toolbarLayerBounds.Top);
        dc.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;
        using ID2D1SolidColorBrush brush = dc.CreateSolidColorBrush(_theme.Foreground);
        ID2D1SolidColorBrush Paint(Color4 color)
        {
            brush.Color = color;
            return brush;
        }

        FillAcrylic(dc, _toolbarAcrylic, Bounds, D(Corner));
        dc.DrawRoundedRectangle(Toolbar.Rounded(Toolbar.Inset(Bounds, -0.5f), D(Corner) + 0.5f), Paint(_theme.SurfaceBorder), 1);

        foreach ((ToolbarPart part, RectangleF box) in new[] { (ToolbarPart.PickerBack, ButtonBounds(BackCenter)), (ToolbarPart.PickerFormat, FormatBounds()), (ToolbarPart.PickerClose, ButtonBounds(CloseCenter)) })
        {
            if (hover == part || pressed == part || (part == ToolbarPart.PickerFormat && MenuOpen))
                dc.FillRoundedRectangle(Toolbar.Rounded(box, D(ControlCorner)), Paint(pressed == part ? _theme.PressedFill : _theme.HoverFill));
        }

        DrawGlyph(dc, "", Centered(Bounds.X + D(BackCenter), D(IconSize)), D(IconSize), Paint(_theme.Foreground));
        DrawGlyph(dc, "", Centered(Bounds.X + D(CloseCenter), D(IconSize)), D(IconSize), Paint(_theme.Foreground));
        DrawGlyph(dc, "", Centered(Bounds.X + D(FormatChevronCenter), D(IconSize)), D(ChevronSize), Paint(_theme.SecondaryForeground));
        IDWriteTextFormat label = _fonts.Text(D(14), FontWeight.Normal);
        (_, float baseline) = _fonts.Measure("HEX", label);
        float centerY = Bounds.Y + Bounds.Height / 2;
        dc.DrawText(ColorText.Label(Format), label, new Rect(Bounds.X + D(FormatTextLeft) - 1, MathF.Round(centerY + D(5)) - baseline, D(50), D(24)),
            Paint(_theme.Foreground), DrawTextOptions.None, MeasuringMode.Natural);

        foreach (float x in new[] { FirstSeparator, SecondSeparator })
        {
            float px = MathF.Round(Bounds.X + D(x)) + 0.5f;
            dc.DrawLine(new Vector2(px, MathF.Round(centerY - D(SeparatorHeight) / 2)), new Vector2(px, MathF.Round(centerY + D(SeparatorHeight) / 2)), Paint(_theme.PickerSeparator), 1);
        }

        if (MenuOpen)
            DrawMenu(dc, hover, pressed, Paint);

        dc.EndDraw();
        dc.Target = null;
        _drawnState = state;
    }

    public void DrawToolbar(ID2D1DeviceContext dc, double sdrWhiteScale, bool hdr)
        => SdrLayer.Draw(dc, _toolbarLayer, new Vector2(_toolbarLayerBounds.Left, _toolbarLayerBounds.Top), sdrWhiteScale, hdr);

    /// <summary>Redraws the card (and loupe, when zoomed) for the pointer at (<paramref name="x"/>, <paramref name="y"/>). Call outside BeginDraw.</summary>
    public void PrepareCard(ID2D1DeviceContext dc, int x, int y, PixelRect monitor)
    {
        (byte r, byte g, byte b) = ColorAt(x, y);
        string code = ColorText.Format(r, g, b, Format);
        string name = ColorNames.Get(r, g, b);
        IDWriteTextFormat valueFormat = _fonts.Text(D(ValueSize), FontWeight.SemiBold);
        IDWriteTextFormat nameFormat = _fonts.Text(D(NameSize), FontWeight.Normal);
        (float valueWidth, float valueBaseline) = _fonts.Measure(code, valueFormat);
        (float nameWidth, float nameBaseline) = _fonts.Measure(name, nameFormat);

        float cardWidth = MathF.Ceiling(D(CardPadding * 3 + SwatchSize) + Math.Max(valueWidth, nameWidth)) + 1;
        float cardHeight = MathF.Round(D(CardHeight));
        float left = x - MathF.Floor(cardWidth / 2), top = y + MathF.Round(D(CardGap));
        if (top + cardHeight > monitor.Bottom)
            top = y - MathF.Round(D(CardGap)) - cardHeight;
        left = Math.Clamp(left, monitor.Left + 1, monitor.Right - 1 - cardWidth);
        var card = new RectangleF(left, top, cardWidth, cardHeight);

        int loupe = LoupePixels;
        var loupeBox = new RectangleF(x - loupe / 2, y - loupe / 2, loupe, loupe);
        RectangleF union = ZoomLevel > 0 ? RectangleF.Union(card, loupeBox) : card;
        var needed = new PixelRect((int)MathF.Floor(union.Left) - 2, (int)MathF.Floor(union.Top) - 2, (int)MathF.Ceiling(union.Right) + 2, (int)MathF.Ceiling(union.Bottom) + 2);
        if (_cardLayer is null || needed.Width > _cardLayerBounds.Width || needed.Height > _cardLayerBounds.Height)
        {
            _cardLayer?.Dispose();
            _cardLayer = CreateLayer(dc, needed.Width + 64, needed.Height + 64);
        }

        _cardLayerBounds = PixelRect.FromSize(needed.Left, needed.Top, (int)_cardLayer.PixelSize.Width, (int)_cardLayer.PixelSize.Height);
        PixelRect cardPixels = Toolbar.ToPixels(card);
        byte[] acrylicPixels = Acrylic.Render(_captures, cardPixels, 0, _theme.FlyoutAcrylicTint, _theme.FlyoutAcrylicOpacity, _scale);
        using ID2D1Bitmap1 acrylic = Toolbar.CreateBitmap(dc, cardPixels, acrylicPixels);
        using ID2D1Bitmap1? zoomed = ZoomLevel > 0 ? ZoomedPixels(dc, x, y, loupe) : null;

        dc.Target = _cardLayer;
        dc.BeginDraw();
        dc.Clear(new Color4(0, 0, 0, 0));
        dc.Transform = Matrix3x2.CreateTranslation(-_cardLayerBounds.Left, -_cardLayerBounds.Top);
        dc.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;
        using ID2D1SolidColorBrush brush = dc.CreateSolidColorBrush(_theme.Foreground);

        if (zoomed is not null)
        {
            float radius = D(Corner);
            brush.Color = _theme.CardEdge;
            dc.FillRoundedRectangle(Toolbar.Rounded(loupeBox, radius), brush);
            using ID2D1BitmapBrush1 pixels = dc.CreateBitmapBrush(zoomed);
            pixels.InterpolationMode = BitmapInterpolationMode.NearestNeighbor;
            pixels.Transform = Matrix3x2.CreateTranslation(loupeBox.X, loupeBox.Y);
            dc.FillRoundedRectangle(Toolbar.Rounded(Toolbar.Inset(loupeBox, 1), radius - 1), pixels);
        }

        brush.Color = _theme.CardEdge;
        dc.FillRoundedRectangle(Toolbar.Rounded(Toolbar.Inset(card, -1), D(Corner) + 1), brush);
        FillAcrylic(dc, acrylic, card, D(Corner));

        var swatch = new RectangleF(card.X + MathF.Round(D(CardPadding)), card.Y + MathF.Round((cardHeight - D(SwatchSize)) / 2), MathF.Round(D(SwatchSize)), MathF.Round(D(SwatchSize)));
        brush.Color = new Color4(r / 255f, g / 255f, b / 255f, 1);
        dc.FillRoundedRectangle(Toolbar.Rounded(swatch, D(ControlCorner)), brush);
        brush.Color = _theme.SwatchStroke;
        dc.DrawRoundedRectangle(Toolbar.Rounded(Toolbar.Inset(swatch, 0.5f), D(ControlCorner) - 0.5f), brush, 1);

        float textLeft = swatch.Right + MathF.Round(D(CardPadding));
        brush.Color = _theme.Foreground;
        dc.DrawText(code, valueFormat, new Rect(textLeft, card.Y + MathF.Round(D(ValueBaseline)) - valueBaseline, valueWidth + 4, D(24)), brush, DrawTextOptions.None, MeasuringMode.Natural);
        dc.DrawText(name, nameFormat, new Rect(textLeft, card.Y + MathF.Round(D(NameBaseline)) - nameBaseline, nameWidth + 4, D(20)), brush, DrawTextOptions.None, MeasuringMode.Natural);

        dc.EndDraw();
        dc.Target = null;
    }

    public void DrawCard(ID2D1DeviceContext dc, double sdrWhiteScale, bool hdr)
    {
        if (_cardLayer is not null)
            SdrLayer.Draw(dc, _cardLayer, new Vector2(_cardLayerBounds.Left, _cardLayerBounds.Top), sdrWhiteScale, hdr);
    }

    /// <summary>The pixels around the pointer, already magnified, ready to fill a loupe of <paramref name="size"/> pixels.</summary>
    private ID2D1Bitmap1 ZoomedPixels(ID2D1DeviceContext dc, int x, int y, int size)
    {
        float zoom = Magnification;
        int half = size / 2;
        int span = (int)MathF.Ceiling(size / zoom) + 3, first = -(span / 2);
        PixelRect source = PixelRect.FromSize(x + first, y + first, span, span);
        PixelRect available = source.Intersect(_images.Select(i => i.Bounds).Aggregate((a, c) => a.Union(c)));
        byte[] sourcePixels = available.IsEmpty ? [] : SnipComposer.Compose(_images, available);

        var output = new byte[size * size * 4];
        for (int oy = 0; oy < size; oy++)
        {
            // The pointer's pixel is centred in the loupe.
            int sy = y + (int)MathF.Floor((oy - half) / zoom + 0.5f);
            for (int ox = 0; ox < size; ox++)
            {
                int sx = x + (int)MathF.Floor((ox - half) / zoom + 0.5f);
                int o = (oy * size + ox) * 4;
                if (!available.Contains(sx, sy))
                {
                    output[o + 3] = 255;
                    continue;
                }

                int i = ((sy - available.Top) * available.Width + sx - available.Left) * 4;
                output[o] = sourcePixels[i];
                output[o + 1] = sourcePixels[i + 1];
                output[o + 2] = sourcePixels[i + 2];
                output[o + 3] = 255;
            }
        }

        return Toolbar.CreateBitmap(dc, PixelRect.FromSize(0, 0, size, size), output);
    }

    private void DrawMenu(ID2D1DeviceContext dc, ToolbarPart hover, ToolbarPart pressed, Func<Color4, ID2D1SolidColorBrush> paint)
    {
        RectangleF menu = Menu;
        float corner = D(Corner);
        dc.FillRoundedRectangle(Toolbar.Rounded(Toolbar.Inset(menu, -1), corner + 1), paint(_theme.CardEdge));
        if (!_menuAcrylic.TryGetValue(Format, out ID2D1Bitmap1? acrylic))
        {
            PixelRect area = Toolbar.ToPixels(menu);
            acrylic = Toolbar.CreateBitmap(dc, area, Acrylic.Render(_captures, area, 0, _theme.FlyoutAcrylicTint, _theme.FlyoutAcrylicOpacity, _scale,
                Toolbar.ToPixels(Bounds), null));
            _menuAcrylic[Format] = acrylic;
        }

        FillAcrylic(dc, acrylic, menu, corner);
        IDWriteTextFormat label = _fonts.Label(D(14)), template = _fonts.Label(D(12));
        for (int i = 0; i < 3; i++)
        {
            ToolbarPart part = ToolbarPart.FormatHex + i;
            var format = (ColorFormat)i;
            RectangleF item = MenuItemBounds(i);
            if (format == Format || hover == part || pressed == part)
                dc.FillRoundedRectangle(Toolbar.Rounded(item, D(ControlCorner)), paint(pressed == part ? _theme.PressedFill : _theme.HoverFill));
            if (format == Format)
            {
                float barHeight = MathF.Round(D(16)), barWidth = MathF.Round(D(3));
                var bar = new RectangleF(MathF.Round(menu.X + D(MenuAccentLeft)), MathF.Round(item.Y + (item.Height - barHeight) / 2), barWidth, barHeight);
                dc.FillRoundedRectangle(Toolbar.Rounded(bar, barWidth / 2), paint(_theme.Accent));
            }

            float labelLeft = MathF.Round(menu.X + D(MenuLabelLeft)) - 1;
            dc.DrawText(ColorText.Label(format), label, new Rect(labelLeft, item.Y - 1, item.Right - labelLeft, item.Height), paint(_theme.Foreground),
                DrawTextOptions.None, MeasuringMode.Natural);
            (float width, _) = _fonts.Measure(Templates[i], template);
            float templateLeft = menu.Right - D(MenuTemplateRight) - width;
            dc.DrawText(Templates[i], template, new Rect(templateLeft, item.Y - 2, width + 2, item.Height), paint(_theme.SecondaryForeground),
                DrawTextOptions.None, MeasuringMode.Natural);
        }
    }

    /// <summary>Where the menu opens for the given selection: over the format button, the selected row centred on it, kept on screen.</summary>
    private RectangleF MenuFor(ColorFormat format)
    {
        float height = MathF.Round(D(MenuPadding * 2 + MenuItemPitch * 3));
        float centre = Bounds.Y + Bounds.Height / 2;
        float top = MathF.Round(centre - D(MenuItemTop) - D(MenuItemPitch - 4) / 2 - D(MenuItemPitch) * (int)format);
        return new RectangleF(Bounds.X + MathF.Round(D(FormatLeft)) + 2, Math.Max(top, _monitorTop + 1), MathF.Round(D(MenuWidth)), height);
    }

    private static void FillAcrylic(ID2D1DeviceContext dc, ID2D1Bitmap1 acrylic, RectangleF bounds, float corner)
    {
        using ID2D1BitmapBrush1 fill = dc.CreateBitmapBrush(acrylic);
        fill.Transform = Matrix3x2.CreateTranslation(bounds.X, bounds.Y);
        fill.InterpolationMode = BitmapInterpolationMode.NearestNeighbor;
        dc.FillRoundedRectangle(Toolbar.Rounded(bounds, corner), fill);
    }

    private void DrawGlyph(ID2D1DeviceContext dc, string glyph, RectangleF box, float size, ID2D1Brush brush)
        => dc.DrawText(glyph, _fonts.Icon(size), Toolbar.ToRect(box), brush, DrawTextOptions.None, MeasuringMode.Natural);

    private RectangleF ButtonBounds(float centerX)
        => Toolbar.Snap(new RectangleF(Bounds.X + D(centerX - ButtonWidth / 2), Bounds.Y + (Bounds.Height - D(ButtonHeight)) / 2, D(ButtonWidth), D(ButtonHeight)));

    private RectangleF FormatBounds()
        => Toolbar.Snap(new RectangleF(Bounds.X + D(FormatLeft), Bounds.Y + (Bounds.Height - D(ButtonHeight)) / 2, D(FormatRight - FormatLeft), D(ButtonHeight)));

    private RectangleF MenuItemBounds(int index)
    {
        RectangleF menu = Menu;
        return Toolbar.Snap(new RectangleF(menu.X + D(MenuItemInset), menu.Y + D(MenuItemTop + MenuItemPitch * index), menu.Width - D(MenuItemInset * 2), D(MenuItemPitch - 4)));
    }

    private RectangleF Centered(float centerX, float size) => new(centerX - size / 2, Bounds.Y + Bounds.Height / 2 - size / 2, size, size);

    private float D(float dip) => dip * _scale;

    private static ID2D1Bitmap1 CreateLayer(ID2D1DeviceContext dc, int width, int height)
        => dc.CreateBitmap(new SizeI(width, height), IntPtr.Zero, 0,
            new BitmapProperties1(new PixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96, BitmapOptions.Target));

    public void Dispose()
    {
        _toolbarLayer.Dispose();
        _toolbarAcrylic.Dispose();
        foreach (ID2D1Bitmap1 bitmap in _menuAcrylic.Values)
            bitmap.Dispose();
        _cardLayer?.Dispose();
    }
}
