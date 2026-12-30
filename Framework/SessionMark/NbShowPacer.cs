using System;
using System.Collections.Generic;

namespace Hikaria.ItemMarker.Framework;

/// <summary>Sink the frame drain hands each due marker key to; the owner re-validates and writes the native Show, so every
/// Unity type stays on that side. True means the marker was really lit.</summary>
public interface INbShowSink
{
    bool Release(int key);
}

/// <summary>
/// Bounded per-frame budget for the hidden-&gt;visible native Show of NB-only markers. A burst (a session command, a
/// received batch, or the periodic refresh racing with either) lights at most <see cref="PerFrameBudget"/> markers per
/// frame: the first ones in the frame they are requested, the rest queued and drained a few per frame. One budget is shared
/// by every caller of the same frame, a duplicate of a queued key is kept once, and a queued key is dropped by
/// <see cref="Cancel"/> the moment its marker is hidden, cleared, reset or destroyed. Pure managed state - no Unity type -
/// so the schedule is covered by the offline suite.
/// </summary>
public sealed class NbShowPacer
{
    public const int PerFrameBudget = 4;
    public const int MaxPending = 4096;

    private readonly Queue<int> _queue = new();
    private readonly HashSet<int> _pending = new();
    private int _frame = int.MinValue;
    private int _granted;

    /// <summary>Markers waiting for a later frame.</summary>
    public int Pending => _pending.Count;

    public bool IsPending(int key) => _pending.Contains(key);

    /// <summary>
    /// Decides the Show of one marker in <paramref name="frame"/>. True: write it now. False: it waits for a later frame
    /// (a duplicate of a waiting key is queued once, never twice). At the hard queue bound the request is granted
    /// immediately instead of dropped, so the cap never costs a mark.
    /// </summary>
    public bool Request(int frame, int key)
    {
        if (!_pending.Add(key))
            return false;

        if (frame != _frame)
        {
            _frame = frame;
            _granted = 0;
        }

        if (_pending.Count == 1 && _granted < PerFrameBudget)
        {
            _pending.Remove(key);
            _granted++;
            return true;
        }

        if (_pending.Count > MaxPending)
        {
            // Fail open: the queue stays bounded and the excess mark is lit now rather than lost.
            _pending.Remove(key);
            return true;
        }

        _queue.Enqueue(key);
        return false;
    }

    /// <summary>Drops one waiting marker; false when it was not waiting.</summary>
    public bool Cancel(int key)
    {
        if (!_pending.Remove(key))
            return false;

        // A waiting key sits in the queue exactly once; rebuild without it so a later re-request of the same key can
        // neither be dropped early nor lit twice.
        int count = _queue.Count;
        for (int index = 0; index < count; index++)
        {
            int queued = _queue.Dequeue();
            if (queued != key)
                _queue.Enqueue(queued);
        }
        return true;
    }

    /// <summary>
    /// Releases what is left of this frame's budget to the sink. Returns how many keys were handed to the sink; with
    /// nothing waiting it returns 0 before reading or writing any state, so an idle frame costs one field read.
    /// </summary>
    public int Pump(int frame, INbShowSink sink)
    {
        if (_pending.Count == 0)
            return 0;

        if (frame != _frame)
        {
            _frame = frame;
            _granted = 0;
        }

        int released = 0;
        while (_granted < PerFrameBudget && _queue.Count > 0)
        {
            int key = _queue.Dequeue();
            if (!_pending.Remove(key))
                continue;

            _granted++;
            released++;
            sink.Release(key);
        }
        return released;
    }

    /// <summary>Drops every waiting marker and the frame accounting; returns how many were waiting.</summary>
    public int Reset()
    {
        int dropped = _pending.Count;
        _pending.Clear();
        _queue.Clear();
        _frame = int.MinValue;
        _granted = 0;
        return dropped;
    }
}
