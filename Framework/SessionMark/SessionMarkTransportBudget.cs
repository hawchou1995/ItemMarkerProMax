using HawCore;

namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// ItemMarker's view of the per-frame transport budget now owned by HawCore (<see cref="HawProbeBudget"/>): bounds the
/// native session read to one probe per interval and caches the answer, so the drain costs no Steam call at all while
/// this machine is in no session; carries the counters the regression compares against the pre-fix per-frame cost.
/// </summary>
public sealed class SessionMarkTransportBudget
{
    /// <summary>Longest a frame may wait before the session is re-read. A peer that just joined is addressed within it.</summary>
    public const float ScopeProbeIntervalSeconds = HawProbeBudget.ScopeProbeIntervalSeconds;

    private readonly HawProbeBudget _budget;

    public SessionMarkTransportBudget(float scopeProbeIntervalSeconds = ScopeProbeIntervalSeconds)
    {
        _budget = new HawProbeBudget(scopeProbeIntervalSeconds);
    }

    internal HawProbeBudget Core => _budget;

    /// <summary>Whether the last probe found a live Steam session for this machine.</summary>
    public bool InSession => _budget.InSession;

    /// <summary>Native session reads this budget allowed (one per <see cref="ScopeProbeIntervalSeconds"/> at most).</summary>
    public int ScopeProbes => _budget.ScopeProbes;

    /// <summary>Frames the drain spent on nothing but this decision.</summary>
    public int SuppressedFrames => _budget.SuppressedFrames;

    /// <summary>Times a probed frame found a session.</summary>
    public int SessionEntries => _budget.SessionEntries;

    /// <summary>Times a probed frame found none.</summary>
    public int SessionExits => _budget.SessionExits;

    /// <summary>Whether this frame may spend a native session read.</summary>
    public bool ShouldProbeScope(float now) => _budget.ShouldProbeScope(now);

    /// <summary>Records the answer of a probe that <see cref="ShouldProbeScope"/> allowed.</summary>
    public void RecordScope(bool inSession) => _budget.RecordScope(inSession);

    /// <summary>Records a probe that a command (or the level-exit transition) forced between two interval frames.</summary>
    public void RecordForcedProbe(float now, bool inSession) => _budget.RecordForcedProbe(now, inSession);
}
