using System.Diagnostics;
using AIGraph;
using GameData;
using Hikaria.ItemMarker.Framework;
using Hikaria.ItemMarker.Handlers;
using Hikaria.ItemMarker.Handlers.Markers;
using Hikaria.ItemMarker.Managers;
using Il2CppInterop.Runtime;
using LevelGeneration;
using Player;
using UnityEngine;

namespace Hikaria.ItemMarker.SessionMarks;

/// <summary>
/// The event-maintained index of every hostable instance of the current level. Native lifecycle hooks (item spawn/setup,
/// replication spawn/despawn, container add/remove, item placed/picked-up/despawn, facility setup through marker
/// registration) register/unregister one entry in O(1); no callback creates a marker or edits a native table. The bounded
/// per-frame <see cref="Tick"/> backfills from native lists (registered markers, <c>Builder.CurrentFloor.allZones</c> and
/// dimension layers, <c>AIG_CourseNode.s_allNodes</c>, zone terminal lists,
/// <c>ItemReplicationManager.Current.m_SNetReplicationManager_Item.m_replicators</c> and an incremental container queue)
/// and hosts missing markers within a small time budget. Unavailable native entries are retried on a throttled slow
/// cadence instead of locking a phase forever; the command path only reads what this bounded work registered. Nothing
/// here calls <c>FindObjectsOfType</c>.
/// </summary>
internal static class SessionMarkIndex
{
    private const double SliceBudgetMilliseconds = 1.5;
    private const int MaxHostsPerSlice = 4;
    private const int MaxUnitsPerSlice = 32;
    private const int NativeProbeIntervalTicks = 10;
    private const int MaxNativeWaitProbes = 18;
    private const int SlowRetryIntervalTicks = 30;

    private sealed class HostRecord
    {
        internal Component Host;
        internal ItemMarkerBase Marker;
        internal IntPtr Pointer;
        internal int InstanceId;
        internal SessionMarkHostKind Kind;
        internal bool Available;
        internal bool HostQueued;
        internal bool SkipHost;
        internal bool SeenAmmoPositive;
        internal bool ContainerQueued;
        internal bool ContainerScanned;
    }

    private static readonly Dictionary<int, HostRecord>[] Records =
    {
        new(), new(), new(), new(), new(), new(), new(), new(),
    };
    private static readonly Queue<HostRecord> HostQueue = new();
    private static readonly Queue<HostRecord> ContainerQueue = new();
    private static readonly Queue<int> ZoneScanQueue = new();
    private static readonly HashSet<int> ZoneScanQueued = new();
    private static readonly Dictionary<int, LG_Zone> ZoneRecords = new();
    private static readonly Dictionary<int, IntPtr> ZoneScanned = new();
    private static readonly SessionMarkIndexLedger Ledger = new();
    private static readonly List<ItemMarkerBase> SeedMarkers = new();

    private static bool _started;
    private static bool _settledPass;
    private static bool _needsBackfill = true;
    private static bool _logWritten;
    private static bool _unreadyLogged;
    private static int _seedCursor;
    private static bool _zonesDone;
    private static int _zoneProbeCountdown;
    private static int _zoneWaitProbes;
    private static bool _zoneSourceMissing;
    private static IntPtr _allZonesPointer;
    private static int _allZonesCursor;
    private static IntPtr _dimensionsPointer;
    private static int _dimensionCursor;
    private static int _layerCursor;
    private static int _layerZoneCursor;
    private static IntPtr _nodePointer;
    private static int _nodeCursor;
    private static bool _replicationDone;
    private static int _replicationProbeCountdown;
    private static int _replicationWaitProbes;
    private static bool _replicationMissing;
    private static IntPtr _replicationListPointer;
    private static int _replicationIndex;
    private static int _maintenanceCountdown = SlowRetryIntervalTicks;
    private static bool _recoveryLogPending;

    internal static SessionMarkIndexLedger State => Ledger;
    internal static int PendingHosts => HostQueue.Count;
    /// <summary>
    /// Fully settled: the backfill pass finished, no host/container/zone work is queued, and every required native source
    /// resolved (a timed-out source keeps the throttled retry running and only settles once it becomes readable).
    /// Diagnostic ledger counters (per-entry stale-object exceptions, historical source timeouts) are deliberately not
    /// part of this answer so one bad object can never disable NB for the whole level.
    /// </summary>
    internal static bool Settled => _settledPass && PhasesComplete && !HasPendingWork;
    /// <summary>
    /// True while an optional native backfill source stayed unreadable until the probe budget ran out (or returned an
    /// empty zone set). The phase is complete and commands may use what is already registered, but the receipt stays
    /// honest (notReady) and Runtime shows a local degraded hint.
    /// </summary>
    internal static bool Degraded => _zoneSourceMissing || _replicationMissing;
    /// <summary>
    /// Operability gate for <c>Runtime.IndexReadyForCommand</c> (<c>Settled &amp;&amp; Ready &amp;&amp; PendingHosts == 0</c>).
    /// Unfinished phases block commands; a completed pass with a source-limited backfill stays operable (Degraded)
    /// instead of disabling NB for the level, while the ledger keeps the real diagnostic counters untouched.
    /// </summary>
    internal static bool Ready => Settled;
    private static bool PhasesComplete => _seedCursor >= SeedMarkers.Count && _zonesDone && _replicationDone && ZoneScanQueue.Count == 0;
    private static bool HasPendingWork => HostQueue.Count > 0 || ContainerQueue.Count > 0 || ZoneScanQueue.Count > 0;

    // ------------------------------------------------------------------ lifecycle

    internal static void ResetLevel()
    {
        for (int index = 0; index < Records.Length; index++)
            Records[index].Clear();
        HostQueue.Clear();
        ContainerQueue.Clear();
        ZoneScanQueue.Clear();
        ZoneScanQueued.Clear();
        ZoneRecords.Clear();
        ZoneScanned.Clear();
        SeedMarkers.Clear();
        Ledger.Reset();
        _started = false;
        _settledPass = false;
        _needsBackfill = true;
        _logWritten = false;
        _unreadyLogged = false;
        ResetBackfillProgress();
    }

    /// <summary>
    /// A rollback (or a rejoin) rebuilt or restored the objects of this level. Keep the live entries and ask the bounded
    /// backfill to walk the native sources again; local ordinals and unhostable answers stay the scanner's business.
    /// </summary>
    internal static void RequestBackfill()
    {
        PruneDead();
        _started = false;
        _settledPass = false;
        _needsBackfill = true;
        _logWritten = false;
        _unreadyLogged = false;
        ResetBackfillProgress();
        Ledger.BeginBackfill();
    }

    internal static void InvalidateForRollback() => RequestBackfill();

    private static void ResetBackfillProgress()
    {
        _seedCursor = 0;
        _zonesDone = false;
        _zoneProbeCountdown = 0;
        _zoneWaitProbes = 0;
        _zoneSourceMissing = false;
        _allZonesPointer = IntPtr.Zero;
        _allZonesCursor = 0;
        _dimensionsPointer = IntPtr.Zero;
        _dimensionCursor = 0;
        _layerCursor = 0;
        _layerZoneCursor = 0;
        _nodePointer = IntPtr.Zero;
        _nodeCursor = 0;
        _replicationDone = false;
        _replicationProbeCountdown = 0;
        _replicationWaitProbes = 0;
        _replicationMissing = false;
        _replicationListPointer = IntPtr.Zero;
        _replicationIndex = 0;
        _maintenanceCountdown = SlowRetryIntervalTicks;
        _recoveryLogPending = false;
        ContainerQueue.Clear();
        ZoneScanQueue.Clear();
        ZoneScanQueued.Clear();
        ZoneScanned.Clear();
        RequeueContainers();
        RequeueZones();
    }

