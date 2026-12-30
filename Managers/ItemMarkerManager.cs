using AIGraph;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using Hikaria.ItemMarker.Handlers;
using Hikaria.ItemMarker.Handlers.Markers;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;
using LevelGeneration;
using System.Collections;
using System.Diagnostics;
using Hikaria.ItemMarker.Framework;
using UnityEngine;

namespace Hikaria.ItemMarker.Managers
{
    public static class ItemMarkerManager
    {
        public static bool DevMode
        {
            get => _devMode;
            set
            {
                if (_devMode != value)
                {
                    _devMode = value;
                    if (_devMode)
                    {
                        foreach (var marker in _allItemMarkers)
                        {
                            marker.DoEnterDevMode();
                            if (!marker.enabled)
                                CoroutineManager.StartCoroutine(UpdateDevMode(marker).WrapToIl2Cpp());
                        }
                    }
                    else
                    {
                        foreach (var marker in _allItemMarkers)
                        {
                            marker.DoExitDevMode();
                        }
                    }
                }
            }
        }
        private static bool _devMode;

        private static IEnumerator UpdateDevMode(ItemMarkerBase marker)
        {
            var yielder = new WaitForSecondsRealtime(0.2f);
            while (DevMode)
            {
                try
                {
                    marker.DoDevModeUpdate();
                }
                catch
                {

                }
                yield return yielder;
            }
        }

        internal static void Init()
        {
            ClassInjector.RegisterTypeInIl2Cpp<ItemMarkerTag>();
            ClassInjector.RegisterTypeInIl2Cpp<ItemScanner>();
            //ClassInjector.RegisterTypeInIl2Cpp<ItemMarkerBase>();
            ClassInjector.RegisterTypeInIl2Cpp<ItemInLevel_Marker>();
            ClassInjector.RegisterTypeInIl2Cpp<LG_ComputerTerminal_Marker>();
            ClassInjector.RegisterTypeInIl2Cpp<LG_PowerGenerator_Marker>();
            ClassInjector.RegisterTypeInIl2Cpp<LG_HSU_Marker>();
            ClassInjector.RegisterTypeInIl2Cpp<LG_HSUActivator_Marker>();
            ClassInjector.RegisterTypeInIl2Cpp<LG_BulkheadDoorController_Marker>();
            ClassInjector.RegisterTypeInIl2Cpp<LG_SecurityDoor_Locks_Marker>();
            ClassInjector.RegisterTypeInIl2Cpp<LG_DisinfectionStation_Marker>();
            // The three session-only facility markers of this build. They have no display of their own (Manual, no game
            // callback, nothing discovers them); the attach points in Handlers/Markers/SessionMarkFacilityTargets.cs create one
            // per instance at the game's own setup point, and an explicit NB query is the only thing that ever shows them.
            ClassInjector.RegisterTypeInIl2Cpp<LG_WeakDoor_Marker>();
            ClassInjector.RegisterTypeInIl2Cpp<LG_SecurityDoor_Marker>();
            ClassInjector.RegisterTypeInIl2Cpp<LG_ResourceContainer_Storage_Marker>();
        }

        internal static void RegisterItemMarker(ItemMarkerBase marker)
        {
            _allItemMarkers.Add(marker);

            if (DevMode)
                marker.DoEnterDevMode();

            if (!marker.enabled)
                CoroutineManager.StartCoroutine(UpdateDevMode(marker).WrapToIl2Cpp());
        }

        internal static void UnregisterItemMarker(ItemMarkerBase marker)
        {
            _allItemMarkers.Remove(marker);
            _sessionHighlighted.Remove(marker);
        }
    /// <summary>
    /// Snapshot of every marker this plugin created. The session scan walks this instead of the scene, so it looks at the
    /// instances the mod already manages - one list per command, never per frame.
    /// </summary>
    internal static List<ItemMarkerBase> SnapshotMarkers() => new(_allItemMarkers);

    /// <summary>Remembers a marker that currently carries a session mark, so a reset can find exactly those.</summary>
    internal static void RegisterSessionHighlight(ItemMarkerBase marker)
    {
        if (marker != null)
            _sessionHighlighted.Add(marker);
    }

