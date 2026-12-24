using SnipHdr.App.Overlay;
using SnipHdr.Core;

namespace SnipHdr.App.Tests;

/// <summary>Needs a graphics card. The overlay's windows stay hidden and it draws offscreen.</summary>
[Collection(TestOverlay.OneAtATime)]
public class OverlayMemoryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheOverlayReleasesItsGraphicsMemory(bool hdr)
    {
        // SnipHDR 0.0.6 and earlier kept a reference to one drawing effect on HDR displays. That kept the overlay's whole
        // graphics device alive: 25 threads and about 240 MB for every snip on a 4K display, until SnipHDR was closed.
        int leaked = -1;
        TestOverlay.OnUiThread(() =>
        {
            var session = new SnipSession([TestOverlay.Screen(hdr)], [], SnipMode.Rectangle);
            try
            {
                session.RenderPreview(SnipMode.Rectangle, true);                                          // toolbar and its menu
                session.RenderPreview(SnipMode.Rectangle, false, picker: new(640, 360), formatMenu: true); // colour picker
                session.RenderPreview(SnipMode.Rectangle, false, drag: [new(100, 100), new(500, 400)]);    // a selection
                session.RenderPreview(SnipMode.Freeform, false, drag: [new(100, 100), new(500, 400), new(200, 500)]);
            }
            finally
            {
                session.Dispose();
            }

            leaked = session.LeakedReferences;
        });

        Assert.Equal(0, leaked);
    }
}
