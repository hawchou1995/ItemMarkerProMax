namespace Hikaria.ItemMarker.Framework;

/// <summary>What the runtime should do with one deferred command on this frame.</summary>
public enum SessionMarkDeferredOutcome
{
    /// <summary>Nothing to run yet (empty queue, or the head entry is still waiting for the same level's index).</summary>
    Waiting = 0,

    /// <summary>The level index is ready: run the command now, once, in the zone and dimension it was issued in.</summary>
    Execute = 1,

    /// <summary>The bounded wait ran out before the index became ready; the command is dropped, never half-scanned.</summary>
    Expired = 2,

    /// <summary>The backfill finished but a native source was missing or errored; the command is dropped with a clear reason.</summary>
    Unavailable = 3,

    /// <summary>The entry belongs to a level/run that is no longer current; it is dropped and never reaches the new level.</summary>
    Stale = 4,
}

/// <summary>
/// One command waiting for its level's index. It carries only managed values - never a course node, a zone component, a
/// marker or a scanned entry - so a delayed command can not hold anything of a scene that is being torn down or replay an
/// older scan: the scan is rebuilt at execution time against the live level, in the placement captured here.
/// </summary>
public readonly struct SessionMarkDeferredCommand
{
    internal SessionMarkDeferredCommand(in SessionMarkPlan plan, int zoneId, int dimension, bool crossZone, int context, int ticket, float enqueuedAt)
    {
        Plan = plan;
        ZoneId = zoneId;
        Dimension = dimension;
        CrossZone = crossZone;
        Context = context;
        Ticket = ticket;
        EnqueuedAt = enqueuedAt;
    }

    public SessionMarkPlan Plan { get; }

    /// <summary>Id of the zone the command answered for when it was issued (the origin zone, or the explicit one).</summary>
    public int ZoneId { get; }

    /// <summary>Dimension captured when the command was issued; player movement in the wait never changes it.</summary>
    public int Dimension { get; }

    /// <summary>Whether an explicit other-zone query was issued from another zone.</summary>
    public bool CrossZone { get; }

    /// <summary>Level/run epoch the command belongs to; an entry of an older epoch is stale and dropped.</summary>
    public int Context { get; }

    /// <summary>Runtime-side ticket used to find the output sink of this entry.</summary>
    public int Ticket { get; }

    public float EnqueuedAt { get; }
}

/// <summary>
/// Bounded local queue of NB commands issued while the current level's event-maintained index is not ready yet. A command
/// never runs a partial scan (no half-filled result is ever presented as complete), waits a bounded time for the same
/// level to settle ready, is merged when it repeats, and is cleared by every event that ends its level or run.
/// Pure managed: the regression suite drives it directly without a game.
/// </summary>
public sealed class SessionMarkCommandQueue
{
    /// <summary>Hard cap on waiting commands, so repeated presses can never grow the queue without bound.</summary>
    public const int MaxCommands = 4;

    /// <summary>How long one command may wait for its level's index before it is dropped with a clear answer.</summary>
    public const float MaxWaitSeconds = 15f;

    private readonly List<SessionMarkDeferredCommand> _entries = new();
    private int _nextTicket;

    public int Count => _entries.Count;

    /// <summary>
    /// Queues one command unless an identical one (same plan, zone, dimension and level epoch) is already waiting, in
    /// which case the existing entry is kept and answered as merged. Returns false only when the bounded queue is full.
    /// </summary>
    public bool TryEnqueue(
        in SessionMarkPlan plan,
        int zoneId,
        int dimension,
        bool crossZone,
        int context,
        float now,
        out int ticket,
        out bool merged)
    {
        ticket = 0;
        merged = false;
        for (int index = 0; index < _entries.Count; index++)
        {
            SessionMarkDeferredCommand existing = _entries[index];
            if (existing.Context != context || existing.ZoneId != zoneId || existing.Dimension != dimension
                || existing.CrossZone != crossZone || !SameCommand(existing.Plan, plan))
                continue;

            ticket = existing.Ticket;
            merged = true;
            return true;
        }

        if (_entries.Count >= MaxCommands)
            return false;

        ticket = ++_nextTicket;
        _entries.Add(new SessionMarkDeferredCommand(plan, zoneId, dimension, crossZone, context, ticket, now));
        return true;
    }