    internal static void UnregisterSessionHighlight(ItemMarkerBase marker)
    {
        if (marker != null)
            _sessionHighlighted.Remove(marker);
    }

    /// <summary>
    /// Clears every session mark of this run and answers how many markers it dropped. Normal discovery is untouched: the
    /// session flag is the only thing that changes, so an item the player had already found stays visible.
    /// </summary>
    internal static int ClearSessionHighlights()
    {
        if (_sessionHighlighted.Count == 0)
        {
            ResetSessionShows();
            return 0;
        }

        var markers = new List<ItemMarkerBase>(_sessionHighlighted);
        _sessionHighlighted.Clear();
        for (int index = 0; index < markers.Count; index++)
        {
            ItemMarkerBase marker = markers[index];
            if (marker == null)
                continue;

            try
            {
                marker.SetSessionHighlight(false, false);
            }
            catch (Exception)
            {
                // A dead native handle cannot be cleared; dropping it from the set above is what matters.
            }
        }

        // Every highlight is gone, so nothing of the session layer survives the reset - the set was cleared above, and this
        // pass ends with the same answer even for a marker whose handle died before it could unregister itself.

        ResetSessionShows();
        return markers.Count;
    }

    /// <summary>
    /// Re-evaluates NB-only visibility from the cached zone and dimension, once per 0.2 s and only for the marked set.
    /// Unchanged visibility never calls the native setter, and this pass never rewrites titles.
    /// <para>
    /// The set is copied into a reusable buffer first, because a marker may unregister itself (a dead native handle, a
    /// destroyed instance) while it is being evaluated. The buffer is allocated once and reused, so a pass does not allocate.
    /// </para>
    /// </summary>
    internal static void RefreshSessionMarkVisibility()
    {
        if (_sessionHighlighted.Count == 0)
            return;

        _sessionIteration.Clear();
        _sessionIteration.AddRange(_sessionHighlighted);
        for (int index = 0; index < _sessionIteration.Count; index++)
        {
            ItemMarkerBase marker = _sessionIteration[index];
            if (marker == null)
                continue;

            try
            {
                marker.RefreshSessionMarkVisibility(true);
            }
            catch (Exception)
            {
                // A dead native handle unregisters itself in its own OnDestroy; one marker may never break the pass.
            }
        }

        _sessionIteration.Clear();
    }

    private const int SessionShowLogLines = 6;
    private static readonly NbShowPacer _sessionShowPacer = new();
    private static readonly Dictionary<int, ItemMarkerBase> _sessionShowMarkers = new();
    private static readonly SessionShowSink _sessionShowSink = new();
    private static int _sessionShowDeferred;
    private static int _sessionShowBurstLines;
    private static long _sessionShowLastAt;

    /// <summary>Asks whether the NB-only hidden->visible Show of one marker may run now (within this frame's budget) or
    /// must wait for <see cref="PumpSessionShows"/>; a marker already waiting stays queued once.</summary>
    internal static bool RequestSessionShow(ItemMarkerBase marker, int key)
    {
        if (_sessionShowPacer.Request(Time.frameCount, key))
            return true;

        _sessionShowMarkers[key] = marker;
        _sessionShowDeferred = _sessionShowPacer.Pending;
        return false;
    }

    /// <summary>Drops one queued Show (hide, clear, reset, destroy); no-op when it was not waiting.</summary>
    internal static void CancelSessionShow(int key)
    {
        _sessionShowMarkers.Remove(key);
        _sessionShowPacer.Cancel(key);
        _sessionShowDeferred = _sessionShowPacer.Pending;
        if (_sessionShowDeferred == 0)
            ResetSessionShowLogState();
    }