    // ------------------------------------------------------------------ bounded per-frame work

    internal static void Tick(bool window, bool recallInProgress)
    {
        if (recallInProgress || !window)
            return;

        long started = Stopwatch.GetTimestamp();
        if (!_started || _needsBackfill)
            StartBackfill();

        if (_settledPass && _maintenanceCountdown > 0)
            _maintenanceCountdown--;
        bool maintenanceDue = _settledPass && _maintenanceCountdown <= 0;

        if (_settledPass && !maintenanceDue && PhasesComplete && HostQueue.Count == 0 && ContainerQueue.Count == 0)
            return;

        long deadline = started + (long)(SliceBudgetMilliseconds * Stopwatch.Frequency / 1000.0);
        int work = 0;
        bool settledNow = false;
        bool recoveredNow = false;
        try
        {
            if (maintenanceDue)
            {
                _maintenanceCountdown = SlowRetryIntervalTicks;
                AdvanceZones(deadline, true, out _);
                AdvanceReplication(deadline, true, out _);
                work++;
            }

            int processed = 0;
            bool zoneWaiting = false;
            bool replicationWaiting = false;
            while (processed < MaxUnitsPerSlice)
            {
                if (work > 0 && Stopwatch.GetTimestamp() >= deadline)
                    break;

                if (_seedCursor < SeedMarkers.Count)
                {
                    ItemMarkerBase marker = SeedMarkers[_seedCursor++];
                    if (marker != null)
                        OnMarkerRegistered(marker, marker.SessionMarkHost);
                    processed++;
                    work++;
                    continue;
                }

                if (!_zonesDone && !zoneWaiting)
                {
                    int done = AdvanceZones(deadline, false, out bool waiting);
                    processed += done;
                    work++;
                    if (waiting)
                        zoneWaiting = true;
                    continue;
                }

                if (ZoneScanQueue.Count > 0)
                {
                    processed += AdvanceZoneContents(deadline);
                    work++;
                    continue;
                }

                if (!_replicationDone && !replicationWaiting)
                {
                    int done = AdvanceReplication(deadline, false, out bool waiting);
                    processed += done;
                    work++;
                    if (waiting)
                        replicationWaiting = true;
                    continue;
                }

                if (ContainerQueue.Count > 0)
                {
                    processed += AdvanceContainers(deadline);
                    work++;
                    continue;
                }

                if (HostQueue.Count > 0)
                {
                    int hosted = DrainHostQueue(deadline);
                    processed += Math.Max(1, hosted);
                    work++;
                    continue;
                }

                break;
            }

            if (PhasesComplete && !HasPendingWork)
            {
                if (!_settledPass)
                {
                    CompletePass();
                    settledNow = true;
                }
                else if (_recoveryLogPending)
                {
                    _recoveryLogPending = false;
                    recoveredNow = true;
                }
            }
        }
        catch (Exception)
        {
            Ledger.NoteError();
        }
        Ledger.NoteSlice(Stopwatch.GetTimestamp() - started, work);
        if (settledNow || recoveredNow)
        {
            _logWritten = true;
            Logs.LogInfo(Ledger.Describe(HostQueue.Count, ZoneRecords.Count));
        }
    }

    private static void StartBackfill()
    {
        _started = true;
        _needsBackfill = false;
        _settledPass = false;
        _logWritten = false;
        _unreadyLogged = false;
        ResetBackfillProgress();
        SeedMarkers.Clear();
        SeedMarkers.AddRange(ItemMarkerManager.SnapshotMarkers());
        Ledger.BeginBackfill();
    }

    private static void CompletePass()
    {
        _settledPass = true;
        if (_zoneSourceMissing)
            Ledger.NoteNotReady();
        if (_replicationMissing)
            Ledger.NoteNotReady();
        Ledger.NoteSettled();
        _maintenanceCountdown = SlowRetryIntervalTicks;
    }

    /// <summary>Writes the current (not-ready) receipt once per backfill pass if a command runs before it settles.</summary>
    internal static void NoteCommandWhileUnready()
    {
        if (_settledPass || _logWritten || _unreadyLogged)
            return;
        _unreadyLogged = true;
        Logs.LogInfo(Ledger.Describe(HostQueue.Count, ZoneRecords.Count));
    }

    // ------------------------------------------------------------------ native zones / nodes

    private static int AdvanceZones(long deadline, bool maintenance, out bool waiting)
    {
        waiting = false;
        int processed = 0;
        try
        {
            if (!maintenance && _zoneProbeCountdown > 0)
            {
                _zoneProbeCountdown--;
                waiting = true;
                return 0;
            }

            LG_Floor floor = null;
            try { floor = Builder.CurrentFloor; }
            catch (Exception) { floor = null; }

            bool readable = false;
            bool complete = false;

            if (floor != null)
            {
                Il2CppSystem.Collections.Generic.List<LG_Zone> allZones = null;
                try { allZones = floor.allZones; }
                catch (Exception) { allZones = null; }
                if (allZones != null)
                {
                    readable = true;
                    processed += AdvanceZoneList(allZones, deadline, out complete);
                }
                else
                {
                    Il2CppSystem.Collections.Generic.List<Dimension> dimensions = null;
                    try { dimensions = floor.m_dimensions; }
                    catch (Exception) { dimensions = null; }
                    if (dimensions != null)
                    {
                        readable = true;
                        processed += AdvanceDimensionLayers(dimensions, deadline, out complete);
                    }
                }
            }

            if (!readable)
            {
                Il2CppSystem.Collections.Generic.List<AIG_CourseNode> nodes = null;
                try { nodes = AIG_CourseNode.s_allNodes; }
                catch (Exception) { nodes = null; }
                if (nodes != null)
                {
                    readable = true;
                    processed += AdvanceNodeList(nodes, deadline, out complete);
                }
            }

            if (readable)
            {
                bool usable = complete && ZoneRecords.Count > 0;
                if (processed > 0 || usable)
                {
                    _zoneWaitProbes = 0;
                    if (_zoneSourceMissing)
                    {
                        _zoneSourceMissing = false;
                        _recoveryLogPending = true;
                    }
                }
                if (usable)
                {
                    _zonesDone = true;
                    return processed;
                }
                if (!maintenance)
                {
                    if (processed == 0)
                    {
                        _zoneProbeCountdown = NativeProbeIntervalTicks;
                        _zoneWaitProbes++;
                        if (_zoneWaitProbes >= MaxNativeWaitProbes)
                        {
                            _zoneSourceMissing = true;
                            _zonesDone = true;
                        }
                        else
                        {
                            waiting = true;
                        }
                    }
                }
                else
                {
                    _zonesDone = usable;
                }
                return processed;
            }

            if (!maintenance)
            {
                _zoneProbeCountdown = NativeProbeIntervalTicks;
                _zoneWaitProbes++;
                if (_zoneWaitProbes >= MaxNativeWaitProbes)
                {
                    _zoneSourceMissing = true;
                    _zonesDone = true;
                }
                else
                {
                    waiting = true;
                }
            }
            return 0;
        }
        catch (Exception)
        {
            Ledger.NoteError();
            if (!maintenance)
                _zonesDone = true;
            return processed;
        }
    }

