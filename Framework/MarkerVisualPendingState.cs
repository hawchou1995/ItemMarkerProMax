namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// One-slot, thread-safe mailbox for the two <c>[Markers]</c> multipliers.
/// </summary>
/// <remarks>
/// The BepInEx config callbacks (<c>Config.SettingChanged</c> / <c>Config.ConfigReloaded</c>) can run on the config-file
/// watcher thread while the Unity main thread drains the mailbox in <c>ItemMarkerHost.Update()</c>. The two values are
/// only meaningful as a pair (one config write sets both), so they are written and taken under one small lock: a drain
/// can never observe a half-updated pair, and a change that arrives during a drain stays pending instead of being lost.
/// The lock only ever guards these managed fields - no Unity object, sprite or log call is made while holding it; the
/// caller does the Unity work after <see cref="TryTake"/> returned.
/// Deliberately free of UnityEngine types so the headless verification project can link and exercise it.
/// </remarks>
public static class MarkerVisualPendingState
{
    /// <summary>An immutable pair of requested multipliers, as written by one config change.</summary>
    public readonly struct PendingMultipliers
    {
        public PendingMultipliers(float opacityMultiplier, float iconScaleMultiplier)
        {
            OpacityMultiplier = opacityMultiplier;
            IconScaleMultiplier = iconScaleMultiplier;
        }

        /// <summary>Requested opacity multiplier; not yet sanitised (the policy does that when it is applied).</summary>
        public float OpacityMultiplier { get; }

        /// <summary>Requested icon-size multiplier; not yet sanitised.</summary>
        public float IconScaleMultiplier { get; }
    }

    /// <summary>Stores one request. Safe to call from any thread; a newer request replaces the pending pair.</summary>
    public static void Request(float opacityMultiplier, float iconScaleMultiplier)
    {
        lock (Sync)
        {
            _opacityMultiplier = opacityMultiplier;
            _iconScaleMultiplier = iconScaleMultiplier;
            _hasPending = true;
        }
    }

    /// <summary>
    /// Takes the pending pair and clears the flag in one step. Returns <c>false</c> (and an empty pair) when nothing is
    /// queued; a request that arrives after this call sets the flag again and is drained by the next call.
    /// </summary>
    public static bool TryTake(out PendingMultipliers pending)
    {
        lock (Sync)
        {
            if (!_hasPending)
            {
                pending = default;
                return false;
            }

            pending = new PendingMultipliers(_opacityMultiplier, _iconScaleMultiplier);
            _hasPending = false;
            return true;
        }
    }

    // Guards the three fields below only. Kept private so no caller can hold it across Unity work.
    private static readonly object Sync = new();
    private static float _opacityMultiplier = MarkerVisualPolicy.DefaultOpacityMultiplier;
    private static float _iconScaleMultiplier = MarkerVisualPolicy.DefaultIconScaleMultiplier;
    private static bool _hasPending;
}
