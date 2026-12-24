using System;
using HawCore;

namespace Hikaria.ItemMarker.Framework;

/// <summary>What one frame of the session-mark drain may do. <see cref="None"/> is the frame that touches nothing.</summary>
[Flags]
public enum SessionMarkFrameWork
{
    /// <summary>Nothing at all: no session read, no publish, no roster, no datagram.</summary>
    None = 0,

    /// <summary>One native session read is allowed on this frame (never more than one).</summary>
    ProbeScope = 1,

    /// <summary>The current random value may be offered to the lobby (the ledger decides whether a write happens).</summary>
    Publish = 2,

    /// <summary>The published capabilities of the session may be read (fixed rhythm, never per frame).</summary>
    RefreshRoster = 4,

    /// <summary>Datagrams may be drained, within the read count and the empty-poll quota.</summary>
    Poll = 8,
}

/// <summary>
/// ItemMarker's view of the per-frame budget now owned by HawCore (<see cref="HawShareGate"/>). Outside a level (or
/// while a checkpoint rollback is under way) the answer is <see cref="SessionMarkFrameWork.None"/> and the drain returns
/// without a single native call; inside a level the remaining work is put on the same fixed rhythms and the same
/// empty-poll quota as before. The gate only answers which operations this frame is allowed to run.
/// </summary>
public sealed class SessionMarkFrameGate
{
    /// <summary>Rhythm of the session read, the capability publish and the roster rebuild, in seconds.</summary>
    public const float MaintenanceIntervalSeconds = HawShareGate.MaintenanceIntervalSeconds;

    /// <summary>Full-rhythm polls that may come back empty before the channel is read on the slow rhythm instead.</summary>
    public const int EmptyPollBurst = HawShareGate.EmptyPollBurst;

    /// <summary>Rhythm the channel is read on while it is idle - the explicit empty-poll quota, in seconds.</summary>
    public const float IdlePollIntervalSeconds = HawShareGate.IdlePollIntervalSeconds;

    private readonly HawShareGate _gate;

    public SessionMarkFrameGate()
        : this(new SessionMarkTransportBudget(), MaintenanceIntervalSeconds)
    {
    }

    public SessionMarkFrameGate(SessionMarkTransportBudget probe, float maintenanceIntervalSeconds)
    {
        _gate = new HawShareGate((probe ?? new SessionMarkTransportBudget()).Core, maintenanceIntervalSeconds);
    }

    /// <summary>Native session reads this gate allowed (one per maintenance rhythm, plus any a command forced).</summary>
    public int ScopeProbes => _gate.ScopeProbes;

    /// <summary>Frames the gate refused to probe, i.e. frames answered from managed state alone.</summary>
    public int SuppressedProbeFrames => _gate.SuppressedProbeFrames;

    /// <summary>Frames whose decision was <see cref="SessionMarkFrameWork.None"/>: no native call of any kind.</summary>
    public int FramesWithoutWork => _gate.FramesWithoutWork;

    /// <summary>Frames a session read was allowed on.</summary>
    public int ProbeFrames => _gate.ProbeFrames;

    /// <summary>Frames the capability was offered / the roster rebuilt on.</summary>
    public int MaintenanceFrames => _gate.MaintenanceFrames;

    /// <summary>Frames the P2P channel was read on.</summary>
    public int PollFrames => _gate.PollFrames;

    /// <summary>Frames an idle-channel poll was refused by the empty-poll quota.</summary>
    public int QuotaSuppressedFrames => _gate.QuotaSuppressedFrames;

    /// <summary>Consecutive polls that came back without a complete scan.</summary>
    public int ConsecutiveEmptyPolls => _gate.ConsecutiveEmptyPolls;

    /// <summary>Times the burst was spent and the slow idle rhythm took over.</summary>
    public int Backoffs => _gate.Backoffs;

    /// <summary>Times a scan arriving (or a roster change) restored the full rhythm.</summary>
    public int Recoveries => _gate.Recoveries;

    /// <summary>True while the channel is read on the slow idle rhythm.</summary>
    public bool IsBackedOff => _gate.IsBackedOff;

    /// <summary>The decision for one frame, in ItemMarker's phase terms: only <see cref="SessionMarkPhase.InLevel"/> is active.</summary>
    public SessionMarkFrameWork Decide(
        float now,
        SessionMarkPhase phase,
        bool recallInProgress,
        bool inSession,
        bool publishPending,
        int installedPeers,
        int rosterEpoch)
        => (SessionMarkFrameWork)(int)_gate.Decide(
            now,
            phase == SessionMarkPhase.InLevel,
            recallInProgress,
            inSession,
            publishPending,
            installedPeers,
            rosterEpoch);

    /// <summary>Records the answer of a session read the gate allowed on this frame.</summary>
    public void NoteProbe(float now, bool inSession) => _gate.NoteProbe(now, inSession);

    /// <summary>Records a session read a command (or the level-exit transition) forced between two rhythm frames.</summary>
    public void NoteForcedProbe(float now, bool inSession) => _gate.NoteForcedProbe(now, inSession);

    /// <summary>Records what one allowed poll produced.</summary>
    public void NotePoll(float now, bool arrived) => _gate.NotePoll(now, arrived);
}
