using UnityEngine;

namespace Hikaria.ItemMarker.Framework;

// Framework adaptation: replaces Hikaria.Core's CoroutineManager.
// The ported coroutines run on the plugin's own MonoBehaviour host.
public static class CoroutineManager
{
    public static Coroutine StartCoroutine(Il2CppSystem.Collections.IEnumerator routine) => ItemMarkerHost.Instance.StartCoroutine(routine);

    public static void StopCoroutine(Coroutine routine)
    {
        if (routine != null)
            ItemMarkerHost.Instance.StopCoroutine(routine);
    }
}
