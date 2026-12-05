using Vortice.DirectWrite;
using Windows.Management.Deployment;

namespace SnipHdr.App.Overlay;

/// <summary>
/// Fonts for the toolbar: Snipping Tool's own icon font, read from its installed package so the
/// icons are the real ones, and Segoe UI Variable for labels.
/// </summary>
internal sealed class UiFonts : IDisposable
{
    private const string SnippingToolFamily = "Microsoft.ScreenSketch_8wekyb3d8bbwe";
    private const string IconFamily = "Snip and Sketch Fluent Icons";
    private const string FallbackIconFamily = "Segoe Fluent Icons";

    private readonly IDWriteFactory5 _factory;
    private readonly IDWriteFontCollection1? _iconCollection;
    private readonly Dictionary<float, IDWriteTextFormat> _icons = [];
    private readonly Dictionary<float, IDWriteTextFormat> _labels = [];
    private readonly Dictionary<(float, FontWeight), IDWriteTextFormat> _texts = [];

    public UiFonts()
    {
        _factory = DWrite.DWriteCreateFactory<IDWriteFactory5>(Vortice.DirectWrite.FactoryType.Shared);
        string? fontPath = FindSnippingToolIconFont();
        if (fontPath is not null)
        {
            using IDWriteFontFile file = _factory.CreateFontFileReference(fontPath);
            using IDWriteFontSetBuilder1 builder = _factory.CreateFontSetBuilder();
            builder.AddFontFile(file);
            using IDWriteFontSet set = builder.CreateFontSet();
            _iconCollection = _factory.CreateFontCollectionFromFontSet(set);
        }
    }

    /// <summary>True when Snipping Tool's icon font was found; otherwise icons fall back to Segoe Fluent Icons.</summary>
    public bool HasSnippingToolIcons => _iconCollection is not null;

    /// <summary>A centred single-glyph format at <paramref name="size"/> physical pixels.</summary>
    public IDWriteTextFormat Icon(float size)
    {
        if (!_icons.TryGetValue(size, out IDWriteTextFormat? format))
        {
            format = _iconCollection is not null
                ? _factory.CreateTextFormat(IconFamily, _iconCollection, FontWeight.Normal, FontStyle.Normal, FontStretch.Normal, size, "en-us")
                : _factory.CreateTextFormat(FallbackIconFamily, null, FontWeight.Normal, FontStyle.Normal, FontStretch.Normal, size, "en-us");
            format.TextAlignment = TextAlignment.Center;
            format.ParagraphAlignment = ParagraphAlignment.Center;
            format.WordWrapping = WordWrapping.NoWrap;
            _icons[size] = format;
        }

        return format;
    }

    /// <summary>A left-aligned, vertically centred label format at <paramref name="size"/> physical pixels.</summary>
    public IDWriteTextFormat Label(float size)
    {
        if (!_labels.TryGetValue(size, out IDWriteTextFormat? format))
        {
            format = _factory.CreateTextFormat("Segoe UI Variable Text", null, FontWeight.Normal, FontStyle.Normal, FontStretch.Normal, size, "en-us");
            format.TextAlignment = TextAlignment.Leading;
            format.ParagraphAlignment = ParagraphAlignment.Center;
            format.WordWrapping = WordWrapping.NoWrap;
            _labels[size] = format;
        }

        return format;
    }

    /// <summary>A left-aligned, top-aligned text format, for text placed by its baseline.</summary>
    public IDWriteTextFormat Text(float size, FontWeight weight)
    {
        if (!_texts.TryGetValue((size, weight), out IDWriteTextFormat? format))
        {
            format = _factory.CreateTextFormat("Segoe UI Variable Text", null, weight, FontStyle.Normal, FontStretch.Normal, size, "en-us");
            format.TextAlignment = TextAlignment.Leading;
            format.ParagraphAlignment = ParagraphAlignment.Near;
            format.WordWrapping = WordWrapping.NoWrap;
            _texts[(size, weight)] = format;
        }

        return format;
    }

    /// <summary>Width of <paramref name="text"/> and the distance from the layout's top to its baseline, in pixels.</summary>
    public (float Width, float Baseline) Measure(string text, IDWriteTextFormat format)
    {
        using IDWriteTextLayout layout = _factory.CreateTextLayout(text, format, 10000, 1000);
        var lines = new LineMetrics[4];
        layout.GetLineMetrics(lines, out uint count);
        return (layout.Metrics.WidthIncludingTrailingWhitespace, count > 0 ? lines[0].Baseline : format.FontSize);
    }

    private static string? FindSnippingToolIconFont()
    {
        try
        {
            foreach (var package in new PackageManager().FindPackagesForUser(string.Empty, SnippingToolFamily))
            {
                string path = Path.Combine(package.InstalledLocation.Path, "Assets", "SnSkFluent.ttf");
                if (File.Exists(path))
                    return path;
            }
        }
        catch
        {
            // Package lookup can fail in unusual setups; the fallback font still has most glyphs.
        }

        return null;
    }

    public void Dispose()
    {
        foreach (IDWriteTextFormat format in _icons.Values.Concat(_labels.Values).Concat(_texts.Values))
            format.Dispose();
        _iconCollection?.Dispose();
        _factory.Dispose();
    }
}
