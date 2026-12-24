namespace SnipHdr.Core;

/// <summary>
/// Decides when two captures of the same screen (the HDR frame and Windows' own 8-bit rendering) show the same moment.
/// </summary>
/// <remarks>
/// They come from two capture sessions, and the first frame of each can be one or more screen updates apart. For a game
/// character that is enough to blink or move, and a picture mixed from two moments shows both: ghosting. Windows stamps
/// every frame with the time it composed the screen, so frames with the same stamp are the same picture (measured:
/// 475 of 475 pairs, on a window that showed a new number every frame).
///
/// A session only gets a frame when something on screen changed. So when no new frame arrives for a while, nothing is
/// moving, and the latest frame of each session shows the same picture whatever its stamp.
/// </remarks>
public sealed class FramePairing
{
    /// <summary>Nothing moved for this long: both sessions are up to date. Two frames of one update arrive within 2 ms.</summary>
    public static readonly TimeSpan Still = TimeSpan.FromMilliseconds(50);

    /// <summary>How long to look for a matching pair on a moving screen before settling for the latest frames.</summary>
    public static readonly TimeSpan GiveUp = TimeSpan.FromMilliseconds(400);

    private readonly TimeSpan?[] _stamp = new TimeSpan?[2];
    private TimeSpan _bothSince, _lastArrival;

    /// <summary>Notes a new frame from one of the two sessions (0 or 1), replacing that session's previous one.</summary>
    /// <param name="stamp">When Windows composed the frame.</param>
    /// <param name="now">When it arrived, on any steady clock.</param>
    public void Add(int session, TimeSpan stamp, TimeSpan now)
    {
        bool had = HasBoth;
        _stamp[session] = stamp;
        _lastArrival = now;
        if (!had && HasBoth)
            _bothSince = now;
    }

    public bool HasBoth => _stamp[0] is not null && _stamp[1] is not null;

    /// <summary>How far apart the two latest frames were composed; null until both sessions have delivered one.</summary>
    public TimeSpan? Apart => _stamp[0] is { } a && _stamp[1] is { } b ? (a - b).Duration() : null;

    /// <summary>What to do at <paramref name="now"/> with the latest frame of each session.</summary>
    public FramePairState State(TimeSpan now)
        => Apart is not { } apart ? FramePairState.Waiting
            : apart == TimeSpan.Zero || now - _lastArrival >= Still ? FramePairState.SameMoment
            : now - _bothSince >= GiveUp ? FramePairState.DifferentMoments
            : FramePairState.Waiting;

    /// <summary>How long after <paramref name="now"/> the state can change without another frame arriving.</summary>
    public TimeSpan NextCheck(TimeSpan now)
    {
        if (!HasBoth)
            return Still;
        TimeSpan still = _lastArrival + Still - now, giveUp = _bothSince + GiveUp - now;
        TimeSpan next = still < giveUp ? still : giveUp;
        return next > TimeSpan.Zero ? next : TimeSpan.Zero;
    }
}

public enum FramePairState
{
    /// <summary>Keep going: a session hasn't delivered yet, or the latest frames are from different screen updates.</summary>
    Waiting,

    /// <summary>The latest frames show the same picture.</summary>
    SameMoment,

    /// <summary>No matching pair turned up in time: the latest frames may show different pictures.</summary>
    DifferentMoments,
}
