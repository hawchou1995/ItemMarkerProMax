using UnityEngine;

namespace Hikaria.ItemMarker.Framework;

// Framework adaptation: the host MonoBehaviour TheArchive used to provide
// (CoroutineManager ran coroutines on TheArchive's own hidden object).
public class ItemMarkerHost : MonoBehaviour
{
    public ItemMarkerHost(IntPtr ptr) : base(ptr) { }

    /// <summary>Set by the plugin right after the component is added.</summary>
    internal static ItemMarkerHost Instance { get; set; }

    private void Update()
    {
        // The clock is read once per frame and handed to both users below: the poll throttles itself with it and the
        // session-mark drain uses the very same value to decide whether this frame may probe the session at all, so the
        // drain never needs a second native clock read of its own.
        float now = Time.realtimeSinceStartup;
        // A BepInEx 6 BasePlugin has no Update of its own, so the config file is polled from here: this component exists
        // from Load() on, independently of whether a player (and therefore a marker) exists yet. The poll stats the file at
        // most every 0.5 s, re-reads it when the stamp changed and queues the values; a throw is reported once and the
        // next poll retries with the old stamp.
        ItemMarkerProMax.Plugin.PollConfigReload(now);

        // Config callbacks can arrive on the config-file watcher thread; the sprite and marker work runs here, on the main
        // thread. The stamp of a reloaded file is accepted only after this drain succeeded, which is what keeps one file
        // change applied and reported once - no matter whether the poll or an external ConfigFile.Reload() started it.
        bool applied = false;
        try
        {
            Hikaria.ItemMarker.Features.ItemMarker.ProcessPendingIconGroupReload();
            // Same handoff for the [Markers] appearance multipliers: the drain only touches registered markers, once.
            Hikaria.ItemMarker.Features.ItemMarker.ProcessPendingMarkerVisualMultipliers();
            // The session layer's display: one placement sample per 0.2 s and, only while something is marked, a visibility
            // re-evaluation of exactly the markers that carry a session mark. It is a local decision and needs no Steam session.
            if (ItemMarkerProMax.Plugin.MarkersEnabled)
            {
                Hikaria.ItemMarker.Managers.IconManager.PollMissingGroup(now);
                Hikaria.ItemMarker.SessionMarks.SessionMarkRuntime.Tick(now);
                if (HawCore.HawSharingModule.Active) Hikaria.ItemMarker.SessionMarks.SessionMarkRuntime.ProcessPending(now);
                Hikaria.ItemMarker.Managers.ItemMarkerManager.PumpSessionShows(Time.frameCount);
            }
            applied = true;
        }
        finally
        {
            ItemMarkerProMax.Plugin.CompleteConfigHotReload(applied);
        }
    }
}