    /// <summary>Drains queued NB-only Shows within this frame's budget, once per frame from the host; each release
    /// re-validates in ItemMarkerBase.ReleaseSessionShow. Idle frames cost one field read; a burst logs at most
    /// SessionShowLogLines lines plus the closing one, and gapMs is the observed frame gap, never attributed as a cause.</summary>
    internal static void PumpSessionShows(int frame)
    {
        if (_sessionShowPacer.Pending == 0)
            return;

        _sessionShowSink.Lit = 0;
        long startedAt = Stopwatch.GetTimestamp();
        _sessionShowPacer.Pump(frame, _sessionShowSink);
        double elapsedMs = (Stopwatch.GetTimestamp() - startedAt) * 1000.0 / Stopwatch.Frequency;
        double gapMs = _sessionShowLastAt == 0 ? 0 : (startedAt - _sessionShowLastAt) * 1000.0 / Stopwatch.Frequency;
        _sessionShowLastAt = startedAt;
        int remaining = _sessionShowPacer.Pending;
        if (_sessionShowBurstLines < SessionShowLogLines || remaining == 0)
        {
            _sessionShowBurstLines++;
            Logs.LogInfo($"[NB] show frame={frame} lit={_sessionShowSink.Lit} deferred={_sessionShowDeferred} remaining={remaining} ms={elapsedMs:0.00} gapMs={gapMs:0.0}(observed, not cause)");
        }
        if (remaining == 0)
            ResetSessionShowLogState();
    }

    /// <summary>Starts the next burst with a fresh log budget; never touches the pacer's same-frame visible budget.</summary>
    private static void ResetSessionShowLogState()
    {
        _sessionShowDeferred = 0;
        _sessionShowBurstLines = 0;
        _sessionShowLastAt = 0;
    }

    /// <summary>Drops every queued Show (clear, rollback, reset) and starts the next burst with a fresh log budget.</summary>
    private static void ResetSessionShows()
    {
        _sessionShowPacer.Reset();
        _sessionShowMarkers.Clear();
        ResetSessionShowLogState();
    }

    private sealed class SessionShowSink : INbShowSink
    {
        internal int Lit;

        public bool Release(int key)
        {
            if (!_sessionShowMarkers.Remove(key, out ItemMarkerBase marker) || marker == null)
                return false;

            try
            {
                if (!marker.ReleaseSessionShow())
                    return false;
            }
            catch (Exception)
            {
                // A dead native handle is skipped; the rest of the queue still drains.
                return false;
            }

            Lit++;
            return true;
        }
    }

    /// <summary>How many markers carry a session mark right now (read-only, for diagnostics).</summary>
    internal static int SessionMarkCount => _sessionHighlighted.Count;

    /// <summary>
    /// How many of them are really on the screen right now (read-only, for diagnostics): the markers the one session gate let
    /// through. Asked once per command by the optional diagnostic line, never per frame.
    /// </summary>
    internal static int VisibleSessionMarkCount()
    {
        int visible = 0;
        foreach (ItemMarkerBase marker in _sessionHighlighted)
        {
            if (marker == null)
                continue;

            try
            {
                if (marker.IsVisible)
                    visible++;
            }
            catch (Exception)
            {
                // A dead handle is not visible.
            }
        }

        return visible;
    }

        /// <summary>
        /// Re-applies the configured [Markers] opacity / icon-size multipliers to every marker this plugin created.
        /// Runs once per queued config change on the Unity main thread - never per frame. Per marker it re-applies the
        /// icon holder scale, the title compensation (so the title keeps the visible size and position of that marker's
        /// own historical baseline; the compensation values themselves are written to the title transform) and the
        /// alpha. Sprites, tint, distance and visibility are not touched; pin is not under the icon holder and the
        /// game-owned markers of other types are never enumerated. A marker whose native handle died can throw while it
        /// is updated: that single marker is logged and skipped, so the remaining registered markers still receive the
        /// change (same isolation style as ItemInLevel_Marker.RefreshAllIcons).
        /// </summary>
        internal static void ApplyMarkerVisualMultipliers()
        {
            // Snapshot first: a failing marker may unregister itself and enumerating the set while it changes throws.
            var markers = new List<ItemMarkerBase>(_allItemMarkers);
            foreach (var marker in markers)
            {
                if (marker == null)
                    continue;

                try
                {
                    marker.ApplyMarkerVisualMultipliers();
                }
                catch (Exception ex)
                {
                    // The instance id cannot be read from a dead handle, so the message is the only safe diagnostic.
                    Logs.LogWarning($"Failed to apply the marker appearance multipliers to one marker instance; it was skipped: {ex.Message}");
                }
            }
        }

        internal static void RegisterTerminalItemMarker(int instanceId, ItemMarkerBase marker)
        {
            if (!_terminalItemMarkers.TryGetValue(instanceId, out var markers))
            {
                markers = new();
                _terminalItemMarkers[instanceId] = markers;
            }
            markers.Add(marker);
        }

