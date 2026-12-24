using SnipHdr.Core;

namespace SnipHdr.Core.Tests;

public class FramePairingTests
{
    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    [Fact]
    public void FramesOfTheSameScreenUpdateAreAPair()
    {
        var pairing = new FramePairing();
        Assert.Equal(FramePairState.Waiting, pairing.State(Ms(0)));
        pairing.Add(0, Ms(1000), Ms(5));
        Assert.Equal(FramePairState.Waiting, pairing.State(Ms(6)));
        pairing.Add(1, Ms(1000), Ms(7));
        Assert.Equal(FramePairState.SameMoment, pairing.State(Ms(7)));
        Assert.Equal(TimeSpan.Zero, pairing.Apart);
    }

    [Fact]
    public void OnAMovingScreenItWaitsForAMatchingPair()
    {
        // What SnipHDR 0.0.6 did wrong: the first frame of each session is one screen update apart (measured: #26 and
        // #27), so a moving character is in two places. The next update gives both sessions the same picture.
        var pairing = new FramePairing();
        pairing.Add(0, Ms(1000.0), Ms(5));
        pairing.Add(1, Ms(1016.7), Ms(22));
        Assert.Equal(FramePairState.Waiting, pairing.State(Ms(22)));
        Assert.Equal(16.7, pairing.Apart!.Value.TotalMilliseconds, 3);
        pairing.Add(0, Ms(1016.7), Ms(23));
        Assert.Equal(FramePairState.SameMoment, pairing.State(Ms(23)));
    }

    [Fact]
    public void OnAStillScreenTheFramesShowTheSamePictureWhateverTheirStamps()
    {
        // Each session gets one frame when it starts and no more: nothing changes on screen.
        var pairing = new FramePairing();
        pairing.Add(0, Ms(1000.0), Ms(5));
        pairing.Add(1, Ms(1016.7), Ms(22));
        Assert.Equal(FramePairState.Waiting, pairing.State(Ms(22) + FramePairing.Still - Ms(1)));
        Assert.Equal(FramePairState.SameMoment, pairing.State(Ms(22) + FramePairing.Still));
        Assert.Equal(FramePairing.Still, pairing.NextCheck(Ms(22)));
    }

    [Fact]
    public void ItGivesUpWhenNoPairTurnsUp()
    {
        // One session keeps getting every other update: never the same one.
        var pairing = new FramePairing();
        TimeSpan now = Ms(0);
        for (int i = 0; pairing.State(now) == FramePairState.Waiting; i++)
        {
            Assert.True(i < 1000);
            now = Ms(i * 16.7);
            pairing.Add(i % 2, now, now);
        }

        Assert.Equal(FramePairState.DifferentMoments, pairing.State(now));
        Assert.InRange(now, FramePairing.GiveUp, FramePairing.GiveUp + Ms(40));
    }

    [Fact]
    public void ASessionThatNeverDeliversIsNotAPair()
    {
        var pairing = new FramePairing();
        pairing.Add(0, Ms(1000), Ms(5));
        Assert.Equal(FramePairState.Waiting, pairing.State(Ms(5000)));
        Assert.False(pairing.HasBoth);
        Assert.Null(pairing.Apart);
        Assert.True(pairing.NextCheck(Ms(5000)) > TimeSpan.Zero);
    }
}