    private static int AdvanceZoneList(Il2CppSystem.Collections.Generic.List<LG_Zone> zones, long deadline, out bool complete)
    {
        int processed = 0;
        if (zones.Pointer != _allZonesPointer)
        {
            _allZonesPointer = zones.Pointer;
            _allZonesCursor = 0;
        }
        int count = zones.Count;
        if (_allZonesCursor > count)
            _allZonesCursor = 0;
        while (_allZonesCursor < count)
        {
            if (processed > 0 && (processed >= MaxUnitsPerSlice || Stopwatch.GetTimestamp() >= deadline))
            {
                complete = false;
                return processed;
            }
            LG_Zone zone = zones[_allZonesCursor++];
            if (zone != null)
                NoteZone(zone);
            processed++;
        }
        complete = _allZonesCursor >= count;
        return processed;
    }

    private static int AdvanceDimensionLayers(
        Il2CppSystem.Collections.Generic.List<Dimension> dimensions,
        long deadline,
        out bool complete)
    {
        int processed = 0;
        if (dimensions.Pointer != _dimensionsPointer)
        {
            _dimensionsPointer = dimensions.Pointer;
            _dimensionCursor = 0;
            _layerCursor = 0;
            _layerZoneCursor = 0;
        }
        int dimensionCount = dimensions.Count;
        if (_dimensionCursor > dimensionCount)
            ResetDimensionCursors();
        while (_dimensionCursor < dimensionCount)
        {
            if (processed > 0 && (processed >= MaxUnitsPerSlice || Stopwatch.GetTimestamp() >= deadline))
            {
                complete = false;
                return processed;
            }
            Dimension dimension = dimensions[_dimensionCursor];
            if (dimension == null)
            {
                _dimensionCursor++;
                _layerCursor = 0;
                _layerZoneCursor = 0;
                processed++;
                continue;
            }
            Il2CppSystem.Collections.Generic.List<LG_Layer> layers = null;
            try { layers = dimension.Layers; }
            catch (Exception) { layers = null; }
            if (layers == null)
            {
                _dimensionCursor++;
                _layerCursor = 0;
                _layerZoneCursor = 0;
                processed++;
                continue;
            }
            int layerCount = layers.Count;
            if (_layerCursor > layerCount)
            {
                _layerCursor = 0;
                _layerZoneCursor = 0;
            }
            while (_layerCursor < layerCount)
            {
                if (processed > 0 && (processed >= MaxUnitsPerSlice || Stopwatch.GetTimestamp() >= deadline))
                {
                    complete = false;
                    return processed;
                }
                LG_Layer layer = layers[_layerCursor];
                if (layer == null)
                {
                    _layerCursor++;
                    _layerZoneCursor = 0;
                    processed++;
                    continue;
                }
                Il2CppSystem.Collections.Generic.List<LG_Zone> zones = null;
                try { zones = layer.m_zones; }
                catch (Exception) { zones = null; }
                if (zones == null)
                {
                    _layerCursor++;
                    _layerZoneCursor = 0;
                    processed++;
                    continue;
                }
                int zoneCount = zones.Count;
                if (_layerZoneCursor > zoneCount)
                    _layerZoneCursor = 0;
                while (_layerZoneCursor < zoneCount)
                {
                    if (processed > 0 && (processed >= MaxUnitsPerSlice || Stopwatch.GetTimestamp() >= deadline))
                    {
                        complete = false;
                        return processed;
                    }
                    LG_Zone zone = zones[_layerZoneCursor++];
                    if (zone != null)
                        NoteZone(zone);
                    processed++;
                }
                if (_layerZoneCursor >= zoneCount)
                {
                    _layerCursor++;
                    _layerZoneCursor = 0;
                }
            }
            if (_layerCursor >= layerCount)
            {
                _dimensionCursor++;
                _layerCursor = 0;
                _layerZoneCursor = 0;
            }
        }
        complete = _dimensionCursor >= dimensionCount;
        return processed;
    }

    private static void ResetDimensionCursors()
    {
        _dimensionCursor = 0;
        _layerCursor = 0;
        _layerZoneCursor = 0;
    }

    private static int AdvanceNodeList(Il2CppSystem.Collections.Generic.List<AIG_CourseNode> nodes, long deadline, out bool complete)
    {
        int processed = 0;
        if (nodes.Pointer != _nodePointer)
        {
            _nodePointer = nodes.Pointer;
            _nodeCursor = 0;
        }
        int count = nodes.Count;
        if (_nodeCursor > count)
            _nodeCursor = 0;
        while (_nodeCursor < count)
        {
            if (processed > 0 && (processed >= MaxUnitsPerSlice || Stopwatch.GetTimestamp() >= deadline))
            {
                complete = false;
                return processed;
            }
            AIG_CourseNode node = nodes[_nodeCursor++];
            if (node != null)
            {
                try
                {
                    LG_Zone zone = node.m_zone;
                    if (zone != null)
                        NoteZone(zone);
                }
                catch (Exception)
                {
                }
            }
            processed++;
        }
        complete = _nodeCursor >= count;
        return processed;
    }

    private static int AdvanceZoneContents(long deadline)
    {
        int processed = 0;
        int examined = 0;
        while (ZoneScanQueue.Count > 0)
        {
            if (examined > 0 && (examined >= MaxUnitsPerSlice || processed >= MaxUnitsPerSlice || Stopwatch.GetTimestamp() >= deadline))
                return processed;
            int id = ZoneScanQueue.Dequeue();
            ZoneScanQueued.Remove(id);
            examined++;
            if (!ZoneRecords.TryGetValue(id, out LG_Zone zone) || zone == null)
                continue;
            try
            {
                IntPtr pointer = zone.Pointer;
                if (ZoneScanned.TryGetValue(id, out IntPtr scanned) && scanned == pointer)
                    continue;
                ReadZoneContents(zone);
                ZoneScanned[id] = pointer;
                processed++;
            }
            catch (Exception)
            {
                Ledger.NoteError();
            }
        }
        return processed;
    }

    private static void ReadZoneContents(LG_Zone zone)
    {
        try
        {
            Il2CppSystem.Collections.Generic.List<LG_ComputerTerminal> terminals = zone.TerminalsSpawnedInZone;
            if (terminals != null)
            {
                int count = terminals.Count;
                for (int index = 0; index < count; index++)
                {
                    LG_ComputerTerminal terminal = terminals[index];
                    if (terminal == null)
                        continue;
                    RegisterHost(terminal, SessionMarkHostKind.ComputerTerminal, SessionMarkIndexSource.Setup, true);
                    NoteZoneOfHost(terminal, SessionMarkHostKind.ComputerTerminal, null);
                }
            }
        }
        catch (Exception)
        {
        }
        try
        {
            Il2CppSystem.Collections.Generic.List<LG_Zone> children = zone.GeographicalChildZones;
            if (children != null)
            {
                int count = children.Count;
                for (int index = 0; index < count; index++)
                {
                    LG_Zone child = children[index];
                    if (child != null)
                        NoteZone(child);
                }
            }
        }
        catch (Exception)
        {
        }
    }

