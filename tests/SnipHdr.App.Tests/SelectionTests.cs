using System.Numerics;
using System.Runtime.InteropServices;
using SnipHdr.App.Overlay;
using SnipHdr.Core;

namespace SnipHdr.App.Tests;

/// <summary>
/// Needs a graphics card. The overlay's windows stay hidden and get mouse messages directly; the real pointer isn't
/// moved. That is what a quick drag looks like to the overlay: when it handles a message, the pointer is elsewhere.
/// SnipHDR 0.0.6 and earlier used the pointer's position at that later time, so selections could start and end late.
/// </summary>
[Collection(TestOverlay.OneAtATime)]
public class SelectionTests
{
    private const uint MouseMove = 0x200, ButtonDown = 0x201, ButtonUp = 0x202;

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1280, -200)] // a monitor to the left of and above the main one
    public void ARectangleRunsFromWhereTheButtonWentDownToWhereItCameUp(int left, int top)
    {
        SnipOutcome? outcome = Use(SnipMode.Rectangle, left, top, (_, send) =>
        {
            send(ButtonDown, 101, 203);
            send(MouseMove, 300, 300);
            send(ButtonUp, 507, 409);
        });

        Assert.Equal(SnipOutcomeKind.Snipped, outcome?.Kind);
        Assert.Equal(new PixelRect(left + 101, top + 203, left + 507, top + 409), outcome!.Area);
    }

    [Fact]
    public void ARectangleCanEndOnTheMonitorToTheLeft()
    {
        // While dragging, the first monitor's window gets every message; points left of it or above it are negative.
        TestOverlay.OnUiThread(() =>
        {
            using var session = new SnipSession([TestOverlay.Screen(false), TestOverlay.Screen(false, -TestOverlay.Width)], [], SnipMode.Rectangle);
            Send(session.Handles[0], ButtonDown, 200, 500);
            Send(session.Handles[0], ButtonUp, -300, 250);

            Assert.Equal(new PixelRect(-300, 250, 200, 500), session.Outcome?.Area);
        });
    }

    [Fact]
    public void AFreeformLineGoesThroughEveryPointTheMouseReported()
    {
        SnipOutcome? outcome = Use(SnipMode.Freeform, 0, 0, (_, send) =>
        {
            send(ButtonDown, 100, 200);
            send(MouseMove, 500, 400);
            send(MouseMove, 200, 500);
            send(ButtonUp, 200, 500);
        });

        Assert.Equal([new Vector2(100, 200), new Vector2(500, 400), new Vector2(200, 500)], outcome?.Outline);
    }

    [Fact]
    public void AToolbarButtonIsPressedWhereTheClickWas()
    {
        // Close is the toolbar's last button. Clicks beside the toolbar are empty selections and do nothing.
        SnipOutcome? outcome = Use(SnipMode.Rectangle, 0, 0, (session, send) =>
        {
            for (int x = TestOverlay.Width - 1; x > TestOverlay.Width / 2 && session.Outcome is null; x -= 8)
            {
                send(ButtonDown, x, 45);
                send(ButtonUp, x, 45);
            }
        });

        Assert.Equal(SnipOutcomeKind.Cancelled, outcome?.Kind);
    }

    private static SnipOutcome? Use(SnipMode mode, int left, int top, Action<SnipSession, Action<uint, int, int>> mouse)
    {
        SnipOutcome? outcome = null;
        TestOverlay.OnUiThread(() =>
        {
            using var session = new SnipSession([TestOverlay.Screen(false, left, top)], [], mode);
            mouse(session, (message, x, y) => Send(session.Handles[0], message, x, y));
            outcome = session.Outcome;
        });
        return outcome;
    }

    /// <summary>A mouse message as Windows sends it: the point is relative to the window.</summary>
    private static void Send(IntPtr window, uint message, int x, int y)
        => SendMessage(window, message, message == ButtonUp ? 0 : 1, (y << 16) | (x & 0xFFFF));

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
