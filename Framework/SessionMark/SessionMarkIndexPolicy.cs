using System.Globalization;
using System.Text;

namespace Hikaria.ItemMarker.Framework;

/// <summary>The eight host families the session command can host a marker on (same order as the old scene sweep).</summary>
public enum SessionMarkHostKind : byte
{
    Item = 0,
    ComputerTerminal = 1,
    HydrostasisUnit = 2,
    BulkheadController = 3,
    PowerGenerator = 4,
    ResourceContainer = 5,
    WeakDoor = 6,
    SecurityDoor = 7,
}

/// <summary>Which native lifecycle registered a host into the index. Counts only; never reaches the wire.</summary>
public enum SessionMarkIndexSource : byte
{
    Setup = 0,
    Spawn = 1,
    Replication = 2,
    Container = 3,
    Placement = 4,
    Count = 5,
}

/// <summary>
/// Pure bookkeeping of the event-maintained index: idempotent registration per kind + local instance id, availability,
/// per-source counts, bounded backfill timings and the honest one-line <c>[NB] index:</c> receipt. Deliberately free of
/// UnityEngine / interop types so the regression suite can exercise it directly.
/// </summary>
public sealed class SessionMarkIndexLedger
{
    public const int KindCount = 8;
    public const int SourceCount = 5;

    private sealed class Row
    {
        public byte Kind;
        public byte Source;
        public bool Available;
        public bool Marker;
    }

    private readonly Dictionary<ulong, Row> _rows = new();
    private readonly int[] _kindCounts = new int[KindCount];
    private readonly int[] _sourceCounts = new int[SourceCount];
    private int _available;
    private int _markers;
    private int _slices;
    private int _errors;
    private int _notReady;
    private long _sliceTicks;
    private long _maxSliceTicks;

    /// <summary>True once the current backfill pass has finished every phase and drained its host queue.</summary>
    public bool Settled { get; private set; }

    /// <summary>Never true while an error or an unavailable native source was recorded for this backfill.</summary>
    public bool Ready => Settled && _errors == 0 && _notReady == 0;

    public int Registered => _rows.Count;
    public int Available => _available;
    public int Markers => _markers;
    public int Slices => _slices;
    public int Errors => _errors;
    public int NotReady => _notReady;
    public double TotalMilliseconds => TicksToMilliseconds(_sliceTicks);
    public double MaxMilliseconds => TicksToMilliseconds(_maxSliceTicks);

    private static ulong Key(SessionMarkHostKind kind, int instanceId)
        => ((ulong)(uint)instanceId << 8) | (byte)kind;

    private static bool ValidKind(SessionMarkHostKind kind) => (int)kind >= 0 && (int)kind < KindCount;

    /// <summary>Registers one host once; a repeated registration of the same kind + id is ignored.</summary>
    public bool Register(SessionMarkHostKind kind, int instanceId, SessionMarkIndexSource source, bool available)
    {
        if (instanceId == 0 || !ValidKind(kind))
            return false;

        ulong key = Key(kind, instanceId);
        if (_rows.ContainsKey(key))
            return false;

        int sourceIndex = (int)source;
        _rows.Add(key, new Row
        {
            Kind = (byte)kind,
            Source = sourceIndex >= 0 && sourceIndex < SourceCount ? (byte)sourceIndex : (byte)0,
            Available = available,
        });
        _kindCounts[(int)kind]++;
        if (sourceIndex >= 0 && sourceIndex < SourceCount)
            _sourceCounts[sourceIndex]++;
        if (available)
            _available++;
        return true;
    }

    public bool Unregister(SessionMarkHostKind kind, int instanceId)
    {
        if (!ValidKind(kind) || !_rows.TryGetValue(Key(kind, instanceId), out Row row))
            return false;

        _rows.Remove(Key(kind, instanceId));
        _kindCounts[(int)kind]--;
        _sourceCounts[row.Source]--;
        if (row.Available)
            _available--;
        if (row.Marker)
            _markers--;
        return true;
    }

    public bool SetAvailable(SessionMarkHostKind kind, int instanceId, bool available)
    {
        if (!ValidKind(kind) || !_rows.TryGetValue(Key(kind, instanceId), out Row row) || row.Available == available)
            return false;

        row.Available = available;
        _available += available ? 1 : -1;
        return true;
    }

    public bool NoteMarker(SessionMarkHostKind kind, int instanceId, bool hasMarker)
    {
        if (!ValidKind(kind) || !_rows.TryGetValue(Key(kind, instanceId), out Row row) || row.Marker == hasMarker)
            return false;

        row.Marker = hasMarker;
        _markers += hasMarker ? 1 : -1;
        return true;
    }

    public bool Contains(SessionMarkHostKind kind, int instanceId)
        => ValidKind(kind) && _rows.ContainsKey(Key(kind, instanceId));

    public bool IsAvailable(SessionMarkHostKind kind, int instanceId)
        => ValidKind(kind) && _rows.TryGetValue(Key(kind, instanceId), out Row row) && row.Available;

    public int KindCountOf(SessionMarkHostKind kind) => ValidKind(kind) ? _kindCounts[(int)kind] : 0;

    public int SourceCountOf(SessionMarkIndexSource source)
    {
        int index = (int)source;
        return index >= 0 && index < SourceCount ? _sourceCounts[index] : 0;
    }

    /// <summary>Starts a backfill pass: run timings and its ready/error flags reset, the registered stock stays.</summary>
    public void BeginBackfill()
    {
        Settled = false;
        _slices = 0;
        _errors = 0;
        _notReady = 0;
        _sliceTicks = 0;
        _maxSliceTicks = 0;
    }