    // ------------------------------------------------------------------ replication

    private static int AdvanceReplication(long deadline, bool maintenance, out bool waiting)
    {
        waiting = false;
        int processed = 0;
        try
        {
            if (!maintenance && _replicationProbeCountdown > 0)
            {
                _replicationProbeCountdown--;
                waiting = true;
                return 0;
            }

            ItemReplicationManager manager = null;
            try { manager = ItemReplicationManager.Current; }
            catch (Exception) { manager = null; }
            SNet_ReplicationManager_Item itemManager = null;
            if (manager != null)
            {
                try { itemManager = manager.m_SNetReplicationManager_Item; }
                catch (Exception) { itemManager = null; }
            }
            var replicators = itemManager != null ? itemManager.m_replicators : null;
            if (replicators == null)
            {
                if (!maintenance)
                {
                    _replicationProbeCountdown = NativeProbeIntervalTicks;
                    _replicationWaitProbes++;
                    if (_replicationWaitProbes >= MaxNativeWaitProbes)
                    {
                        _replicationMissing = true;
                        _replicationDone = true;
                    }
                    else
                    {
                        waiting = true;
                    }
                }
                return 0;
            }

            _replicationWaitProbes = 0;
            if (_replicationMissing)
            {
                _replicationMissing = false;
                _recoveryLogPending = true;
            }
            if (replicators.Pointer != _replicationListPointer)
            {
                _replicationListPointer = replicators.Pointer;
                _replicationIndex = 0;
            }
            int count = replicators.Count;
            if (_replicationIndex > count)
                _replicationIndex = 0;
            while (_replicationIndex < count)
            {
                if (processed > 0 && (processed >= MaxUnitsPerSlice || Stopwatch.GetTimestamp() >= deadline))
                    break;
                ItemReplicator replicator = replicators[_replicationIndex++];
                if (replicator != null)
                    OnReplicatedSpawn(replicator);
                processed++;
            }
            bool complete = _replicationIndex >= count;
            if (complete)
                _replicationDone = true;
            else if (maintenance)
                _replicationDone = false;
            return processed;
        }
        catch (Exception)
        {
            Ledger.NoteError();
            if (!maintenance)
                _replicationDone = true;
            return processed;
        }
    }

    // ------------------------------------------------------------------ containers

    private static int AdvanceContainers(long deadline)
    {
        int processed = 0;
        int examined = 0;
        while (ContainerQueue.Count > 0)
        {
            if (examined > 0 && (examined >= MaxUnitsPerSlice || processed >= MaxUnitsPerSlice || Stopwatch.GetTimestamp() >= deadline))
                return processed;
            HostRecord record = ContainerQueue.Dequeue();
            examined++;
            if (record == null)
                continue;
            record.ContainerQueued = false;
            if (!Records[(int)SessionMarkHostKind.ResourceContainer].TryGetValue(record.InstanceId, out HostRecord current)
                || !ReferenceEquals(current, record))
                continue;
            Component host = record.Host;
            if (host == null)
            {
                RemoveRecord(record);
                continue;
            }
            try
            {
                LG_ResourceContainer_Storage storage = host.TryCast<LG_ResourceContainer_Storage>();
                if (storage == null)
                {
                    record.ContainerScanned = true;
                    continue;
                }
                NoteZoneOfHost(storage, SessionMarkHostKind.ResourceContainer, record.Marker);
                processed += RegisterContainerItems(storage);
                record.ContainerScanned = true;
            }
            catch (Exception)
            {
                Ledger.NoteError();
                record.ContainerScanned = true;
            }
        }
        return processed;
    }

    private static int RegisterContainerItems(LG_ResourceContainer_Storage storage)
    {
        if (storage == null)
            return 0;

        int processed = 0;
        try
        {
            // The container's own hierarchy is the known storage (including its serialized StorageSlot align transforms);
            // this never searches the scene.
            ItemInLevel[] items = storage.GetComponentsInChildren<ItemInLevel>(true);
            for (int index = 0; index < items.Length; index++)
            {
                ItemInLevel item = items[index];
                if (item == null)
                    continue;
                RegisterItemHost(item, SessionMarkIndexSource.Container);
                processed++;
            }
        }
        catch (Exception)
        {
            Ledger.NoteError();
        }
        return processed;
    }

    private static void EnqueueContainer(HostRecord record)
    {
        if (record == null || record.Kind != SessionMarkHostKind.ResourceContainer || record.ContainerQueued || record.Host == null)
            return;
        record.ContainerQueued = true;
        ContainerQueue.Enqueue(record);
    }

    private static void RequeueContainers()
    {
        foreach (KeyValuePair<int, HostRecord> pair in Records[(int)SessionMarkHostKind.ResourceContainer])
        {
            HostRecord record = pair.Value;
            if (record == null || record.Host == null)
                continue;
            record.ContainerScanned = false;
            record.ContainerQueued = false;
            EnqueueContainer(record);
        }
    }

    private static void RequeueZones()
    {
        foreach (KeyValuePair<int, LG_Zone> pair in ZoneRecords)
        {
            if (pair.Value == null)
                continue;
            if (ZoneScanQueued.Add(pair.Key))
                ZoneScanQueue.Enqueue(pair.Key);
        }
    }

    // ------------------------------------------------------------------ host queue

    private static int DrainHostQueue(long deadline)
    {
        int done = 0;
        int examined = 0;
        while (HostQueue.Count > 0)
        {
            if (examined > 0 && (done >= MaxHostsPerSlice || examined >= MaxUnitsPerSlice || Stopwatch.GetTimestamp() >= deadline))
                break;

            HostRecord record = HostQueue.Dequeue();
            if (record == null)
                continue;
            record.HostQueued = false;
            examined++;
            if (!Records[(int)record.Kind].TryGetValue(record.InstanceId, out HostRecord current) || !ReferenceEquals(current, record))
                continue;
            if (record.Marker != null || record.SkipHost)
                continue;

            if (TryHost(record))
                done++;
            else if (record.Host == null)
                RemoveRecord(record);
        }
        return done;
    }