        internal static void UnregisterTerminalItemMarker(int instanceId, ItemMarkerBase marker)
        {
            if (!_terminalItemMarkers.TryGetValue(instanceId, out var markers))
                return;
            markers.Remove(marker);
            if (markers.Count == 0)
                _terminalItemMarkers.Remove(instanceId);
        }


        internal static void OnTerminalPing(int instanceId)
        {
            if (_terminalItemMarkers.TryGetValue(instanceId, out var markers))
            {
                foreach (var marker in markers)
                    marker.OnTerminalPing();
            }
        }

        internal static void OnTerminalItemKeyUpdate(int instanceId, string key)
        {
            if (_terminalItemMarkers.TryGetValue(instanceId, out var markers))
            {
                foreach (var marker in markers)
                {
                    marker.OnTerminalItemKeyUpdate(key);
                }
            }
        }

        internal static void RegisterItemMarkerAutoUpdate(ItemMarkerBase itemMarker)
        {
            if (ItemMarkerAutoUpdateModeLookup.TryGetValue(itemMarker.VisibleUpdateMode, out var markers))
            {
                markers.Add(itemMarker);
            }
        }

        internal static void UnregisterItemMarkerAutoUpdate(ItemMarkerBase itemMarker)
        {
            if (ItemMarkerAutoUpdateModeLookup.TryGetValue(itemMarker.VisibleUpdateMode, out var markers))
            {
                markers.Remove(itemMarker);
            }
        }

        internal static void OnPlayerCourseNodeChanged(AIG_CourseNode newNode)
        {
            if (DevMode)
            {
                foreach (var marker in _allItemMarkers)
                {
                    marker.DoDevModeUpdate();
                }
                return;
            }
            foreach (var marker in ItemMarkerAutoUpdateModeLookup[ItemMarkerVisibleUpdateModeType.CourseNode])
            {
                marker.OnPlayerCourseNodeChanged(newNode);
            }
        }

        internal static void OnPlayerZoneChanged(LG_Zone newZone)
        {
            if (DevMode)
            {
                foreach (var marker in _allItemMarkers)
                {
                    marker.DoDevModeUpdate();
                }
                return;
            }
            foreach (var marker in ItemMarkerAutoUpdateModeLookup[ItemMarkerVisibleUpdateModeType.Zone])
            {
                marker.OnPlayerZoneChanged(newZone);
            }
        }

        internal static void OnPlayerDimensionChanged(Dimension newDim)
        {
            if (DevMode)
            {
                foreach (var marker in _allItemMarkers)
                {
                    marker.DoDevModeUpdate();
                }
                return;
            }

            foreach (var marker in ItemMarkerAutoUpdateModeLookup[ItemMarkerVisibleUpdateModeType.Dimension])
            {
                marker.OnPlayerDimensionChanged(newDim);
            }
        }

        private static readonly Dictionary<int, HashSet<ItemMarkerBase>> _terminalItemMarkers = new();
        private static readonly HashSet<ItemMarkerBase> _allItemMarkers = new();
        // Markers that carry a session (NB) mark right now. Kept separately from _allItemMarkers so a reset touches exactly the
        // session source and nothing else.
        private static readonly HashSet<ItemMarkerBase> _sessionHighlighted = new();

        // Reusable buffer of the markers that carry a session mark, so the 0.2 s pass never allocates and never walks the scene.
        // It exists only because a marker may unregister itself while the pass is evaluating it.
        private static readonly List<ItemMarkerBase> _sessionIteration = new();

        private static readonly Dictionary<ItemMarkerVisibleUpdateModeType, HashSet<ItemMarkerBase>> ItemMarkerAutoUpdateModeLookup = new()
        {
            { ItemMarkerVisibleUpdateModeType.World, new() },
            { ItemMarkerVisibleUpdateModeType.CourseNode, new() },
            { ItemMarkerVisibleUpdateModeType.Zone, new() },
            { ItemMarkerVisibleUpdateModeType.Dimension, new() },
            { ItemMarkerVisibleUpdateModeType.Manual, new() },
            { ItemMarkerVisibleUpdateModeType.Custom, new() },
        };
    }
}
