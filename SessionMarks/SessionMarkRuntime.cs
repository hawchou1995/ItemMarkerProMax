using System.Diagnostics;
using AIGraph;
using HarmonyLib;
using Hikaria.ItemMarker.Framework;
using Hikaria.ItemMarker.Handlers;
using Hikaria.ItemMarker.Managers;
using LevelGeneration;
using SNetwork;
using UnityEngine;

namespace Hikaria.ItemMarker.SessionMarks;

/// <summary>
/// The session (<c>NB</c> / <c>/NB</c>) command: both entries parse with <see cref="SessionMarkCommand"/> and run through
/// <see cref="Execute"/>, so the two can never drift apart. A command is executed in one batch on the main thread the
/// moment it is received - no terminal queue, no per-line loading, no waiting animation - and every mark is a state on a
/// marker this mod already created, so the next frame paints it.
/// <para>
/// The marks belong to this expedition only, and the two things that end them are kept apart: a real end of the run (a new
/// expedition, the lobby, the result screen) drops everything including the captured checkpoints, while a checkpoint
/// rollback restores exactly the snapshot taken when the checkpoint was stored. Every packet is gated on the random value
/// this machine published, which is renewed on a new expedition, on a rollback, on <c>-R</c> and on rejoining, so nothing
/// sent before any of those can be applied after it.
/// </para>
/// </summary>
internal static class SessionMarkRuntime
{
    private static readonly SessionMarkStore Store = new();
    private static readonly SessionMarkDispatch Dispatch = new();
    private static readonly SteamSessionMarkLink Link = SteamSessionMarkLink.Instance;
    private static readonly List<SessionMarkTarget> Targets = new();
    private static readonly List<SessionMarkBatch> Incoming = new();

    /// <summary>
    /// The sink the drain hands to the dispatch, bound once: a method group converted inside the per-frame call would
    /// allocate a delegate on every frame of the process, which is exactly the kind of per-frame cost this build removes.
    /// </summary>
    private static readonly Action<SessionMarkBatch> IncomingSink = Incoming.Add;

    /// <summary>Most datagrams one drain may take, so a flood can never become an unbounded frame.</summary>
    private const int MaxReadsPerFrame = 4;

    /// <summary>Hard cap on the optional per-command diagnostic lines of one run.</summary>
    private const int MaxCommandDiagnosticLines = 32;

    /// <summary>Diagnostic lines written so far; the cap above bounds the whole run.</summary>
    private static int _commandDiagnosticsWritten;

    /// <summary>
    /// The per-frame budget of the whole drain. It answers, from managed state alone, which of the operations below this
    /// frame may run: outside a level (and while a rollback is under way) the answer is "none", so a menu, the party lobby,
    /// level generation and a checkpoint rewind cost no native call at all; inside a level the session read, the capability
    /// and the roster are put on a fixed rhythm and the P2P channel is only read when an installed peer is present and the
    /// empty-poll quota allows it.
    /// </summary>
    private static readonly SessionMarkFrameGate FrameGate = new();

    /// <summary>
    /// The clock of the last frame the host drained. A command (or the level-exit transition) re-arms the rhythm with this
    /// value instead of reading the engine clock a second time, so the feature keeps exactly one clock read per frame.
    /// </summary>
    private static float _frameNow;

    /// <summary>
    /// Where the local player is, sampled once per <see cref="SessionMarkLocalView.SampleSeconds"/> and shared by every marker
    /// that carries a session mark. This is the whole cost of the session layer's visibility: one read of the local agent per
    /// sample, then a zone and dimension check per mark - no scene walk or per-marker agent read.
    /// </summary>
    private static readonly SessionMarkLocalView _localView = new();

    /// <summary>The one cached sample every session-marked marker asks. Never null.</summary>
    internal static SessionMarkLocalView LocalView => _localView;

    private static SessionMarkPhase _phase = SessionMarkPhase.Outside;
    private static bool _recallInProgress;
    private static bool _initialized;
    private static bool _readFailureLogged;
    private static bool _truncationLogged;

    // One line per session for "a /NB line arrived here but this machine could not prove it was its own": the line itself
    // stays untouched, so the only trace is this log entry.
    private static bool _chatSenderUnprovenLogged;
    private static bool _busy;
    private static bool _factoryBuilt;
    private static bool _postGeneration;
    private static bool _warmupFailed;
    private static Il2CppSystem.Action _factoryBuiltCallback;
    private static int _shareReceipts;
    private static int _receiveReceipts;

    /// <summary>One-time wiring of the game events this state follows. Called from the feature's Init.</summary>
    internal static void Initialize()
    {
        if (_initialized)
            return;

        _initialized = true;
        SNetEventAPI.OnResetSession += OnResetSession;
        SNetEventAPI.OnRecallComplete += OnRecallComplete;
        SNetEventAPI.OnBufferCommand += OnBufferCommand;
        GameEventAPI.OnGameStateChanged += OnGameStateChanged;
        _phase = PhaseOf(GameStateManager.CurrentStateName);
        BeginExpedition();
        try
        {
            _factoryBuiltCallback = (Il2CppSystem.Action)(Action)OnFactoryBuilt;
            LG_Factory.OnFactoryBuildDone += _factoryBuiltCallback;
        }
        catch (Exception exception)
        {
            ReportReadFailure(exception);
        }
    }

    private static void OnFactoryBuilt() => _factoryBuilt = true;

    internal static void SetSharing(bool active)
    {
        Link.SetActive(active);
        Dispatch.DropPending();
        Incoming.Clear();
        RotateNonce();
        if (active) return;
        var received = Store.RemoveReceived();
        if (received.Length == 0) return;
        var snapshot = ItemMarkerManager.SnapshotMarkers();
        foreach (var item in received)
        {
            try
            {
                if (SessionMarkScanner.TryResolve(item, out var marker, snapshot))
                    marker.SetSessionHighlight(false, false);
            }
            catch (Exception ex) { ReportReadFailure(ex); }
        }
    }

    // ------------------------------------------------------------------ entries