    private static bool TryHost(HostRecord record)
    {
        Component host = record.Host;
        if (host == null)
            return false;

        try
        {
            NoteZoneOfHost(host, record.Kind, null);
            if (record.Kind == SessionMarkHostKind.SecurityDoor && host.GetComponent<LG_SecurityDoor_Locks_Marker>() != null)
            {
                record.SkipHost = true;
                return false;
            }

            switch (record.Kind)
            {
                case SessionMarkHostKind.Item:
                    SessionMarkScanner.Host<ItemInLevel_Marker>(host);
                    break;
                case SessionMarkHostKind.ComputerTerminal:
                    SessionMarkScanner.Host<LG_ComputerTerminal_Marker>(host);
                    break;
                case SessionMarkHostKind.HydrostasisUnit:
                    SessionMarkScanner.Host<LG_HSU_Marker>(host);
                    break;
                case SessionMarkHostKind.BulkheadController:
                    SessionMarkScanner.Host<LG_BulkheadDoorController_Marker>(host);
                    break;
                case SessionMarkHostKind.PowerGenerator:
                    SessionMarkScanner.Host<LG_PowerGenerator_Marker>(host);
                    break;
                case SessionMarkHostKind.ResourceContainer:
                    SessionMarkScanner.Host<LG_ResourceContainer_Storage_Marker>(host);
                    break;
                case SessionMarkHostKind.WeakDoor:
                    SessionMarkScanner.Host<LG_WeakDoor_Marker>(host);
                    break;
                case SessionMarkHostKind.SecurityDoor:
                    SessionMarkScanner.Host<LG_SecurityDoor_Marker>(host);
                    break;
                default:
                    return false;
            }

            ItemMarkerBase marker = host.GetComponent<ItemMarkerBase>();
            if (marker == null)
            {
                if (SessionMarkScanner.IsUnhostable(record.InstanceId))
                {
                    record.SkipHost = true;
                    SetAvailable(host, record.Kind, false);
                }
                return false;
            }
            record.Marker = marker;
            Ledger.NoteMarker(record.Kind, record.InstanceId, true);
            NoteZoneOfHost(host, record.Kind, marker);
            return true;
        }
        catch (Exception)
        {
            Ledger.NoteError();
            record.SkipHost = true;
            return false;
        }
    }

    // ------------------------------------------------------------------ native event entry points

    internal static void RegisterItem(ItemInLevel item, SessionMarkIndexSource source)
    {
        RegisterItemHost(item, source);
        RegisterContainerOf(item);
        NoteZoneOfHost(item, SessionMarkHostKind.Item, null);
    }

    internal static void OnItemSetup(ItemInLevel item) => RegisterItem(item, SessionMarkIndexSource.Spawn);

    internal static void OnItemPlaced(ItemInLevel item)
    {
        RegisterItemHost(item, SessionMarkIndexSource.Placement);
        RegisterContainerOf(item);
        NoteZoneOfHost(item, SessionMarkHostKind.Item, null);
    }

    internal static void OnItemPickedUp(ItemInLevel item) => SetAvailable(item, SessionMarkHostKind.Item, false);

    internal static void OnItemStateChanged(ItemInLevel item, ePickupItemStatus status)
    {
        if (item == null)
            return;
        try
        {
            ItemRecordSeen(item, out HostRecord record);
            bool seen = record != null && record.SeenAmmoPositive;
            bool available = EvaluateItemAvailability(item, status == ePickupItemStatus.PlacedInLevel, ref seen);
            if (record != null)
            {
                if (seen && !record.SeenAmmoPositive)
                    record.SeenAmmoPositive = true;
                SetAvailable(item, SessionMarkHostKind.Item, available);
            }
        }
        catch (Exception)
        {
            Ledger.NoteError();
        }
    }

    internal static void OnItemCustomData(ItemInLevel item, float ammo, int byteState)
    {
        if (item == null)
            return;
        try
        {
            bool placed = StatusPlacedInLevel(item);
            ItemRecordSeen(item, out HostRecord record);
            bool seen = record != null && record.SeenAmmoPositive;
            bool available = EvaluateItemContent(item, placed, ammo, byteState, ref seen);
            if (record != null)
            {
                if (seen && !record.SeenAmmoPositive)
                    record.SeenAmmoPositive = true;
                SetAvailable(item, SessionMarkHostKind.Item, available);
            }
        }
        catch (Exception)
        {
            Ledger.NoteError();
        }
    }

    internal static void OnItemDespawned(ItemInLevel item) => UnregisterHost(item, SessionMarkHostKind.Item);

    internal static void OnReplicatedSpawn(ItemReplicator replicator)
    {
        ItemInLevel item = ItemOf(replicator);
        if (item == null)
            return;
        RegisterItemHost(item, SessionMarkIndexSource.Replication);
        RegisterContainerOf(item);
        NoteZoneOfHost(item, SessionMarkHostKind.Item, null);
    }

    internal static void OnContainerItemAdded(LG_ResourceContainer_Storage storage, GameObject pickupGO)
    {
        if (storage != null)
        {
            RegisterHost(storage, SessionMarkHostKind.ResourceContainer, SessionMarkIndexSource.Container, true);
            NoteZoneOfHost(storage, SessionMarkHostKind.ResourceContainer, null);
        }
        ItemInLevel item = ItemIn(pickupGO);
        if (item != null)
        {
            RegisterItemHost(item, SessionMarkIndexSource.Container);
            NoteZoneOfHost(item, SessionMarkHostKind.Item, null);
        }
    }

    internal static void OnContainerItemRemoved(LG_ResourceContainer_Storage storage, GameObject pickupGO)
    {
        ItemInLevel item = ItemIn(pickupGO);
        if (item != null)
            SetAvailable(item, SessionMarkHostKind.Item, false);
    }

    internal static void OnContainerOpened(LG_ResourceContainer_Sync sync)
    {
        if (sync == null)
            return;
        try
        {
            NoteZoneOfHost(sync, SessionMarkHostKind.ResourceContainer, null);
            ItemInLevel[] items = sync.GetComponentsInChildren<ItemInLevel>(true);
            for (int index = 0; index < items.Length; index++)
            {
                ItemInLevel item = items[index];
                if (item != null)
                {
                    RegisterItemHost(item, SessionMarkIndexSource.Container);
                    NoteZoneOfHost(item, SessionMarkHostKind.Item, null);
                }
            }
        }
        catch (Exception)
        {
            Ledger.NoteError();
        }
    }

    /// <summary>Called by <see cref="ItemMarkerBase"/> once its setup completed (existing markers are the index too).</summary>
    internal static void OnMarkerRegistered(ItemMarkerBase marker, Component comp)
    {
        if (marker == null)
            return;
        try
        {
            Component source = comp != null ? comp : marker.SessionMarkHost;
            if (!TryClassifyMarker(marker, source, out Component host, out SessionMarkHostKind kind, out bool coveredByLocks))
                return;
            if (host == null)
                return;

            bool available = true;
            bool seen = false;
            if (kind == SessionMarkHostKind.Item)
            {
                ItemInLevel item = marker.SessionMarkItemSource;
                if (item == null)
                    item = host.TryCast<ItemInLevel>();
                if (item != null)
                {
                    ItemRecordSeen(item, out HostRecord existing);
                    seen = existing != null && existing.SeenAmmoPositive;
                    available = EvaluateItemAvailability(item, StatusPlacedInLevel(item), ref seen);
                }
                else
                {
                    available = false;
                }
            }
            RegisterHost(host, kind, SessionMarkIndexSource.Setup, available, seen);
            NoteZoneOfHost(host, kind, marker);
            if (!Records[(int)kind].TryGetValue(host.GetInstanceID(), out HostRecord record))
                return;
            if (record.Host == null || record.Pointer != host.Pointer)
                return;
            if (coveredByLocks)
                record.SkipHost = true;
            record.Marker = marker;
            Ledger.NoteMarker(kind, record.InstanceId, true);
        }
        catch (Exception)
        {
            Ledger.NoteError();
        }
    }

