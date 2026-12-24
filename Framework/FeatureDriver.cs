using SNetwork;

namespace Hikaria.ItemMarker.Framework;

// Framework adaptation: replaces TheArchive's module lifecycle hooks.
// TheArchive called Init() at module load, OnGameDataInitialized() once after game data existed and
// OnGameStateChanged(state) on every state change; BepInEx drives the same sequence from here.
internal static class FeatureDriver
{
    private static Feature _feature;
    private static bool _gameDataInitialized;

    internal static void Attach(Feature feature)
    {
        _feature = feature;
        GameEventAPI.OnGameStateChanged += OnGameStateChanged;
    }

    private static void OnGameStateChanged(eGameStateName previous, eGameStateName next)
    {
        if (_feature == null)
            return;

        if (next == eGameStateName.InLevel && !_gameDataInitialized)
        {
            _gameDataInitialized = true;
            try { _feature.OnGameDataInitialized(); }
            catch (Exception ex) { Logs.LogException(ex); }
        }

        try { _feature.OnGameStateChanged((int)next); }
        catch (Exception ex) { Logs.LogException(ex); }
    }
}
