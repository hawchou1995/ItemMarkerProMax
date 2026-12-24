#if ITEMMARKER_DIAG
using LevelGeneration;
using Player;
using SNetwork;
using Hikaria.ItemMarker.Handlers;
using UnityEngine;

namespace Hikaria.ItemMarker.Framework;

// Local diagnostic only: compiled when ITEMMARKER_DIAG is defined (never part of a shipped build).
// It reports the game-side facts that decide discovery, marker visibility and pickup availability for
// every item within a few metres of the local player, one line per state change, bounded per session.
public class ItemStateProbe : MonoBehaviour
{
    public ItemStateProbe(IntPtr ptr) : base(ptr) { }

    private readonly Dictionary<int, string> _last = new();
    private float _nextSample;
    private int _budget = 400;

    private void Update()
    {
        if (_budget <= 0 || Clock.Time < _nextSample)
            return;
        _nextSample = Clock.Time + 1f;
        try { Sample(); }
        catch (Exception ex) { _budget = 0; Logs.LogError("probe failed: " + ex); }
    }

    private void Sample()
    {
        if (GameStateManager.CurrentStateName != eGameStateName.InLevel)
            return;
        var local = PlayerManager.GetLocalPlayerAgent();
        if (local == null)
            return;

        foreach (var item in UnityEngine.Object.FindObjectsOfType<ItemInLevel>())
        {
            if (item == null)
                continue;
            float distance = Vector3.Distance(item.transform.position, local.transform.position);
            if (distance > 8f)
                continue;

            int id = item.GetInstanceID();
            string state = Describe(item, local, distance);
            if (_last.TryGetValue(id, out var previous) && previous == state)
                continue;
            _last[id] = state;
            _budget--;
            Logs.LogInfo("probe " + state);
            if (_budget <= 0)
                return;
        }
    }

    private static string Describe(ItemInLevel item, PlayerAgent local, float distance)
    {
        var block = item.ItemDataBlock;
        string name = Safe(() => item.PublicName);
        string slot = block == null ? "?" : block.inventorySlot.ToString();
        string persistentId = block == null ? "?" : block.persistentID.ToString();

        string status = "?";
        string picked = "?";
        try
        {
            var current = item.internalSync != null ? item.internalSync.GetCurrentState() : default;
            status = current.status.ToString();
            picked = current.placement.hasBeenPickedUp.ToString();
        }
        catch (Exception ex) { status = "err:" + ex.GetType().Name; }

        string ammo = "?";
        string byteState = "?";
        try
        {
            var custom = item.GetCustomData();
            ammo = custom.ammo.ToString("0.##");
            byteState = custom.byteState.ToString();
        }
        catch (Exception ex) { ammo = "err:" + ex.GetType().Name; }

        var container = SafeNull(() => item.container);
        string containerText = container == null ? "none" : "yes";
        if (container != null)
        {
            containerText = "id=" + container.GetInstanceID() + " name=" + Safe(() => container.name)
                + " coreStatus=" + Safe(() => ((int)container.m_core.Status).ToString())
                + " interactions=" + Safe(() => container.PickupInteractions.Count.ToString());
        }

        var interaction = SafeNull(() => item.GetComponentInChildren<Interact_Pickup_PickupItem>(true));
        string interactText = interaction == null ? "none" : "enabled=" + interaction.enabled
            + " isActive=" + Safe(() => interaction.IsActive.ToString())
            + " m_isActive=" + Safe(() => interaction.m_isActive.ToString())
            + " blocked=" + Safe(() => interaction.IsBlocked.ToString())
            + " canInteract=" + Safe(() => interaction.PlayerCanInteract(local).ToString());

        var marker = SafeNull(() => item.GetComponent<ItemMarkerBase>());
        string markerText = marker == null ? "none" : "disc=" + Safe(() => marker.IsDiscovered.ToString())
            + " visible=" + Safe(() => marker.IsVisible.ToString())
            + " enabled=" + marker.enabled;

        int renderersEnabled = 0, renderersTotal = 0;
        try
        {
            foreach (var renderer in item.GetComponentsInChildren<Renderer>(true))
            {
                renderersTotal++;
                if (renderer != null && renderer.enabled)
                    renderersEnabled++;
            }
        }
        catch { }

        var parent = item.transform.parent;
        return "id=" + item.GetInstanceID()
            + " name=" + name
            + " pid=" + persistentId
            + " slot=" + slot
            + " dist=" + distance.ToString("0.0")
            + " status=" + status
            + " pickedUp=" + picked
            + " ammo=" + ammo
            + " byteState=" + byteState
            + " container=" + containerText
            + " interact=" + interactText
            + " marker=" + markerText
            + " renderers=" + renderersEnabled + "/" + renderersTotal
            + " parent=" + (parent == null ? "root" : parent.name);
    }

    private static string Safe(Func<string> read)
    {
        try { return read() ?? "null"; }
        catch (Exception ex) { return "err:" + ex.GetType().Name; }
    }

    private static T SafeNull<T>(Func<T> read) where T : class
    {
        try { return read(); }
        catch { return null; }
    }
}
#endif