    internal static void OnMarkerDestroyed(ItemMarkerBase marker)
    {
        if (marker == null)
            return;
        try
        {
            HostRecord found = null;
            for (int kind = 0; kind < Records.Length && found == null; kind++)
            {
                foreach (HostRecord record in Records[kind].Values)
                {
                    if (!ReferenceEquals(record.Marker, marker))
                        continue;
                    found = record;
                    break;
                }
            }
            if (found == null)
                return;
            found.Marker = null;
            if (marker.SessionMarkHostRefused)
            {
                found.SkipHost = true;
                if (found.Host != null)
                    SetAvailable(found.Host, found.Kind, false);
            }
            Ledger.NoteMarker(found.Kind, found.InstanceId, false);
            if (found.Host == null)
                RemoveRecord(found);
        }
        catch (Exception)
        {
            Ledger.NoteError();
        }
    }

    /// <summary>
    /// Reads the item's live placement and content through the 1.5.3 availability policy instead of returning the last
    /// cached answer: a put-back, refused pickup or moved container heals on the very next question, and a genuine
    /// exhaustion / carry payload is still rejected. Only the queried item is read; the table is never re-scanned here.
    /// </summary>
    internal static bool IsItemAvailable(ItemInLevel item)
    {
        if (item == null)
            return false;
        try
        {
            ItemRecordSeen(item, out HostRecord record);
            bool seen = record != null && record.SeenAmmoPositive;
            bool available = EvaluateItemAvailability(item, StatusPlacedInLevel(item), ref seen);
            if (record != null)
            {
                if (seen && !record.SeenAmmoPositive)
                    record.SeenAmmoPositive = true;
                if (record.Available != available)
                {
                    record.Available = available;
                    Ledger.SetAvailable(SessionMarkHostKind.Item, record.InstanceId, available);
                }
            }
            return available;
        }
        catch (Exception)
        {
            return true;
        }
    }

    // ------------------------------------------------------------------ zones

    internal static void NoteZone(LG_Zone zone)
    {
        if (zone == null)
            return;
        try
        {
            int id = zone.GetInstanceID();
            IntPtr pointer = zone.Pointer;
            if (ZoneRecords.TryGetValue(id, out LG_Zone existing) && existing != null && existing.Pointer == pointer)
            {
                if (!ZoneScanned.TryGetValue(id, out IntPtr scanned) || scanned != pointer)
                {
                    if (ZoneScanQueued.Add(id))
                        ZoneScanQueue.Enqueue(id);
                }
                return;
            }
            ZoneRecords[id] = zone;
            ZoneScanned.Remove(id);
            if (ZoneScanQueued.Add(id))
                ZoneScanQueue.Enqueue(id);
        }
        catch (Exception)
        {
        }
    }

    private static void NoteZoneFromContainer(LG_ResourceContainer_Storage storage)
    {
        if (storage == null)
            return;
        try
        {
            iLG_ResourceContainer_Core core = storage.m_core;
            AIG_CourseNode node = core != null ? core.SpawnNode : null;
            LG_Zone zone = node != null ? node.m_zone : null;
            if (zone != null)
                NoteZone(zone);
        }
        catch (Exception)
        {
        }
    }

