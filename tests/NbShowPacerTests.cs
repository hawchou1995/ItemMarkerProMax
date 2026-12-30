using Hikaria.ItemMarker.Framework;

// 1.5.5 NB-only Show pacer (Framework/SessionMark/NbShowPacer.cs): pure schedule behaviour, no Unity types.
internal static class NbShowPacerTests
{
    private sealed class Sink : INbShowSink
    {
        internal readonly List<int> Released = new();
        internal Func<int, bool> Accept = _ => true;

        public bool Release(int key)
        {
            if (!Accept(key))
                return false;
            Released.Add(key);
            return true;
        }
    }

    internal static void Run(Action<bool, string> check)
    {
        // Two writers of the same frame (command apply and receive apply / periodic refresh) share one budget.
        var shared = new NbShowPacer();
        var sharedSink = new Sink();
        check(shared.Request(100, 1) && shared.Request(100, 2) && shared.Request(100, 3) && shared.Request(100, 4),
            "the first four NB-only shows of a frame are granted immediately");
        check(!shared.Request(100, 5) && !shared.Request(100, 6),
            "a second path asking Show in the same frame shares the one budget and is deferred");
        check(shared.Pending == 2 && shared.IsPending(5) && shared.IsPending(6),
            "the deferred markers are queued");
        check(shared.Pump(100, sharedSink) == 0 && sharedSink.Released.Count == 0,
            "the drain lights nothing more in a frame whose budget is already spent");
        check(shared.Pump(101, sharedSink) == 2 && sharedSink.Released.Count == 2
            && sharedSink.Released[0] == 5 && sharedSink.Released[1] == 6 && shared.Pending == 0,
            "the next frame drains the deferred markers in order");
        check(shared.Request(101, 9) && shared.Pump(102, sharedSink) == 0 && sharedSink.Released.Count == 2,
            "an immediate show of the drain frame consumes that frame's budget");

        // 18 / 16 / 26 new marks: at most PerFrameBudget lit per frame, every mark lit exactly once.
        foreach (int count in new[] { 16, 18, 26 })
        {
            var burst = new NbShowPacer();
            var lit = new Sink();
            int immediate = 0;
            for (int key = 1; key <= count; key++)
            {
                if (burst.Request(500, key))
                    immediate++;
            }
            check(immediate == NbShowPacer.PerFrameBudget,
                "a burst of " + count + " lights only the per-frame budget immediately (" + immediate + ")");
            check(burst.Pending == count - NbShowPacer.PerFrameBudget,
                "the rest of the " + count + " burst waits in the queue (" + burst.Pending + ")");
            int frame = 500;
            int slices = 0;
            while (burst.Pending > 0 && slices < 64)
            {
                int before = lit.Released.Count;
                burst.Pump(++frame, lit);
                check(lit.Released.Count - before <= NbShowPacer.PerFrameBudget,
                    "frame " + frame + " of the " + count + " burst lights at most the per-frame budget");
                slices++;
            }
            check(burst.Pending == 0 && immediate + lit.Released.Count == count,
                "the " + count + " burst lights every mark exactly once (" + (immediate + lit.Released.Count) + ")");
            check(slices == (count - NbShowPacer.PerFrameBudget + NbShowPacer.PerFrameBudget - 1) / NbShowPacer.PerFrameBudget,
                "the " + count + " burst drains in the minimal number of frames (" + slices + ")");
        }

        // Duplicates: the same marker asked again while waiting is queued once and lit once.
        var dedupe = new NbShowPacer();
        var dedupeSink = new Sink();
        for (int key = 1; key <= 4; key++)
            dedupe.Request(200, key);
        check(!dedupe.Request(200, 7) && !dedupe.Request(200, 7) && !dedupe.Request(201, 7),
            "repeated Show requests for a waiting marker are not granted and not queued twice");
        check(dedupe.Pending == 1, "the duplicate leaves one queue entry (" + dedupe.Pending + ")");
        check(dedupe.Pump(200, dedupeSink) == 0 && dedupe.Pump(201, dedupeSink) == 1
            && dedupeSink.Released.Count == 1 && dedupe.Pending == 0,
            "the duplicated marker is lit exactly once");

        // Cancel: hide, destroy and reset drop the waiting show; a re-request of the same marker still works.
        var cancel = new NbShowPacer();
        var cancelSink = new Sink();
        for (int key = 1; key <= 8; key++)
            cancel.Request(300, key);
        check(cancel.Pending == 4 && cancel.IsPending(5) && !cancel.IsPending(4),
            "only the markers past the budget are waiting");
        check(cancel.Cancel(5) && !cancel.Cancel(5) && cancel.Pending == 3,
            "cancelling a waiting marker removes it once");
        check(!cancel.Request(300, 6), "a cancelled marker re-asked in the same frame waits again");
        cancel.Cancel(7);
        cancel.Pump(301, cancelSink);
        check(cancelSink.Released.Count == 2 && cancelSink.Released.IndexOf(5) < 0 && cancelSink.Released.IndexOf(7) < 0
            && cancelSink.Released.Contains(6) && cancelSink.Released.IndexOf(6) == cancelSink.Released.LastIndexOf(6),
            "a cancelled marker is never lit by its stale show and a re-queued marker is lit once");
        check(cancel.Pending == 0, "the queue empties after the drain");

        var reset = new NbShowPacer();
        var resetSink = new Sink();
        for (int key = 1; key <= 6; key++)
            reset.Request(400, key);
        check(reset.Reset() == 2 && reset.Pending == 0,
            "a reset (clear / rollback / unload) drops every waiting marker and reports how many");
        check(reset.Pump(400, resetSink) == 0 && resetSink.Released.Count == 0,
            "a reset queue lights nothing on a later drain");
        check(reset.Request(400, 1), "after a reset the same frame starts with a fresh budget");

        // Periodic refresh racing a burst: re-asking does not bypass the budget, a Hide cancels, a later Show is paced.
        var race = new NbShowPacer();
        var raceSink = new Sink();
        for (int key = 1; key <= 6; key++)
            race.Request(500, key);
        check(!race.Request(500, 5), "the periodic pass re-asking Show for a waiting marker cannot bypass the budget");
        check(race.Cancel(6), "the periodic pass deciding Hide for a waiting marker cancels its show");
        check(race.Pump(501, raceSink) == 1 && raceSink.Released.Count == 1 && raceSink.Released[0] == 5,
            "only the still-highlighted marker is lit, never the one the pass hid");
        check(race.Request(501, 6), "after the pass hid it, the marker is eligible again on a later frame");
        check(race.Request(501, 10) && race.Request(501, 11) && !race.Request(501, 12) && !race.Request(501, 13),
            "and that re-show still obeys the same per-frame budget");
        check(race.Pump(501, raceSink) == 0 && race.Pump(502, raceSink) == 2
            && raceSink.Released.Count == 3 && raceSink.Released[1] == 12 && raceSink.Released[2] == 13,
            "markers deferred after the Hide/Show race drain on the next frame");

        // Release re-validation: a marker that is no longer valid at drain time is skipped and consumes its slot.
        var stale = new NbShowPacer();
        var staleSink = new Sink { Accept = key => key != 5 };
        for (int key = 1; key <= 6; key++)
            stale.Request(600, key);
        check(stale.Pump(601, staleSink) == 2 && staleSink.Released.Count == 1 && stale.Pending == 0,
            "a marker the sink rejects at release is skipped without stalling the rest of the queue");

        // Bounded queue: at the hard cap the excess is lit immediately instead of dropped, and nothing is lost.
        var bounded = new NbShowPacer();
        int granted = 0;
        int deferred = 0;
        int total = NbShowPacer.MaxPending + 20;
        for (int key = 0; key < total; key++)
        {
            if (bounded.Request(700, key))
                granted++;
            else
                deferred++;
        }
        check(bounded.Pending <= NbShowPacer.MaxPending && deferred == NbShowPacer.MaxPending,
            "the waiting queue never exceeds its bound (" + bounded.Pending + ")");
        check(granted + deferred == total && granted == total - deferred,
            "no mark is lost at the cap: every request is either lit now or waiting (" + granted + "+" + deferred + ")");

        // Idle frame: pumping an empty queue does nothing and touches no marker.
        var idle = new NbShowPacer();
        int idleCalls = 0;
        var idleSink = new Sink { Accept = _ => { idleCalls++; return true; } };
        check(idle.Pump(800, idleSink) == 0 && idle.Pending == 0 && idleCalls == 0,
            "with nothing waiting a frame drain is a no-op");
    }
}