    /// <summary>Drops the whole level: entries, counts and backfill state.</summary>
    public void Reset()
    {
        _rows.Clear();
        Array.Clear(_kindCounts, 0, _kindCounts.Length);
        Array.Clear(_sourceCounts, 0, _sourceCounts.Length);
        _available = 0;
        _markers = 0;
        BeginBackfill();
    }

    public void NoteSlice(long elapsedTicks, int work)
    {
        _slices++;
        if (elapsedTicks <= 0)
            return;
        _sliceTicks += elapsedTicks;
        if (elapsedTicks > _maxSliceTicks)
            _maxSliceTicks = elapsedTicks;
    }

    public void NoteError() => _errors++;

    public void NoteNotReady() => _notReady++;

    public void NoteSettled() => Settled = true;

    /// <summary>
    /// The honest one-line per-backfill receipt. Every number is read from the live counters above, so a pass that
    /// errored, could not read a native source or never settled reports ready=0 instead of a hard-coded success.
    /// </summary>
    public string Describe(int pendingHosts, int zones)
    {
        var line = new StringBuilder(224);
        line.Append("[NB] index: ready=").Append(Ready ? 1 : 0)
            .Append(" settled=").Append(Settled ? 1 : 0)
            .Append(" registered=").Append(Registered)
            .Append(" available=").Append(Available)
            .Append(" markers=").Append(Markers)
            .Append(" pending=").Append(pendingHosts)
            .Append(" zones=").Append(zones)
            .Append(" sources=");
        for (int index = 0; index < SourceCount; index++)
        {
            if (index > 0)
                line.Append(',');
            line.Append(((SessionMarkIndexSource)index).ToString()).Append('=').Append(_sourceCounts[index]);
        }
        line.Append(" kinds=");
        for (int index = 0; index < KindCount; index++)
        {
            if (index > 0)
                line.Append(',');
            line.Append(((SessionMarkHostKind)index).ToString()).Append('=').Append(_kindCounts[index]);
        }
        line.Append(" slices=").Append(Slices)
            .Append(" ms=").Append(TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture))
            .Append(" maxMs=").Append(MaxMilliseconds.ToString("0.###", CultureInfo.InvariantCulture))
            .Append(" errors=").Append(Errors)
            .Append(" notReady=").Append(NotReady);
        return line.ToString();
    }

    private static double TicksToMilliseconds(long ticks)
        => ticks <= 0 ? 0.0 : ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
}

/// <summary>
/// Bounded re-resolution queue for entries that could not be resolved yet (a teammate entry or a rollback snapshot whose
/// instance the index had not registered at that moment). It never owns store state; the runtime checks ownership through
/// the store before applying anything, and every nonce rotation / rollback / new run / disable clears it.
/// </summary>
public sealed class SessionMarkPendingQueue
{
    public const int MaxEntries = 256;
    public const int MaxAttempts = 16;

    public readonly struct Entry
    {
        public Entry(in SessionMarkItem item, bool fromReceived, bool receivedAtCapture, int captureBuffer, int attemptsLeft)
        {
            Item = item;
            FromReceived = fromReceived;
            ReceivedAtCapture = receivedAtCapture;
            CaptureBuffer = captureBuffer;
            AttemptsLeft = attemptsLeft;
        }

        public SessionMarkItem Item { get; }
        public bool FromReceived { get; }
        public bool ReceivedAtCapture { get; }
        public int CaptureBuffer { get; }
        public int AttemptsLeft { get; }
    }

    private sealed class Slot
    {
        public SessionMarkItem Item;
        public bool FromReceived;
        public bool ReceivedAtCapture;
        public int CaptureBuffer;
        public int AttemptsLeft;
    }

    private readonly List<Slot> _slots = new();

    public int Count => _slots.Count;

    public bool Contains(ulong id)
    {
        if (id == 0UL)
            return false;
        for (int index = 0; index < _slots.Count; index++)
        {
            if (_slots[index].Item.Id == id)
                return true;
        }
        return false;
    }

    /// <summary>Queues one entry once (duplicate id ignored); false when the queue is full or the id is already queued.</summary>
    public bool Defer(in SessionMarkItem item, bool fromReceived, bool receivedAtCapture, int captureBuffer)
    {
        if (item.Id == 0UL || _slots.Count >= MaxEntries || Contains(item.Id))
            return false;

        _slots.Add(new Slot
        {
            Item = item,
            FromReceived = fromReceived,
            ReceivedAtCapture = receivedAtCapture,
            CaptureBuffer = captureBuffer,
            AttemptsLeft = MaxAttempts,
        });
        return true;
    }

    public void CopyTo(List<Entry> buffer)
    {
        buffer.Clear();
        for (int index = 0; index < _slots.Count; index++)
        {
            Slot slot = _slots[index];
            buffer.Add(new Entry(slot.Item, slot.FromReceived, slot.ReceivedAtCapture, slot.CaptureBuffer, slot.AttemptsLeft));
        }
    }

    public bool Remove(ulong id)
    {
        for (int index = 0; index < _slots.Count; index++)
        {
            if (_slots[index].Item.Id != id)
                continue;
            _slots.RemoveAt(index);
            return true;
        }
        return false;
    }

    /// <summary>Spends one attempt; true when the entry is exhausted and was removed by this call.</summary>
    public bool NoteFailed(ulong id)
    {
        for (int index = 0; index < _slots.Count; index++)
        {
            Slot slot = _slots[index];
            if (slot.Item.Id != id)
                continue;
            if (--slot.AttemptsLeft > 0)
                return false;
            _slots.RemoveAt(index);
            return true;
        }
        return false;
    }

    public void Clear() => _slots.Clear();
}