    /// <summary>
    /// Terminal entry, taken from the interpreter's raw input line - the same place the game itself reads a typed command
    /// from. It is deliberately not <c>ReceiveCommand</c>: that one only runs for a command the game already resolved, and
    /// <c>NB</c> is not a registered terminal command, so a prefix there would never fire. Returns true when the line was
    /// this command, in which case the interpreter must not run it.
    /// <para>
    /// Only an exact <c>NB</c> token is claimed. From there the whole body is guarded, so a dead native handle, a scan that
    /// throws or an output write that fails ends in exactly one output line and nothing else: the line is still consumed
    /// (the interpreter never sees it), no state is left behind, and the next line the player types - <c>PING</c>,
    /// <c>LIST</c>, anything - runs completely normally.
    /// </para>
    /// </summary>
    internal static bool TryHandleTerminal(LG_ComputerTerminalCommandInterpreter interpreter, string inputLine)
    {
        if (interpreter == null || !SessionMarkPlan.IsCommandLine(inputLine, SessionMarkEntryPoint.Terminal))
            return false;

        try
        {
            AIG_CourseNode origin = null;
            try
            {
                origin = interpreter.m_terminal != null ? interpreter.m_terminal.SpawnNode : null;
            }
            catch (Exception)
            {
                // A dead terminal handle simply means "no origin"; the command still answers.
            }

            if (!SessionMarkCommand.TryParse(inputLine, SessionMarkEntryPoint.Terminal, out SessionMarkPlan plan))
            {
                WriteTerminal(interpreter, SessionMarkOutput.Rejection(SessionMarkEntryPoint.Terminal, plan.Rejection));
                return true;
            }

            WriteTerminal(interpreter, Execute(plan, origin));
        }
        catch (Exception exception)
        {
            ReportReadFailure(exception);
            WriteTerminal(interpreter, SessionMarkOutput.Failure(SessionMarkEntryPoint.Terminal));
        }

        return true;
    }

    /// <summary>
    /// Chat entry, taken from the local send path so the line is executed here and never becomes a chat message: nothing is
    /// broadcast and nothing is written back - no hit count, no confirmation, no HUD, no manifest line - and a refused line
    /// is dropped silently. Only a line this machine can prove is its own is consumed: a null sender, an unreadable local
    /// agent or any other player's message is left completely alone and keeps travelling as the ordinary chat text it is,
    /// so nothing another client typed - installed or not - is changed, swallowed or executed here.
    /// </summary>
    internal static bool TryHandleChat(Player.PlayerAgent fromPlayer, string message, Player.PlayerAgent toPlayer)
    {
        bool commandLine = SessionMarkPlan.IsCommandLine(message, SessionMarkEntryPoint.Chat);
        if (!SessionMarkVisibility.ChatLineIsOurs(commandLine, IsProvablyLocalSender(fromPlayer)))
        {
            // A command-looking line that this machine cannot claim is left exactly as it is: the game sends and shows it
            // like any other message. Only the reason is logged, once per session.
            if (commandLine)
                ReportUnprovenChatSender();

            return false;
        }

        try
        {
            if (SessionMarkCommand.TryParse(message, SessionMarkEntryPoint.Chat, out SessionMarkPlan plan))
                Execute(plan, SessionMarkScanner.LocalNode());
        }
        catch (Exception exception)
        {
            ReportReadFailure(exception);
        }

        return true;
    }