    private static void NoteZoneFromArea(LG_Area area)
    {
        if (area == null)
            return;
        try
        {
            LG_Zone zone = area.m_zone;
            if (zone == null)
            {
                AIG_CourseNode node = area.m_courseNode;
                zone = node != null ? node.m_zone : null;
            }
            if (zone != null)
                NoteZone(zone);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Records the zone a registered host already belongs to (its node, terminal item, container core or area).</summary>
    private static void NoteZoneOfHost(Component host, SessionMarkHostKind kind, ItemMarkerBase marker)
    {
        if (host == null)
            return;
        try
        {
            if (kind == SessionMarkHostKind.Item)
            {
                ItemInLevel item = host.TryCast<ItemInLevel>();
                if (item != null)
                {
                    AIG_CourseNode own = item.CourseNode;
                    LG_Zone zone = own != null ? own.m_zone : null;
                    if (zone != null)
                    {
                        NoteZone(zone);
                        return;
                    }
                    LG_ResourceContainer_Storage container = item.container;
                    if (container != null)
                        NoteZoneFromContainer(container);
                    LG_GenericTerminalItem terminalItem = item.GetComponentInChildren<LG_GenericTerminalItem>(true);
                    AIG_CourseNode terminalNode = terminalItem != null ? terminalItem.SpawnNode : null;
                    if (terminalNode != null && terminalNode.m_zone != null)
                    {
                        NoteZone(terminalNode.m_zone);
                        return;
                    }
                    NoteZoneFromArea(item.GetComponentInParent<LG_Area>());
                    return;
                }
            }
            if (kind == SessionMarkHostKind.ComputerTerminal)
            {
                LG_ComputerTerminal terminal = host.TryCast<LG_ComputerTerminal>();
                AIG_CourseNode node = terminal != null ? terminal.SpawnNode : null;
                if (node != null && node.m_zone != null)
                {
                    NoteZone(node.m_zone);
                    return;
                }
            }
            if (kind == SessionMarkHostKind.ResourceContainer)
            {
                LG_ResourceContainer_Storage storage = host.TryCast<LG_ResourceContainer_Storage>();
                if (storage != null)
                    NoteZoneFromContainer(storage);
            }
            if (marker != null)
            {
                AIG_CourseNode node = marker.SessionMarkNode;
                if (node != null && node.m_zone != null)
                {
                    NoteZone(node.m_zone);
                    return;
                }
            }
            NoteZoneFromArea(host.GetComponentInParent<LG_Area>());
        }
        catch (Exception)
        {
        }
    }

    internal static List<SessionMarkZoneInfo> ReadZones(List<LG_Zone> liveZones)
    {
        var zones = new List<SessionMarkZoneInfo>();
        var seen = new HashSet<IntPtr>();

        void Add(LG_Zone zone)
        {
            if (zone == null)
                return;
            IntPtr pointer;
            try
            {
                pointer = zone.Pointer;
            }
            catch (Exception)
            {
                return;
            }
            if (pointer == IntPtr.Zero || !seen.Add(pointer))
                return;

            liveZones?.Add(zone);
            int displayNumber = 0;
            int alias = 0;
            string aliasName = null;
            int zoneId = 0;
            int dimension = -1;
            int layer = 0;
            try
            {
                LG_NavInfo navInfo = zone.NavInfo;
                if (navInfo != null)
                    displayNumber = navInfo.Number;
                alias = zone.Alias;
                aliasName = zone.AliasName;
                zoneId = zone.ID;
                dimension = SessionMarkScanner.DimensionIndex(zone);
                layer = zone.IDinLayer;
            }
            catch (Exception)
            {
                return;
            }

            zones.Add(new SessionMarkZoneInfo(displayNumber, alias, aliasName, zoneId, dimension, layer));
        }

        try
        {
            LG_Floor floor = Builder.CurrentFloor;
            if (floor != null)
            {
                var floorZones = floor.allZones;
                if (floorZones != null)
                {
                    for (int index = 0; index < floorZones.Count; index++)
                        Add(floorZones[index]);
                }
                var dimensions = floor.m_dimensions;
                if (dimensions != null)
                {
                    for (int dimensionIndex = 0; dimensionIndex < dimensions.Count; dimensionIndex++)
                    {
                        Dimension dimension = dimensions[dimensionIndex];
                        if (dimension == null)
                            continue;
                        var layers = dimension.Layers;
                        if (layers == null)
                            continue;
                        for (int layerIndex = 0; layerIndex < layers.Count; layerIndex++)
                        {
                            LG_Layer layer = layers[layerIndex];
                            if (layer == null)
                                continue;
                            var layerZones = layer.m_zones;
                            if (layerZones == null)
                                continue;
                            for (int zoneIndex = 0; zoneIndex < layerZones.Count; zoneIndex++)
                                Add(layerZones[zoneIndex]);
                        }
                    }
                }
            }
        }
        catch (Exception)
        {
            Ledger.NoteError();
        }

        try
        {
            AIG_CourseNode local = SessionMarkScanner.LocalNode();
            if (local != null)
                Add(local.m_zone);
        }
        catch (Exception)
        {
        }

        foreach (KeyValuePair<int, LG_Zone> pair in ZoneRecords)
            Add(pair.Value);

        return zones;
    }

    // ------------------------------------------------------------------ registry internals

    private static void RegisterHost(
        Component host,
        SessionMarkHostKind kind,
        SessionMarkIndexSource source,
        bool available,
        bool seenAmmoPositive = false)
    {
        if (host == null)
            return;
        try
        {
            int instanceId = host.GetInstanceID();
            IntPtr pointer = host.Pointer;
            Dictionary<int, HostRecord> table = Records[(int)kind];
            if (table.TryGetValue(instanceId, out HostRecord existing))
            {
                if (existing.Host == null || existing.Pointer != pointer)
                {
                    RemoveRecord(existing);
                }
                else
                {
                    if (seenAmmoPositive && !existing.SeenAmmoPositive)
                        existing.SeenAmmoPositive = true;
                    if (existing.Available != available)
                    {
                        existing.Available = available;
                        Ledger.SetAvailable(kind, instanceId, available);
                    }
                    if (kind == SessionMarkHostKind.ResourceContainer && !existing.ContainerScanned && !existing.ContainerQueued)
                        EnqueueContainer(existing);
                    if (existing.Marker == null && !existing.HostQueued && !existing.SkipHost)
                        EnqueueHost(existing);
                    return;
                }
            }

            var record = new HostRecord
            {
                Host = host,
                Pointer = pointer,
                InstanceId = instanceId,
                Kind = kind,
                Available = available,
                SeenAmmoPositive = seenAmmoPositive,
            };
            table[instanceId] = record;
            Ledger.Register(kind, instanceId, source, available);
            if (kind == SessionMarkHostKind.ResourceContainer)
                EnqueueContainer(record);

            ItemMarkerBase marker = host.GetComponent<ItemMarkerBase>();
            if (marker != null)
            {
                record.Marker = marker;
                Ledger.NoteMarker(kind, instanceId, true);
            }
            else
            {
                EnqueueHost(record);
            }
        }
        catch (Exception)
        {
            Ledger.NoteError();
        }
    }

    private static void EnqueueHost(HostRecord record)
    {
        if (record == null || record.HostQueued || record.SkipHost)
            return;
        record.HostQueued = true;
        HostQueue.Enqueue(record);
    }

    private static void UnregisterHost(Component host, SessionMarkHostKind kind)
    {
        if (host == null)
            return;
        try
        {
            int instanceId = host.GetInstanceID();
            IntPtr pointer = host.Pointer;
            if (!Records[(int)kind].TryGetValue(instanceId, out HostRecord record))
                return;
            if (record.Host != null && record.Pointer != pointer)
                return;
            RemoveRecord(record);
        }
        catch (Exception)
        {
            Ledger.NoteError();
        }
    }

    private static void SetAvailable(Component host, SessionMarkHostKind kind, bool available)
    {
        if (host == null)
            return;
        try
        {
            int instanceId = host.GetInstanceID();
            IntPtr pointer = host.Pointer;
            if (!Records[(int)kind].TryGetValue(instanceId, out HostRecord record))
                return;
            if (record.Host == null)
            {
                RemoveRecord(record);
                return;
            }
            if (record.Pointer != pointer || record.Available == available)
                return;
            record.Available = available;
            Ledger.SetAvailable(kind, instanceId, available);
        }
        catch (Exception)
        {
            Ledger.NoteError();
        }
    }

    private static void RemoveRecord(HostRecord record)
    {
        if (record == null)
            return;
        Dictionary<int, HostRecord> table = Records[(int)record.Kind];
        if (table.TryGetValue(record.InstanceId, out HostRecord current) && ReferenceEquals(current, record))
            table.Remove(record.InstanceId);
        Ledger.Unregister(record.Kind, record.InstanceId);
        record.Host = null;
        record.Marker = null;
        record.HostQueued = false;
        record.ContainerQueued = false;
        record.ContainerScanned = false;
    }

    private static void PruneDead()
    {
        for (int kind = 0; kind < Records.Length; kind++)
        {
            List<HostRecord> dead = null;
            foreach (HostRecord record in Records[kind].Values)
            {
                if (record.Host == null)
                    (dead ??= new List<HostRecord>()).Add(record);
            }
            if (dead != null)
            {
                for (int index = 0; index < dead.Count; index++)
                    RemoveRecord(dead[index]);
            }
        }
        List<int> deadZones = null;
        foreach (KeyValuePair<int, LG_Zone> pair in ZoneRecords)
        {
            if (pair.Value == null)
                (deadZones ??= new List<int>()).Add(pair.Key);
        }
        if (deadZones != null)
        {
            for (int index = 0; index < deadZones.Count; index++)
            {
                ZoneRecords.Remove(deadZones[index]);
                ZoneScanned.Remove(deadZones[index]);
            }
        }
    }

    private static void RegisterContainerOf(ItemInLevel item)
    {
        try
        {
            LG_ResourceContainer_Storage container = item != null ? item.container : null;
            if (container != null)
            {
                RegisterHost(container, SessionMarkHostKind.ResourceContainer, SessionMarkIndexSource.Container, true);
                NoteZoneOfHost(container, SessionMarkHostKind.ResourceContainer, null);
            }
        }
        catch (Exception)
        {
        }
    }

    private static ItemInLevel ItemOf(ItemReplicator replicator)
    {
        if (replicator == null)
            return null;
        try
        {
            Item item = replicator.Item;
            return item != null ? item.TryCast<ItemInLevel>() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static ItemInLevel ItemIn(GameObject go)
    {
        if (go == null)
            return null;
        try
        {
            return go.GetComponentInChildren<ItemInLevel>(true);
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static bool StatusPlacedInLevel(ItemInLevel item)
    {
        if (item == null)
            return false;
        try
        {
            return item.internalSync.GetCurrentState().status == ePickupItemStatus.PlacedInLevel;
        }
        catch (Exception)
        {
            return true; // unreadable state keeps the candidate; the marker's own eligibility still decides
        }
    }

    private static bool ItemRecordSeen(ItemInLevel item, out HostRecord record)
    {
        record = null;
        if (item == null)
            return false;
        try
        {
            int instanceId = item.GetInstanceID();
            IntPtr pointer = item.Pointer;
            if (Records[(int)SessionMarkHostKind.Item].TryGetValue(instanceId, out HostRecord found)
                && found.Host != null && found.Pointer == pointer)
            {
                record = found;
                return true;
            }
        }
        catch (Exception)
        {
        }
        return false;
    }

    private static SessionMarkAvailability.SlotFamily FamilyOf(InventorySlot slot)
    {
        switch (slot)
        {
            case InventorySlot.Consumable:
                return SessionMarkAvailability.SlotFamily.Consumable;
            case InventorySlot.ResourcePack:
                return SessionMarkAvailability.SlotFamily.ResourcePack;
            case InventorySlot.InLevelCarry:
                return SessionMarkAvailability.SlotFamily.Carry;
            default:
                return SessionMarkAvailability.SlotFamily.Other;
        }
    }

    private static void RegisterItemHost(ItemInLevel item, SessionMarkIndexSource source)
    {
        if (item == null)
            return;
        try
        {
            ItemRecordSeen(item, out HostRecord record);
            bool seen = record != null && record.SeenAmmoPositive;
            bool available = EvaluateItemAvailability(item, StatusPlacedInLevel(item), ref seen);
            RegisterHost(item, SessionMarkHostKind.Item, source, available, seen);
        }
        catch (Exception)
        {
            Ledger.NoteError();
        }
    }

    /// <summary>Live availability of one item: placed state plus the 1.5.3 content rule (no blanket ammo filter).</summary>
    private static bool EvaluateItemAvailability(ItemInLevel item, bool placed, ref bool seenAmmoPositive)
    {
        if (!placed)
            return false;
        try
        {
            ItemDataBlock block = item != null ? item.ItemDataBlock : null;
            if (block == null)
                return true;
            SessionMarkAvailability.SlotFamily family = FamilyOf(block.inventorySlot);
            if (family == SessionMarkAvailability.SlotFamily.Other)
                return true;
            if (family == SessionMarkAvailability.SlotFamily.Carry)
            {
                pItemData_Custom custom = item.GetCustomData();
                return SessionMarkAvailability.IsAvailable(true, family, false, false, 0, 0f, custom.byteState, false);
            }
            bool infinite = block.GUIShowAmmoInfinite;
            bool showTotal = block.GUIShowAmmoTotalRel;
            int consumableMax = block.ConsumableAmmoMax;
            if (!SessionMarkAvailability.CountsAmmo(family, infinite, showTotal, consumableMax))
                return true;
            pItemData_Custom data = item.GetCustomData();
            if (SessionMarkAvailability.NotesPositiveAmmo(family, infinite, showTotal, consumableMax, data.ammo))
                seenAmmoPositive = true;
            return SessionMarkAvailability.IsAvailable(true, family, infinite, showTotal, consumableMax, data.ammo, data.byteState, seenAmmoPositive);
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static bool EvaluateItemContent(ItemInLevel item, bool placed, float ammo, int byteState, ref bool seenAmmoPositive)
    {
        if (!placed)
            return false;
        try
        {
            ItemDataBlock block = item != null ? item.ItemDataBlock : null;
            if (block == null)
                return true;
            SessionMarkAvailability.SlotFamily family = FamilyOf(block.inventorySlot);
            if (family == SessionMarkAvailability.SlotFamily.Other)
                return true;
            if (family == SessionMarkAvailability.SlotFamily.Carry)
                return SessionMarkAvailability.IsAvailable(true, family, false, false, 0, 0f, byteState, false);
            bool infinite = block.GUIShowAmmoInfinite;
            bool showTotal = block.GUIShowAmmoTotalRel;
            int consumableMax = block.ConsumableAmmoMax;
            if (!SessionMarkAvailability.CountsAmmo(family, infinite, showTotal, consumableMax))
                return true;
            if (SessionMarkAvailability.NotesPositiveAmmo(family, infinite, showTotal, consumableMax, ammo))
                seenAmmoPositive = true;
            return SessionMarkAvailability.IsAvailable(true, family, infinite, showTotal, consumableMax, ammo, byteState, seenAmmoPositive);
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static bool TryClassifyMarker(
        ItemMarkerBase marker,
        Component comp,
        out Component host,
        out SessionMarkHostKind kind,
        out bool coveredByLocks)
    {
        host = null;
        kind = SessionMarkHostKind.Item;
        coveredByLocks = false;

        if (marker is ItemInLevel_Marker)
        {
            kind = SessionMarkHostKind.Item;
            host = marker.SessionMarkItemSource;
            if (host == null && comp != null)
                host = comp.TryCast<ItemInLevel>() ?? comp.GetComponent<ItemInLevel>();
            return host != null;
        }
        if (marker is LG_ComputerTerminal_Marker)
        {
            kind = SessionMarkHostKind.ComputerTerminal;
            host = comp != null ? comp.TryCast<LG_ComputerTerminal>() : null;
            if (host == null)
                host = marker.GetComponent<LG_ComputerTerminal>();
            return host != null;
        }
        if (marker is LG_HSU_Marker)
        {
            kind = SessionMarkHostKind.HydrostasisUnit;
            host = comp != null ? comp.TryCast<LG_HSU>() : null;
            if (host == null)
                host = marker.GetComponent<LG_HSU>();
            return host != null;
        }
        if (marker is LG_BulkheadDoorController_Marker)
        {
            kind = SessionMarkHostKind.BulkheadController;
            host = comp != null ? comp.TryCast<LG_BulkheadDoorController_Core>() : null;
            if (host == null)
                host = marker.GetComponent<LG_BulkheadDoorController_Core>();
            return host != null;
        }
        if (marker is LG_PowerGenerator_Marker)
        {
            kind = SessionMarkHostKind.PowerGenerator;
            host = comp != null ? comp.TryCast<LG_PowerGenerator_Core>() : null;
            if (host == null)
                host = marker.GetComponent<LG_PowerGenerator_Core>();
            return host != null;
        }
        if (marker is LG_ResourceContainer_Storage_Marker)
        {
            kind = SessionMarkHostKind.ResourceContainer;
            host = comp != null ? comp.TryCast<LG_ResourceContainer_Storage>() : null;
            if (host == null)
                host = marker.GetComponent<LG_ResourceContainer_Storage>();
            return host != null;
        }
        if (marker is LG_WeakDoor_Marker)
        {
            kind = SessionMarkHostKind.WeakDoor;
            host = comp != null ? comp.TryCast<LG_WeakDoor>() : null;
            if (host == null)
                host = marker.GetComponent<LG_WeakDoor>();
            return host != null;
        }
        if (marker is LG_SecurityDoor_Marker)
        {
            kind = SessionMarkHostKind.SecurityDoor;
            host = marker.GetComponent<LG_SecurityDoor>();
            if (host == null && comp != null)
                host = comp.TryCast<LG_SecurityDoor>() ?? comp.GetComponent<LG_SecurityDoor>();
            coveredByLocks = marker.GetComponent<LG_SecurityDoor_Locks_Marker>() != null;
            return host != null;
        }
        if (marker is LG_SecurityDoor_Locks_Marker)
        {
            kind = SessionMarkHostKind.SecurityDoor;
            LG_SecurityDoor_Locks locks = comp != null ? comp.TryCast<LG_SecurityDoor_Locks>() : null;
            host = locks != null ? locks.m_door : null;
            coveredByLocks = true;
            return host != null;
        }
        return false;
    }
}