    /// <summary>
    /// Answers what the head entry of this frame needs. Only a settled, ready index with no pending hosts may run a
    /// command - anything less would be a partial scan dressed as a complete one. A settled index that is not ready can
    /// never become ready without a new backfill, so the entry is dropped at once instead of waiting out the timeout;
    /// an entry that outlives <see cref="MaxWaitSeconds"/> is dropped as well, so a missing source can never hang forever.
    /// </summary>
    public SessionMarkDeferredOutcome Poll(
        float now,
        int context,
        bool settled,
        bool ready,
        int pendingHosts,
        out SessionMarkDeferredCommand command)
    {
        command = default;
        if (_entries.Count == 0)
            return SessionMarkDeferredOutcome.Waiting;

        SessionMarkDeferredCommand head = _entries[0];
        if (head.Context != context)
        {
            _entries.RemoveAt(0);
            command = head;
            return SessionMarkDeferredOutcome.Stale;
        }

        if (now - head.EnqueuedAt >= MaxWaitSeconds)
        {
            _entries.RemoveAt(0);
            command = head;
            return SessionMarkDeferredOutcome.Expired;
        }

        if (settled && !ready)
        {
            _entries.RemoveAt(0);
            command = head;
            return SessionMarkDeferredOutcome.Unavailable;
        }

        if (settled && ready && pendingHosts <= 0)
        {
            _entries.RemoveAt(0);
            command = head;
            return SessionMarkDeferredOutcome.Execute;
        }

        return SessionMarkDeferredOutcome.Waiting;
    }

    /// <summary>Drops every waiting command: -R, a rollback, a new run, a new level and closing sharing all call this.</summary>
    public void Clear() => _entries.Clear();

    private static bool SameCommand(in SessionMarkPlan left, in SessionMarkPlan right)
    {
        if (left.Reset != right.Reset || left.All != right.All || left.Unfiltered != right.Unfiltered
            || left.ExplicitZoneNumber != right.ExplicitZoneNumber
            || left.Resources != right.Resources || left.Consumables != right.Consumables
            || left.ItemFilters.Length != right.ItemFilters.Length)
            return false;

        for (int index = 0; index < left.ItemFilters.Length; index++)
        {
            if (!string.Equals(left.ItemFilters[index], right.ItemFilters[index], StringComparison.Ordinal))
                return false;
        }

        return true;
    }
}

/// <summary>
/// The local-only wording of a deferred command. Every terminal line is one line and names no item; the chat entry stays
/// silent exactly as every other chat answer does, so no waiting hint can ever reach a teammate.
/// </summary>
public static class SessionMarkCommandPolicy
{
    /// <summary>The command is waiting locally for this level's index; it was not executed and not sent.</summary>
    public static string QueuedLine(SessionMarkEntryPoint entryPoint)
        => entryPoint == SessionMarkEntryPoint.Terminal
            ? "NB: level index not ready; queued to run once in the zone it was issued from"
            : null;

    /// <summary>An identical command was already waiting; the duplicate press changes nothing.</summary>
    public static string MergedLine(SessionMarkEntryPoint entryPoint)
        => entryPoint == SessionMarkEntryPoint.Terminal
            ? "NB: level index not ready; that command is already queued and will run once"
            : null;

    /// <summary>The bounded queue was full; this press was not queued and nothing was marked.</summary>
    public static string QueueFullLine(SessionMarkEntryPoint entryPoint)
        => entryPoint == SessionMarkEntryPoint.Terminal
            ? "NB: level index not ready and too many commands are waiting; nothing was queued or marked"
            : null;

    /// <summary>The wait ran out before the index became ready; the command was dropped without a partial scan.</summary>
    public static string ExpiredLine(SessionMarkEntryPoint entryPoint)
        => entryPoint == SessionMarkEntryPoint.Terminal
            ? "NB: queued command was dropped; the level index did not become ready in time and nothing was marked"
            : null;

    /// <summary>The backfill settled but a required native source was missing or errored; the command was dropped.</summary>
    public static string UnavailableLine(SessionMarkEntryPoint entryPoint)
        => entryPoint == SessionMarkEntryPoint.Terminal
            ? "NB: queued command was dropped; the level index finished without a required source and nothing was marked"
            : null;

    /// <summary>The level or run changed while the command waited; the old command was dropped.</summary>
    public static string StaleLine(SessionMarkEntryPoint entryPoint)
        => entryPoint == SessionMarkEntryPoint.Terminal
            ? "NB: queued command was dropped; the level changed before the index was ready"
            : null;

    /// <summary>Chooses the one local line for a dropped deferred command; chat stays silent for every outcome.</summary>
    public static string DroppedLine(SessionMarkEntryPoint entryPoint, SessionMarkDeferredOutcome outcome)
    {
        switch (outcome)
        {
            case SessionMarkDeferredOutcome.Expired:
                return ExpiredLine(entryPoint);
            case SessionMarkDeferredOutcome.Unavailable:
                return UnavailableLine(entryPoint);
            case SessionMarkDeferredOutcome.Stale:
                return StaleLine(entryPoint);
            default:
                return null;
        }
    }
}