    /// <summary>
    /// Proof that a chat line is this machine's own: a real sender object, a real local agent, and the two are the same
    /// native object (wrapper equality, and the native pointer behind it). Anything less - a null sender the game sends on
    /// some paths, an unreadable local agent - is not proof, so the line is not consumed and not executed.
    /// </summary>
    private static bool IsProvablyLocalSender(Player.PlayerAgent fromPlayer)
    {
        if (fromPlayer == null)
            return false;

        try
        {
            Player.PlayerAgent local = Player.PlayerManager.GetLocalPlayerAgent();
            if (local == null)
                return false;

            return fromPlayer == local || fromPlayer.Pointer == local.Pointer;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void ReportUnprovenChatSender()
    {
        if (_chatSenderUnprovenLogged)
            return;

        _chatSenderUnprovenLogged = true;
        Logs.LogWarning("A /NB chat line was not executed because this machine could not prove the sender was its own "
            + "local player. The line was left untouched as ordinary chat. This message is written once per session.");
    }

    // ------------------------------------------------------------------ execution

    /// <summary>Runs one parsed plan on the main thread and answers the single line the entry point may write (null for chat).</summary>
    private static string Execute(in SessionMarkPlan plan, AIG_CourseNode origin)
    {
        if (_busy)
            return SessionMarkOutput.Result(plan.EntryPoint, 0);

        _busy = true;
        try
        {
            if (plan.Reset)
            {
                int cleared = Store.Clear();
                ItemMarkerManager.ClearSessionHighlights();
                // The reset invalidates everything that was already on its way here: a mark sent before it can no longer be
                // accepted, which is exactly the "old mark after a reset" case.
                RotateNonce();
                return SessionMarkOutput.Result(plan.EntryPoint, cleared);
            }

            if (origin == null)
                return SessionMarkOutput.ZoneUnresolved(plan.EntryPoint, SessionMarkZoneStatus.Unknown);

            LG_Zone target = origin.m_zone;
            int dimension = SessionMarkScanner.DimensionIndex(origin);
            if (target == null)
                return SessionMarkOutput.ZoneUnresolved(plan.EntryPoint, SessionMarkZoneStatus.Unknown);

            // The command's own dimension decides which floor it answers for. A node that cannot prove one is answered by the
            // zone it stands in; when neither can, the scan runs with "unknown" and every placement stays unproven instead of
            // being guessed at floor 0.
            if (dimension < 0)
                dimension = SessionMarkScanner.DimensionIndex(target);

            bool crossZone = false;
            if (plan.ExplicitZoneNumber > 0)
            {
                var liveZones = new List<LG_Zone>();
                List<SessionMarkZoneInfo> zones = SessionMarkScanner.ReadZones(liveZones);
                SessionMarkZoneStatus status = SessionMarkZones.Resolve(
                    plan.ExplicitZoneNumber, zones, dimension, out SessionMarkZoneInfo info, out _);
                if (status != SessionMarkZoneStatus.Resolved)
                    return SessionMarkOutput.ZoneUnresolved(plan.EntryPoint, status);

                LG_Zone resolved = SessionMarkScanner.FindZone(liveZones, info.ZoneId);
                if (resolved == null)
                    return SessionMarkOutput.ZoneUnresolved(plan.EntryPoint, SessionMarkZoneStatus.Unknown);

                crossZone = resolved.ID != target.ID;
                target = resolved;
                dimension = info.DimensionIndex;
            }

            long startedAt = Stopwatch.GetTimestamp();
            SessionMarkScanner.Scan(plan, target, dimension, crossZone, Targets);
            long scannedAt = Stopwatch.GetTimestamp();

            // Every mark of this command is decided by this machine's own placement, so the sample is taken here if the 0.2 s
            // pass has not done it in this frame yet: a command issued right after a level started then paints exactly what
            // one issued a second later paints. It is the same one cached sample, never a read per marker.
            if (_localView.Due(_frameNow))
                SampleLocalView(_frameNow);

            int skipped = 0;
            var shared = new List<SessionMarkItem>(Targets.Count);
            // Counts per instance kind for the one share receipt: "local=17 identified=9" alone cannot tell a scan that
            // only saw facilities from one whose items all stayed local. Counts only - nothing is named.
            var tally = new SessionMarkKindTally();
            for (int index = 0; index < Targets.Count; index++)
            {
                SessionMarkTarget candidate = Targets[index];
                if (!CanBeMarked(candidate))
                {
                    // A facility the game already reports as used up or defunct, or a marker whose native handle died: it is
                    // neither highlighted nor counted, so the terminal's single number is what the player can really see.
                    // That single target is skipped; every other target of the same scan is applied as usual.
                    skipped++;
                    continue;
                }

                // One marker that throws cannot take the rest of the command down: its own entry is dropped and every
                // other target of this scan is still marked.
                try
                {
                    Store.Add(candidate.Data);
                    Highlight(candidate);
                }
                catch (Exception exception)
                {
                    skipped++;
                    ReportReadFailure(exception);
                    continue;
                }

                // Only an entry whose placement and identity both machines can confirm travels; the rest stays a local
                // mark on this machine.
                bool travels = candidate.Identified && candidate.Data.IsIdentified;
                if (travels)
                    shared.Add(candidate.Data);

                tally.Add(candidate.Kind, travels, candidate.Data.Kind);
            }

            long appliedAt = Stopwatch.GetTimestamp();

            Share(shared, Targets.Count - skipped, tally);

            long sharedAt = Stopwatch.GetTimestamp();

            ReportCommandDiagnostics(plan.EntryPoint, target, dimension, crossZone, Targets.Count, skipped,
                ElapsedMilliseconds(startedAt, scannedAt),
                ElapsedMilliseconds(scannedAt, appliedAt),
                ElapsedMilliseconds(appliedAt, sharedAt));

            return SessionMarkOutput.Result(
                plan.EntryPoint, SessionMarkVisibility.MarkedCount(Targets.Count, skipped));

        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Milliseconds between two <see cref="Stopwatch"/> timestamps; the platform's frequency, never a second clock.</summary>
    private static double ElapsedMilliseconds(long from, long to)
        => (to - from) * 1000.0 / Stopwatch.Frequency;

    /// <summary>
    /// The optional one-line receipt of a command, behind <c>[Diagnostics] MarkerPlacement</c> (default off). It is the switch a
    /// field report needs to tell "this zone's marks were proven" from "this zone's marks were never accepted": the zone id and
    /// dimension the command resolved (zone id 0 is the spawn area, not "unknown"), how many instances were selected, how many
    /// were dropped as unusable and how many of them the session gate really put on the screen right now, how much of the
    /// level's scene walk this command paid for, and how long its three phases took - the scan, the apply and the share. It never
    /// names an item and never writes a hit count into any in-game output - the terminal line and the silent chat entry are
    /// untouched - and the whole run is capped at <see cref="MaxCommandDiagnosticLines"/> lines.
    /// </summary>
    private static void ReportCommandDiagnostics(
        SessionMarkEntryPoint entry,
        LG_Zone target,
        int dimension,
        bool crossZone,
        int targets,
        int skipped,
        double scanMilliseconds,
        double applyMilliseconds,
        double shareMilliseconds)
    {
        if (!MarkerPlacementDiagnostics.Enabled || _commandDiagnosticsWritten >= MaxCommandDiagnosticLines)
            return;

        _commandDiagnosticsWritten++;
        try
        {
            SessionMarkSceneIndex scene = SessionMarkScanner.SceneIndexSnapshot;
            int shown = ItemMarkerManager.VisibleSessionMarkCount();
            Logs.LogInfo($"[DIAG] session command: entry={entry} zone={(target != null ? target.ID.ToString() : "unknown")}"
                + $" dim={(dimension >= 0 ? dimension.ToString() : "unknown")} cross={(crossZone ? 1 : 0)}"
                + $" targets={targets} skipped={skipped} shown={shown}"
                + $" scanMs={scanMilliseconds:0.###} applyMs={applyMilliseconds:0.###} shareMs={shareMilliseconds:0.###}"
                + $" sweeps={scene.Sweeps} sweepSkipped={scene.SkippedSweeps}"
                + $" examined={scene.InstancesExamined} hosted={scene.HostsAdded}");
        }
        catch (Exception)
        {
            // A diagnostic may never disturb the command it describes.
        }
    }

    /// <summary>
    /// Whether one scanned target may be lit: it needs a live marker and a game state that still offers it. Distance,
    /// camera, ADS and opacity are deliberately not part of this - they decide whether the player <em>sees</em> a marker,
    /// never whether the command "failed". A throw inside a single marker cannot take the rest of the scan down.
    /// </summary>
    private static bool CanBeMarked(SessionMarkTarget candidate)
    {
        if (candidate == null || candidate.Marker == null)
            return false;

        try
        {
            return SessionMarkVisibility.IsUsableTarget(candidate.Marker.SessionMarkUsable);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Lights one scanned target with the placement the scan proved: the zone and that zone's dimension travel with the
    /// highlight, so a marker whose own course node cannot prove either one is decided by the proof instead of a guess - and
    /// never in another zone or on another floor. Every write of a session mark goes through here or its entry overload, so the
    /// two can never disagree about what the marker is told.
    /// <para>
    /// The entry's cross-zone flag is passed on as the record of what an explicit query answered; it does not widen the display,
    /// because the marker's one session gate compares the placement with the player's own zone and dimension. The marker
    /// re-evaluates its visibility inside this call, so a command's marks are decided in the very frame it runs.
    /// </para>
    /// </summary>
    private static void Highlight(SessionMarkTarget target)
        => target.Marker.SetSessionHighlight(
            true, target.CrossZone, target.Data.ZoneId, target.Data.DimensionIndex);

    /// <summary>The same write for an entry that came from a teammate or from a checkpoint.</summary>
    private static void Highlight(ItemMarkerBase marker, in SessionMarkItem item, bool crossZone)
        => marker.SetSessionHighlight(true, crossZone, item.ZoneId, item.DimensionIndex);

    /// <summary>
    /// Hands one finished scan to the installed machines that are in this session <em>now</em>.
    /// <para>
    /// A command must not act on the cached session: the room and its members are re-read once here, at the moment the
    /// command runs, so a scan is never addressed with the lobby of half a second ago and there is no window between
    /// "we were in a lobby" and "we send into it". If this machine is no longer in a session nothing leaves at all - the
    /// probe withdraws the published value on the same transition - and the command's own line is unaffected: the marks on
    /// this machine stand, sharing is simply not possible.
    /// </para>
    /// <para>
    /// Only the scan of this command travels. A machine that joins later is never handed an older scan, and a refused send
    /// is retried with the current scan only (<see cref="SessionMarkDispatch"/>), never with a history.
    /// </para>
    /// </summary>
    private static void Share(List<SessionMarkItem> items, int localCount, SessionMarkKindTally tally)
    {
        if (items.Count == 0)
        {
            ReportShare(localCount, 0, false, default, tally);
            return;
        }

        try
        {
            bool inSession = SteamSessionMarkLink.ProbeScope();
            FrameGate.NoteForcedProbe(_frameNow, inSession);
            if (!inSession)
            {
                ReportShare(localCount, items.Count, false, default, tally);
                return;
            }

            PublishCapability();
            SteamSessionMarkLink.RefreshRoster();

            SessionMarkShareResult result = Dispatch.Share(items, SteamSessionMarkLink.Peers, Link);
            ReportShare(localCount, items.Count, true, result, tally);
            if (result.Truncated && !_truncationLogged)
            {
                _truncationLogged = true;
                Logs.LogWarning("A session scan was larger than the shared-scan format allows and was cut; the marks on this "
                    + "machine are complete. This line is written once per session.");
            }
        }
        catch (Exception exception)
        {
            ReportReadFailure(exception);
        }
    }

    /// <summary>
    /// The one share receipt of a command. Beyond the counts it carries two things a field report needs: which instance
    /// kinds the command selected (and how many of each were allowed to travel), and - inside that - whether this machine
    /// proved the placement of the items at all. It is one line per command, capped by <see cref="_shareReceipts"/>, and it
    /// never names an item, a player, a container or a path.
    /// </summary>
    private static void ReportShare(int localCount, int identified, bool inSession, SessionMarkShareResult sent, SessionMarkKindTally tally)
    {
        if (_shareReceipts++ >= 8)
            return;
        string kinds = tally == null ? "none" : tally.Describe();
        Logs.LogInfo($"[NB] share: local={localCount} identified={identified} steamScope={inSession} "
            + $"roster={sent.PeersConsidered} compatible={SteamSessionMarkLink.InstalledPeers} addressed={sent.PeersAddressed} queued={sent.DatagramsSent} "
            + $"kinds={kinds} pickupReplicated={tally?.PickupReplicated ?? 0}");
    }


    private static void WriteTerminal(LG_ComputerTerminalCommandInterpreter interpreter, string line)
    {
        if (line == null || interpreter == null)
            return;

        try
        {
            interpreter.AddOutput(line, false);
        }
        catch (Exception exception)
        {
            ReportReadFailure(exception);
        }
    }

    // ------------------------------------------------------------------ display

    /// <summary>
    /// The per-frame entry of the session layer's display: it takes this machine's own placement on the 0.2 s cadence the
    /// markers of this mod already update with, and then - only while something is marked - lets every marker that carries a
    /// session mark re-evaluate its icon against that one sample.
    /// <para>
    /// It runs whether or not this machine is in a Steam session, because the marks are a local display of a local placement:
    /// <see cref="ProcessPending"/> is what talks to Steam, this is what decides what the player sees. Outside a running level the
    /// sample is dropped instead of read, so a menu, a lobby and a level transition cost nothing here.
    /// </para>
    /// <para>
    /// Nothing here rewrites a title, enumerates the scene, allocates or writes an alpha: a marker whose icon already shows the
    /// right thing costs one comparison inside <see cref="ItemMarkerBase.AttemptInteract"/>, and a frame whose sample is not due
    /// costs one comparison and stops.
    /// </para>
    /// </summary>
    internal static void Tick(float now)
    {
        // The same single clock read per frame the host hands to the drain: a command reuses this value instead of reading the
        // engine clock a second time.
        _frameNow = now;

        if (!_recallInProgress && !_warmupFailed && !SessionMarkScanner.SceneReady
            && (_phase == SessionMarkPhase.InLevel || (_phase == SessionMarkPhase.Loading && _factoryBuilt && _postGeneration)))
        {
            long started = Stopwatch.GetTimestamp();
            try
            {
                SessionMarkScanner.WarmupStep();
                if (SessionMarkScanner.SceneReady)
                {
                    SessionMarkSceneIndex scene = SessionMarkScanner.SceneIndexSnapshot;
                    // One line per level: the segmented timings (native lookup vs host creation, per-slice maximum and the
                    // slowest type of each) are kept as ticks during the sweep and formatted only here, so a real run can
                    // tell which phase caused a frame spike without per-slice logging overhead.
                    Logs.LogInfo($"[NB] warmup: phase={_phase} examined={scene.InstancesExamined} hosted={scene.HostsAdded}"
                        + $" steps={scene.Steps} lookups={scene.LookupSlices} hostSlices={scene.HostSlices}"
                        + $" lookupMs={scene.LookupMilliseconds:0.###} lookupMaxMs={scene.MaxLookupMilliseconds:0.###} lookupSlow={SessionMarkScanner.SweepTypeName(scene.SlowestLookupType)}"
                        + $" hostMs={scene.HostMilliseconds:0.###} hostMaxMs={scene.MaxHostMilliseconds:0.###} hostSlow={SessionMarkScanner.SweepTypeName(scene.SlowestHostType)}");
                }
                else if (MarkerPlacementDiagnostics.Enabled && ElapsedMilliseconds(started, Stopwatch.GetTimestamp()) >= 4.0)
                    Logs.LogDebug("[NB] warmup slice exceeded 4 ms");
            }
            catch (Exception exception)
            {
                _warmupFailed = true;
                SessionMarkScanner.InvalidateSceneSweep();
                ReportReadFailure(exception);
            }
        }

        if (_phase != SessionMarkPhase.InLevel && _phase != SessionMarkPhase.CaptureRecall)
        {
            // No level, no placement: drop the sample so nothing of it answers in the next level, and hide the session layer it
            // painted once - the markers themselves are already hidden by their own rules.
            if (_localView.Valid)
            {
                _localView.Forget();
                ItemMarkerManager.RefreshSessionMarkVisibility();
            }

            return;
        }

        // Nothing is marked: no sample is taken and no marker is touched. A command that needs the placement for its own marks
        // takes the sample itself (see Execute), so a run without session marks costs one integer read per frame and nothing else.
        if (ItemMarkerManager.SessionMarkCount == 0)
        {
            if (_localView.Valid)
                _localView.Forget();

            return;
        }

        if (!_localView.Due(now))
            return;

        SampleLocalView(now);
        ItemMarkerManager.RefreshSessionMarkVisibility();
    }

    /// <summary>
    /// Reads the local course node's zone (last entered zone as fallback) and dimension for NB visibility. Zone and dimension
    /// are enough even where no trigger fired, such as the spawn area.
    /// </summary>
    private static void SampleLocalView(float now)
    {
        int zoneId = SessionMarkVisibility.UnknownZone;
        int dimension = -1;

        try
        {
            Player.PlayerAgent agent = Player.PlayerManager.GetLocalPlayerAgent();
            if (agent != null)
            {
                AIG_CourseNode node = agent.CourseNode;
                LG_Zone zone = node != null ? node.m_zone : null;
                if (zone == null)
                {
                    try
                    {
                        zone = agent.m_lastEnteredZone;
                    }
                    catch (Exception)
                    {
                        zone = null;
                    }
                }

                // The agent's own dimension first, then the floor of the node it stands on, then the floor of its zone - the same
                // order the markers of this mod read it in, so both sides of the comparison describe the same floor.
                try
                {
                    var agentDimension = agent.Dimension;
                    if (agentDimension != null)
                        dimension = (int)agentDimension.DimensionIndex;
                }
                catch (Exception)
                {
                    dimension = -1;
                }

                if (dimension < 0)
                    dimension = SessionMarkScanner.DimensionIndex(node);
                if (dimension < 0)
                    dimension = SessionMarkScanner.DimensionIndex(zone);

                zoneId = zone != null ? zone.ID : SessionMarkVisibility.UnknownZone;
            }
        }
        catch (Exception)
        {
            zoneId = SessionMarkVisibility.UnknownZone;
            dimension = -1;
        }

        _localView.Sample(now, zoneId, dimension);
    }

    // ------------------------------------------------------------------ sharing

    /// <summary>
    /// Main-thread drain, called by the host every frame with the clock the host has already read: publishes the current
    /// random value when it changed, reads a few datagrams from this mod's own channel and applies the complete scans.
    /// Everything that writes a marker happens here, on the main thread - never on a network thread.
    /// <para>
    /// The whole body sits behind one question asked of managed state only - <em>what may this frame do at all</em> - which
    /// <see cref="SessionMarkFrameGate"/> answers from the cached game phase, the cached session answer and the cached peer
    /// set. Outside a level, and for as long as a checkpoint rollback is under way, the answer is "nothing": the menus, the
    /// party lobby, level generation and a rewind cost no native call at all - not even a session read. Inside a level the
    /// session read, the capability and the roster run on a fixed rhythm, and the P2P channel is only read while an installed
    /// peer is present and the empty-poll quota allows it. Nothing about who is addressed, the publish value, the roster
    /// contents or the gate's random value changes: it is the same work as before, still on the main thread and still
    /// bounded to <see cref="MaxReadsPerFrame"/> datagrams.
    /// </para>
    /// </summary>
    internal static void ProcessPending(float now)
    {
        if (!_initialized)
            return;

        try
        {
            // A command does not read the engine clock; it re-arms the rhythm with this value, so the feature keeps exactly
            // one clock read per frame.
            _frameNow = now;

            SessionMarkFrameWork work = FrameGate.Decide(
                now,
                _phase,
                _recallInProgress,
                SteamSessionMarkLink.InSession,
                NeedsPublish(),
                SteamSessionMarkLink.InstalledPeers,
                SteamSessionMarkLink.RosterEpoch);

            if (work == SessionMarkFrameWork.None)
                return;

            if ((work & SessionMarkFrameWork.ProbeScope) != 0)
            {
                // The one native read of this frame. A session that ended (lobby left, host gone, back to the menus) takes
                // this machine's published capability back on this transition, before anything is published or read.
                bool inSession = SteamSessionMarkLink.ProbeScope();
                FrameGate.NoteProbe(now, inSession);
                if (!inSession)
                    return;
            }
            else if (!SteamSessionMarkLink.InSession)
            {
                return;
            }

            if ((work & SessionMarkFrameWork.Publish) != 0)
                PublishCapability();

            if ((work & SessionMarkFrameWork.RefreshRoster) != 0)
                SteamSessionMarkLink.RefreshRoster();

            if ((work & SessionMarkFrameWork.Poll) == 0 || (!SessionMarkScanner.SceneReady && !_warmupFailed))
                return;

            if (Incoming.Count > 0)
                Incoming.Clear();

            int completed = Dispatch.Poll(Link, SteamSessionMarkLink.Peers, IncomingSink, MaxReadsPerFrame);
            FrameGate.NotePoll(now, completed > 0);
            for (int index = 0; index < Incoming.Count; index++)
                Apply(Incoming[index]);
        }
        catch (Exception exception)
        {
            ReportReadFailure(exception);
        }
    }

    /// <summary>
    /// Applies one complete scan a teammate sent. No output of any kind: no chat line, no terminal line, no HUD. An entry
    /// whose instance no longer exists - or whose identity cannot be confirmed - is dropped instead of leaving a ghost, and
    /// it is dropped on its own, never taking the other entries of the same scan down with it.
    /// </summary>
    private static void Apply(SessionMarkBatch batch)
    {
        if (batch == null || batch.Items.Count == 0)
            return;

        if (!InLevelNow())
            return;

        // The four outcomes of one entry are counted apart: already known (a repeated packet), matched no marker, matched a
        // marker that cannot be lit right now, and applied. The item/facility split of the applied ones is what shows
        // whether item entries arrived at all.
        int applied = 0;
        int unresolved = 0;
        int duplicate = 0;
        int unmarkable = 0;
        int itemMarkers = 0;
        int facilityMarkers = 0;
        int pickupReceived = 0;
        int pickupApplied = 0;
        List<ItemMarkerBase> snapshot = ItemMarkerManager.SnapshotMarkers();
        for (int index = 0; index < batch.Items.Count; index++)
        {
            SessionMarkItem item = batch.Items[index];
            bool isPickupReplicator = item.Kind == SessionMarkIdentityKind.PickupReplicator;
            if (isPickupReplicator)
                pickupReceived++;

            // One entry that cannot be applied - a dead handle, an unreadable instance - is dropped on its own; the rest of
            // the batch is still applied.
            try
            {
                // The random value of this machine is the gate, and it was already checked when the datagram was read:
                // SessionMarkDispatch refuses any packet that does not echo the value this machine published, and a rollback,
                // a new run, -R and a rejoin all renew it. Comparing the store's own run token with itself would be a test that
                // can never fail, so it is deliberately not written here.
                if (!Store.AddReceived(item))
                {
                    // The entry is already in this run's store: a repeated packet (or a second copy of the same scan). It
                    // is counted instead of vanishing, so "applied=0 unresolved=0" can never mean "duplicates" by accident.
                    duplicate++;
                    continue;
                }

                if (!SessionMarkScanner.TryResolve(item, out ItemMarkerBase marker, snapshot))
                {
                    unresolved++;
                    Store.Remove(item.Id);
                    continue;
                }

                if (!IsMarkableHere(marker))
                {
                    // The same rule as a local scan: a facility this machine reports as used up or defunct is not lit, and the
                    // entry is dropped on its own so it cannot linger as a "mark" that never appears. Every other entry of the
                    // same batch is applied. It is counted apart from "unresolved": the entry did match a marker, the marker
                    // just cannot be lit right now.
                    unmarkable++;
                    Store.Remove(item.Id);
                    continue;
                }

                Highlight(marker, item, IsOtherZoneFacility(marker, item));
                applied++;
                if (isPickupReplicator)
                    pickupApplied++;
                if (marker.SessionMarkItemSource != null)
                    itemMarkers++;
                else
                    facilityMarkers++;
            }
            catch (Exception exception)
            {
                Store.Remove(item.Id);
                ReportReadFailure(exception);
            }
        }

        if (_receiveReceipts++ < 8)
            Logs.LogInfo($"[NB] receive: entries={batch.Items.Count} applied={applied} unresolved={unresolved} "
                + $"duplicate={duplicate} unmarkable={unmarkable} items={itemMarkers} facilities={facilityMarkers} "
                + $"pickupApplied/Received={pickupApplied}/{pickupReceived}");
    }

    /// <summary>
    /// Whether a marker resolved for an incoming entry may be lit here: a live marker whose game state still offers it.
    /// Read defensively - one dead handle cannot take down the rest of the batch.
    /// </summary>
    private static bool IsMarkableHere(ItemMarkerBase marker)
    {
        if (marker == null)
            return false;

        try
        {
            return SessionMarkVisibility.IsUsableTarget(marker.SessionMarkUsable);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// True when an incoming entry is a facility that lives in another zone than the local player's, i.e. a mark the
    /// sending machine queried explicitly. It is shown here right away (in this dimension, see
    /// <see cref="ItemMarkerBase.OnPlayerZoneChanged"/>). A loose item of another zone is never treated that way: item
    /// categories stay inside the issuing zone.
    /// </summary>
    private static bool IsOtherZoneFacility(ItemMarkerBase marker, in SessionMarkItem item)
    {
        if (marker == null || marker.SessionMarkItemSource != null)
            return false;

        int localZoneId = SessionMarkScanner.LocalZoneId();
        return localZoneId != SessionMarkVisibility.UnknownZone && item.ZoneId != localZoneId;
    }

    private static bool InLevelNow()
    {
        try
        {
            return PhaseOf(GameStateManager.CurrentStateName) == SessionMarkPhase.InLevel
                || _phase == SessionMarkPhase.InLevel
                || _phase == SessionMarkPhase.CaptureRecall;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ lifecycle

    /// <summary>
    /// A container opened: its child markers are normal discoveries from now on - that is the game event this mod already had,
    /// and it stays exactly as it is - so the session highlight ends and the same marker keeps its everyday display. The closed
    /// container no longer pulses: the pulse and the per-frame repaint it needed are gone, which is what removes the flicker and
    /// the extra native alpha write of every frame.
    /// </summary>
    internal static void OnContainerChanged(LG_ResourceContainer_Sync sync)
    {
        if (sync == null)
            return;

        try
        {
            ItemMarkerTag[] tags = sync.GetComponentsInChildren<ItemMarkerTag>(true);
            for (int index = 0; index < tags.Length; index++)
            {
                ItemMarkerBase marker = tags[index] != null ? tags[index].ItemMarker : null;
                if (marker == null)
                    continue;

                // The discovery setter already re-evaluates this marker, and ending the session mark re-evaluates it again only
                // when that state really changed - so the reveal of an opened box is written once, not three times.
                marker.IsDiscovered = true;
                marker.SetSessionHighlight(false);
            }
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Whether an incoming Steam P2P session request may be answered right now (inside a live level, not rewinding).</summary>
    internal static bool AcceptsSessionRequests() => ItemMarkerProMax.Plugin.MarkersEnabled && _phase == SessionMarkPhase.InLevel && !_recallInProgress;

    private static void OnResetSession() => BeginExpedition();

    private static void OnGameStateChanged(eGameStateName previous, eGameStateName next)
    {
        SessionMarkPhase before = PhaseOf(previous);
        SessionMarkPhase after = PhaseOf(next);
        _phase = after;
        _postGeneration = next is eGameStateName.ReadyToStopElevatorRide or eGameStateName.StopElevatorRide or eGameStateName.ReadyToStartLevel;
        if (after is SessionMarkPhase.Result or SessionMarkPhase.LevelEnd)
            _recallInProgress = false;

        SessionMarkTransition transition = SessionMarkLifecycle.Transition(before, after, _recallInProgress);
        if (transition == SessionMarkTransition.EndExpedition)
        {
            BeginExpedition();
            OnLeftLevel();
            return;
        }

        if (transition == SessionMarkTransition.Rotate)
        {
            // The warmup belongs to this level already; rotating the wire nonce must not discard it.
            RotateNonce();
        }

        if (before == SessionMarkPhase.InLevel && after != SessionMarkPhase.InLevel)
            OnLeftLevel();
    }

    /// <summary>
    /// The one cleanup a level exit needs, run once per transition instead of on every frame of the menu that follows: the
    /// session is re-read a single time here and - only if this machine is really no longer in it - the published capability
    /// is taken back (invalidated first, see <see cref="SteamSessionMarkLink.Withdraw"/>) and the peer snapshot dropped.
    /// Nothing is sent, nothing is retried and no marker changes. When the player is still in the party, the published value
    /// stays: this machine is still a member of that lobby and will address the same peers in the next level. A checkpoint
    /// rewind is not a level exit and is left completely alone - that path is the recall events' business.
    /// </summary>
    private static void OnLeftLevel()
    {
        if (_recallInProgress || _phase == SessionMarkPhase.CaptureRecall)
            return;

        try
        {
            bool inSession = SteamSessionMarkLink.ProbeScope();
            FrameGate.NoteForcedProbe(_frameNow, inSession);

            if (!inSession)
                return;

            SteamSessionMarkLink.ForgetRoster();
        }
        catch (Exception exception)
        {
            ReportReadFailure(exception);
        }
    }

    private static void OnBufferCommand(pBufferCommand command)
    {
        if (command.operation == eBufferOperationType.StoreGameState)
        {
            // Captured now, re-validated against the instances that really exist when the checkpoint is recalled.
            Store.Capture((int)command.type, null);
            return;
        }

        // JoinedHub and DropIn also issue StartReceive but need not call OnRecallDone.
        if (SessionMarkLifecycle.StartsRecall(command.operation == eBufferOperationType.RecallGameState,
                command.operation == eBufferOperationType.StartReceive && command.type == eBufferType.Checkpoint))
        {
            // Stop accepting scans while the checkpoint is being restored.
            _recallInProgress = true;
            Dispatch.DropPending();
        }
    }

    private static void OnRecallComplete(eBufferType bufferType)
    {
        _recallInProgress = false;

        SessionMarkItem[] captured = Store.Recall((int)bufferType);

        // The rollback rewound the game to a state that either had our marks or did not. With a snapshot, exactly that
        // snapshot comes back; without one, the current marks never existed in the state the game just restored.
        Store.Clear();
        ItemMarkerManager.ClearSessionHighlights();
        Dispatch.DropPending();
        RotateNonce();

        // The rollback rebuilt the instances of this level, so the one sweep the scan cached for it no longer describes the
        // scene: whatever the rollback restores - a snapshot, an empty snapshot, none at all - the next command has to walk
        // the level again. The invalidation is stated here, on the rollback event itself, instead of being left to a later
        // phase transition: a rollback that ends where it started produces no transition at all, and the marks of a rebuilt
        // level must not be skipped just because the previous sweep still answered. Only the sweep is dropped - the local
        // ordinals this level's container items are identified by are exactly what the restore below still needs
        // (see SessionMarkScanner.InvalidateSceneSweep).
        SessionMarkScanner.InvalidateSceneSweep();

        // The rollback rewound the player as well: the sample the session layer compared with belongs to the state the game
        // just discarded, so the next frame takes a new one instead of answering from it.
        _localView.Forget();

        if (!SessionMarkLifecycle.RollbackRestores(captured != null))
            return;

        for (int index = 0; index < captured.Length; index++)
        {
            SessionMarkItem item = captured[index];

            // A checkpoint restores entry by entry: one that no longer resolves - an item that was picked up, an instance
            // the level rebuilt elsewhere, an ambiguous answer - is dropped on its own instead of taking the snapshot with
            // it, and no other entry is ever matched to a lookalike.
            try
            {
                if (!SessionMarkScanner.TryResolve(item, out ItemMarkerBase marker))
                    continue;

                if (Store.ReceivedAtCapture((int)bufferType, item.Id)) Store.AddReceived(item);
                else Store.Add(item);
                // A facility that was marked by an explicit other-zone query keeps that meaning across the rollback: the
                // entry itself is the same one, so it is restored the same way a received entry is applied.
                Highlight(marker, item, IsOtherZoneFacility(marker, item));
            }
            catch (Exception exception)
            {
                ReportReadFailure(exception);
            }
        }
    }

    /// <summary>
    /// Starts a new run: every mark, every captured checkpoint, the pending packets, the duplicate table and the flash
    /// state are dropped, and a fresh random value is taken, so a packet or a checkpoint of the previous run can never
    /// light anything up again - even when the level, the zone numbers and the node ids are identical.
    /// <para>
    /// Everything the scan keeps per level goes with them: this machine's own ordinals inside the level's containers and
    /// the instances that refused a marker there. A native handle or an instance id of the previous level must never
    /// answer for an object of this one.
    /// </para>
    /// </summary>
    private static void BeginExpedition()
    {
        Store.BeginSession(CurrentRunToken());
        _recallInProgress = false;
        _factoryBuilt = false;
        _warmupFailed = false;
        _shareReceipts = 0;
        _receiveReceipts = 0;
        // A new run is a new player placement: nothing of the previous one may answer for the next.
        _localView.Forget();
        Dispatch.DropPending();
        RotateNonce();
        ItemMarkerManager.ClearSessionHighlights();
        SessionMarkScanner.ForgetPerLevelState();
    }

    /// <summary>
    /// Takes a fresh random value, which is what invalidates everything sent before it. It deliberately does not publish and
    /// reads nothing: a rotation happens at load, on a new expedition, on a rollback, on a rejoin and on -R, and several of
    /// those happen while this machine is in no Steam session at all. The value reaches the wire on the next drain that has a
    /// live session (<see cref="PublishCapability"/>), and <see cref="SteamSessionMarkLink.Publish"/> writes only when the
    /// value or the lobby really changed - so the semantics are one publish per rotation and per lobby, without any Steam
    /// call happening from a lifecycle callback.
    /// </summary>
    private static void RotateNonce()
    {
        Dispatch.Rotate();
    }

    /// <summary>
    /// Whether the value this machine stands behind is not the one already written into the lobby it is in now, i.e. whether
    /// the next allowed publish frame has anything to do at all. Three integer comparisons through
    /// <see cref="SteamSessionMarkLink.NeedsPublish"/>; no string, no native call.
    /// </summary>
    private static bool NeedsPublish()
        => Dispatch.LocalNonce != 0UL && SteamSessionMarkLink.NeedsPublish(Dispatch.LocalNonce);

    /// <summary>
    /// Offers the current random value to the transport. Only reachable from a frame the gate let through (or from a command,
    /// which forces the session read first), so this is the first and only place the mod resolves its own Steam id - never a
    /// lifecycle callback and never a frame in the menus. The transport itself writes nothing while the lobby, the account
    /// and the random value are unchanged.
    /// </summary>
    private static void PublishCapability()
    {
        try
        {
            if (Dispatch.LocalId == 0UL)
                Dispatch.LocalId = LocalSteamId();

            if (Dispatch.LocalId != 0UL && Dispatch.LocalNonce != 0UL)
                SteamSessionMarkLink.Publish(Dispatch.LocalNonce);
        }
        catch (Exception exception)
        {
            ReportReadFailure(exception);
        }
    }

    private static ulong LocalSteamId()
    {
        try
        {
            return Steamworks.SteamUser.GetSteamID().m_SteamID;
        }
        catch (Exception)
        {
            return 0UL;
        }
    }

    /// <summary>
    /// Identity of the current run. It is the session the game reports, which every machine of the session sees the same
    /// way and which is used as the store's run token. It is explicitly <em>not</em> the security gate: that is the random
    /// value above, which this machine chooses and renews, and which a packet has to echo.
    /// </summary>
    private static ulong CurrentRunToken()
    {
        try
        {
            SNet_SessionHub hub = SNet.SessionHub;
            if (hub == null)
                return 1UL;

            uint id = (uint)hub.SessionID;
            return id == 0U ? 1UL : id;
        }
        catch (Exception)
        {
            return 1UL;
        }
    }

    private static SessionMarkPhase PhaseOf(eGameStateName state)
    {
        switch (state)
        {
            case eGameStateName.InLevel:
            case eGameStateName.Slim:
                return SessionMarkPhase.InLevel;
            case eGameStateName.Generating:
            case eGameStateName.ReadyToStopElevatorRide:
            case eGameStateName.StopElevatorRide:
            case eGameStateName.ReadyToStartLevel:
                return SessionMarkPhase.Loading;
            case eGameStateName.AfterLevel:
                return SessionMarkPhase.LevelEnd;
            case eGameStateName.CaptureRecall:
                return SessionMarkPhase.CaptureRecall;
            case eGameStateName.ExpeditionSuccess:
            case eGameStateName.ExpeditionFail:
            case eGameStateName.ExpeditionAbort:
                return SessionMarkPhase.Result;
            default:
                return SessionMarkPhase.Outside;
        }
    }

    private static void ReportReadFailure(Exception exception)
    {
        if (_readFailureLogged)
            return;

        _readFailureLogged = true;
        Logs.LogWarning("A session-mark operation failed and was skipped; the markers that were already placed stay as they "
            + "are. This line is written once per session: " + exception.Message);
    }
}

// ---------------------------------------------------------------------- patches
// One entry point per line source. Each prefix consumes only an exact command token, so ordinary chat, another terminal
// command and a message that merely starts with the letters do not reach the runtime at all.

/// <summary>
/// The terminal intercepts the raw input line, before the game resolves it into a command. <c>ReceiveCommand</c> would be
/// the wrong place: the game only calls it for a command it already found in <c>m_commandsPerString</c>, and this command is
/// not registered there, so a prefix on it would never run and the player would just see "unknown command".
/// </summary>
[HarmonyPatch(typeof(LG_ComputerTerminalCommandInterpreter), nameof(LG_ComputerTerminalCommandInterpreter.EvaluateInput))]
internal static class SessionMarkTerminalInputPatch
{
    private static bool Prefix(LG_ComputerTerminalCommandInterpreter __instance, string inputString)
        => !ItemMarkerProMax.Plugin.MarkersEnabled || !SessionMarkRuntime.TryHandleTerminal(__instance, inputString);
}

/// <summary>
/// The local chat send. Consuming this call is the whole point: the line is executed here and never becomes a chat message,
/// so no teammate ever receives it and nothing can be executed twice.
/// </summary>
[HarmonyPatch(typeof(PlayerChatManager), nameof(PlayerChatManager.WantToSentTextMessage))]
internal static class SessionMarkChatCommandPatch
{
    private static bool Prefix(Player.PlayerAgent fromPlayer, string message, Player.PlayerAgent toPlayer)
        => !ItemMarkerProMax.Plugin.MarkersEnabled || !SessionMarkRuntime.TryHandleChat(fromPlayer, message, toPlayer);
}

// There is deliberately no patch on an incoming chat line any more. Consuming somebody else's chat text was the one place
// where this mod could change what another player said: a client that does not run this mod, or that simply typed
// "/NB …" as text, had that message disappear here. The local send prefix above is enough - a line this machine sends
// never leaves it - and a line another machine sent is ordinary chat, displayed exactly as the game delivered it.

/// <summary>
/// A container opened. Its child markers become normal discoveries (that is what the mod already did), so the session
/// highlight and the flash end here and the same marker keeps its everyday display.
/// </summary>
[HarmonyPatch(typeof(LG_ResourceContainer_Sync), nameof(LG_ResourceContainer_Sync.OnStateChange))]
internal static class SessionMarkContainerOpenPatch
{
    private static void Postfix(LG_ResourceContainer_Sync __instance, pResourceContainerItemState newState)
    {
        if (newState.status == eResourceContainerStatus.Open)
            SessionMarkRuntime.OnContainerChanged(__instance);
    }
}
