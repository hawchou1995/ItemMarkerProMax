namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// Shares the local player's aim (ADS) state between the markers that run in the same physics tick. FixedUpdate runs
/// once per marker per tick and the aim chain behind <c>ItemMarkerBase.AimButtonHeld</c> is several IL2CPP reads of
/// the local player that answer the same question for every visible marker of that tick; this cache keeps the answer
/// for exactly one key: the physics tick time (<c>Time.fixedTime</c>) together with the local player object it was
/// read for.
/// <list type="bullet">
/// <item>A different tick never reuses the stored answer: the tick key is compared for equality on every call.</item>
/// <item>A different local player object (new session / level / host) never reuses it either, because the player
/// reference is part of the key.</item>
/// <item>A non-finite tick time (NaN / infinity) never compares equal, so it always reads again instead of pinning an
/// old answer forever; there is no state that survives without a key.</item>
/// </list>
/// Deliberately free of UnityEngine types so the headless verification project can link and exercise it.
/// </summary>
public static class MarkerAimCache
{
    /// <summary>True when <paramref name="tick"/> and <paramref name="player"/> are exactly the stored key.</summary>
    public static bool TryGet(float tick, object player, out bool aimHeld)
    {
        if (_hasValue && float.IsFinite(tick) && _tick == tick && ReferenceEquals(_player, player))
        {
            aimHeld = _aimHeld;
            return true;
        }

        aimHeld = false;
        return false;
    }

    /// <summary>Stores the aim state read for <paramref name="tick"/> and <paramref name="player"/>, replacing any older key.</summary>
    public static void Store(float tick, object player, bool aimHeld)
    {
        _tick = tick;
        _player = player;
        _aimHeld = aimHeld;
        _hasValue = true;
    }

    private static bool _hasValue;
    private static float _tick;
    private static object _player;
    private static bool _aimHeld;
}
