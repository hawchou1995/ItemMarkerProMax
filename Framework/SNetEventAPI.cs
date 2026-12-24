using HarmonyLib;
using SNetwork;

namespace Hikaria.ItemMarker.Framework;

// Framework adaptation: replaces Hikaria.Core's SNetEventAPI.
// Same three events the upstream markers subscribe to; raised from the native sync/capture callbacks.
public static class SNetEventAPI
{
    public static event Action OnResetSession;
    public static event Action<eBufferType> OnRecallComplete;
    public static event Action<pBufferCommand> OnBufferCommand;

    internal static void RaiseResetSession() => Invoke(OnResetSession);

    internal static void RaiseRecallComplete(eBufferType bufferType) => Invoke(OnRecallComplete, bufferType);

    internal static void RaiseBufferCommand(pBufferCommand command) => Invoke(OnBufferCommand, command);

    private static void Invoke(Delegate callbacks, params object[] args)
    {
        if (callbacks == null)
            return;
        foreach (var callback in callbacks.GetInvocationList())
        {
            try { callback.DynamicInvoke(args); }
            catch (Exception ex) { Logs.LogException(ex); }
        }
    }
}

[HarmonyPatch(typeof(SNet_SyncManager), nameof(SNet_SyncManager.OnResetSession))]
internal static class SNetSyncManagerResetPatch
{
    private static void Postfix() => SNetEventAPI.RaiseResetSession();
}

[HarmonyPatch(typeof(SNet_SyncManager), nameof(SNet_SyncManager.OnRecallDone))]
internal static class SNetSyncManagerRecallPatch
{
    private static void Postfix(eBufferType bufferType) => SNetEventAPI.RaiseRecallComplete(bufferType);
}

[HarmonyPatch(typeof(SNet_Capture), nameof(SNet_Capture.OnBufferCommand))]
internal static class SNetCaptureBufferCommandPatch
{
    // Stored before native capture mutates the data; every marker keeps its own snapshot.
    private static void Prefix(pBufferCommand command) => SNetEventAPI.RaiseBufferCommand(command);
}
