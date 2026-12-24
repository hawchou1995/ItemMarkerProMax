using HarmonyLib;
using SNetwork;

namespace Hikaria.ItemMarker.Framework;

// Framework adaptation: replaces Hikaria.Core's GameEventAPI.
// Same event the upstream markers subscribe to (previous state, next state).
public static class GameEventAPI
{
    public static event Action<eGameStateName, eGameStateName> OnGameStateChanged;

    internal static void RaiseGameStateChanged(eGameStateName previous, eGameStateName next)
    {
        var callbacks = OnGameStateChanged;
        if (callbacks == null)
            return;
        foreach (var callback in callbacks.GetInvocationList())
        {
            try { ((Action<eGameStateName, eGameStateName>)callback).Invoke(previous, next); }
            catch (Exception ex) { Logs.LogException(ex); }
        }
    }
}

[HarmonyPatch(typeof(GameStateManager), nameof(GameStateManager.DoChangeState))]
internal static class GameStateManagerChangePatch
{
    private static void Prefix(out eGameStateName __state) => __state = GameStateManager.CurrentStateName;

    private static void Postfix(eGameStateName nextState, eGameStateName __state) => GameEventAPI.RaiseGameStateChanged(__state, nextState);
}
