using Microsoft.Win32;
using Vortice.Mathematics;
using Windows.UI.ViewManagement;

namespace SnipHdr.App.Overlay;

/// <summary>
/// Colours of Windows' snip toolbar, measured from Snipping Tool 11.2608 in light theme
/// and dark theme.
/// Every colour is sRGB and blended the way SDR blends; the toolbar layer is converted for HDR afterwards.
/// </summary>
internal sealed class ToolbarTheme
{
    private ToolbarTheme(bool light, Color4 accent)
    {
        IsLight = light;
        Accent = accent;
    }

    public bool IsLight { get; }

    /// <summary>Selection marks: the underline under Snip and the bar beside the chosen shape.</summary>
    public Color4 Accent { get; }

    // Acrylic: out = opacity * tint + (1 - opacity) * blurred backdrop.
    public byte AcrylicTint => IsLight ? (byte)244 : (byte)39;
    public float ToolbarAcrylicOpacity => IsLight ? 0.857f : 0.86f;
    public byte FlyoutAcrylicTint => IsLight ? (byte)246 : (byte)46;
    public float FlyoutAcrylicOpacity => IsLight ? 0.874f : 0.9f;

    public Color4 Foreground => IsLight ? new(0, 0, 0, 0.894f) : new(1, 1, 1, 1);
    // Drawn one pixel outside the surface, as Windows does.
    // Alphas are for HDR, where the layer blends over the screen in linear light.
    public Color4 SurfaceBorder => IsLight ? new(0, 0, 0, 0.38f) : new(1, 1, 1, 0.065f);
    public Color4 GroupFill => IsLight ? new(0, 0, 0, 0.02f) : new(0, 0, 0, 0.2f);
    public Color4 GroupBorder => IsLight ? new(0, 0, 0, 0.065f) : new(1, 1, 1, 0.03f);
    public Color4 SelectedFill => IsLight ? new(1, 1, 1, 0.55f) : new(1, 1, 1, 0.075f);
    public Color4 SelectedBorder => IsLight ? new(0, 0, 0, 0.16f) : new(1, 1, 1, 0.1f);
    public Color4 HoverFill => IsLight ? new(0, 0, 0, 0.037f) : new(1, 1, 1, 0.06f);
    public Color4 PressedFill => IsLight ? new(0, 0, 0, 0.024f) : new(1, 1, 1, 0.04f);
    public Color4 Separator => IsLight ? new(0, 0, 0, 0.08f) : new(1, 1, 1, 0.05f);

    // Colour picker (dark measured from Snipping Tool 11.2608; light follows WinUI's light resources, not yet measured).
    public Color4 SecondaryForeground => IsLight ? new(0, 0, 0, 0.62f) : new(1, 1, 1, 0.786f);
    public byte PickerAcrylicTint => IsLight ? (byte)243 : (byte)36;
    public float PickerAcrylicOpacity => IsLight ? 0.86f : 0.86f;
    public Color4 PickerSeparator => IsLight ? new(0, 0, 0, 0.08f) : new(1, 1, 1, 0.077f);
    /// <summary>The darker line just outside the colour card and the loupe (alpha for HDR's linear blending).</summary>
    public Color4 CardEdge => IsLight ? new(0, 0, 0, 0.12f) : new(0, 0, 0, 0.33f);
    public Color4 SwatchStroke => IsLight ? new(0, 0, 0, 0.06f) : new(1, 1, 1, 0.06f);

    public static ToolbarTheme Current()
    {
        bool light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is not 0;
        Color4 accent;
        try
        {
            // WinUI's accent fill: one step darker than the accent in light theme, two lighter in dark.
            Windows.UI.Color c = new UISettings().GetColorValue(light ? UIColorType.AccentDark1 : UIColorType.AccentLight2);
            accent = new Color4(c.R / 255f, c.G / 255f, c.B / 255f, 1);
        }
        catch
        {
            accent = light ? new Color4(0 / 255f, 95 / 255f, 184 / 255f, 1) : new Color4(153 / 255f, 235 / 255f, 255 / 255f, 1);
        }

        return new ToolbarTheme(light, accent);
    }
}
