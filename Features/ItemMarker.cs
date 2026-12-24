using AIGraph;
using AK;
using Gear;
using Hikaria.ItemMarker.Handlers;
using Hikaria.ItemMarker.Handlers.Markers;
using Hikaria.ItemMarker.Managers;
using LevelGeneration;
using Player;
using Hikaria.ItemMarker.Framework;
using Hikaria.ItemMarker.SessionMarks;
using UnityEngine;
using HarmonyLib;

namespace Hikaria.ItemMarker.Features
{
    public class ItemMarker : Feature
    {
        public override string Name => "物品标记";

        public static new ILocalizationService Localization { get; set; }

        /// <summary>
        /// The configured icon group, or <c>null</c> when the config file has no <c>[Icons] IconGroup</c> key. The value is
        /// exactly what the file says (an explicit empty value is the icon-root mode and stays <c>""</c>); it is never
        /// filled in from the default group, so a missing key cannot turn into a theme the user did not choose.
        /// </summary>
        private static string _iconGroup;

        internal static void ConfigureIconGroup(string iconGroup)
        {
            _iconGroup = iconGroup;
        }

        public override void Init()
        {
            IconManager.Init(_iconGroup);
            ItemMarkerManager.Init();
            // The session (NB / /NB) command: both entries share one parser and one executor, and every mark it sets is a state
            // on the markers above. Idempotent, and it only subscribes to the session events the mod already raises.
            SessionMarkRuntime.Initialize();
        }

        /// <summary>
        /// Live icon-group switch: reload the sprites and re-apply them to the markers that are already placed.
        /// Only the icon layer is re-initialised, the type registrations above stay valid for the process lifetime.
        /// Must run on the Unity main thread - use <see cref="RequestIconGroupReload"/> from a config callback.
        /// </summary>
        internal static void ReloadIconGroup(string iconGroup)
        {
            ConfigureIconGroup(iconGroup);
            IconManager.Init(_iconGroup);
            ItemInLevel_Marker.RefreshAllIcons();
            Logs.LogInfo($"Icon group switched to '{IconManager.CurrentGroup}' at runtime.");
        }

        /// <summary>
        /// Queues a group switch; the config file watcher raises its events off the Unity main thread, so the actual
        /// sprite work is deferred to the next host update.
        /// </summary>
        internal static void RequestIconGroupReload(string iconGroup)
        {
            _pendingIconGroup = iconGroup;
            _hasPendingIconGroup = true;
        }

        /// <summary>Main-thread drain called by the plugin host every frame.</summary>
        internal static void ProcessPendingIconGroupReload()
        {
            if (!_hasPendingIconGroup)
                return;

            _hasPendingIconGroup = false;
            string pending = _pendingIconGroup;
            _pendingIconGroup = null;
            ReloadIconGroup(pending);
        }

        private static string _pendingIconGroup;
        private static bool _hasPendingIconGroup;

        /// <summary>
        /// Queues a [Markers] appearance change (opacity / icon-size multiplier). Same rule as the icon-group switch:
        /// the config callbacks may run on the config-file watcher thread, so they only hand the pair to
        /// <see cref="MarkerVisualPendingState"/> and the Unity work happens in
        /// <see cref="ProcessPendingMarkerVisualMultipliers"/> on the next host update.
        /// </summary>
        internal static void RequestMarkerVisualMultipliers(float opacityMultiplier, float iconScaleMultiplier)
            => MarkerVisualPendingState.Request(opacityMultiplier, iconScaleMultiplier);

        /// <summary>
        /// Main-thread drain called by the plugin host every frame. Takes the whole pending pair under the mailbox lock
        /// and then - outside of it - stores the sanitised values and refreshes the placed markers, so the config thread
        /// never shares a lock with Unity work.
        /// </summary>
        internal static void ProcessPendingMarkerVisualMultipliers()
        {
            if (!MarkerVisualPendingState.TryTake(out MarkerVisualPendingState.PendingMultipliers pending))
                return;

            MarkerVisualPolicy.Configure(pending.OpacityMultiplier, pending.IconScaleMultiplier);
            ItemMarkerManager.ApplyMarkerVisualMultipliers();
            Logs.LogInfo($"Marker appearance multipliers applied: OpacityMultiplier={MarkerVisualPolicy.OpacityMultiplier:0.###}, IconScaleMultiplier={MarkerVisualPolicy.IconScaleMultiplier:0.###}.");
        }

        public override void OnGameStateChanged(int state)
        {
            if (state != (int)eGameStateName.InLevel)
                return;

            ItemMarkerManager.SearchGameObject();
        }

        public override void OnGameDataInitialized()
        {
            ItemInLevel_Marker.OnGameDataInitialized();
        }

        [HarmonyPatch(typeof(PlayerAgent), "set_CourseNode")]
        private class PlayerAgent__set_CourseNode__Patch
        {
            private static bool nodeChanged;
            private static bool zoneChanged;
            private static bool dimensionChanged;
            private static AIG_CourseNode preNode;
            private static void Prefix(PlayerAgent __instance, AIG_CourseNode value)
            {
                if (!__instance.IsLocallyOwned)
                    return;
                preNode = __instance.CourseNode;
                nodeChanged = preNode?.NodeID != value?.NodeID;
                zoneChanged = preNode?.m_zone.ID != value?.m_zone.ID;
                dimensionChanged = preNode?.m_dimension.DimensionIndex != value?.m_dimension.DimensionIndex;
            }

            private static void Postfix(AIG_CourseNode value)
            {
                if (nodeChanged)
                {
                    nodeChanged = false;
                    ItemMarkerManager.OnPlayerCourseNodeChanged(value);
                }

                if (zoneChanged)
                {
                    zoneChanged = false;
                    ItemMarkerManager.OnPlayerZoneChanged(value?.m_zone);
                }

                if (dimensionChanged)
                {
                    dimensionChanged = false;
                    ItemMarkerManager.OnPlayerDimensionChanged(value?.m_dimension);
                }
            }
        }

        [HarmonyPatch(typeof(PlayerAgent), nameof(PlayerAgent.Setup))]
        private class PlayerAgent__Setup__Patch
        {
            private static void Postfix(PlayerAgent __instance)
            {
                if (__instance.GetComponent<ItemScanner>() == null)
                    __instance.gameObject.AddComponent<ItemScanner>();
            }
        }

        [HarmonyPatch(typeof(LG_ResourceContainer_Sync), nameof(LG_ResourceContainer_Sync.OnStateChange))]
        private class LG_ResourceContainer_Sync__OnStateChange__Patch
        {
            private static void Postfix(LG_ResourceContainer_Sync __instance, pResourceContainerItemState newState)
            {
                if (newState.status == eResourceContainerStatus.Open)
                {
                    foreach (var marker in __instance.GetComponentsInChildren<ItemMarkerTag>(true))
                    {
                        marker.ItemMarker.IsDiscovered = true;
                    }
                }
            }
        }

        [HarmonyPatch(typeof(SyncedNavMarkerWrapper), nameof(SyncedNavMarkerWrapper.OnStateChange))]
        private class SyncedNavMarkerWrapper__OnStateChange__Patch
        {
            private static bool Prefix(SyncedNavMarkerWrapper __instance, ref pNavMarkerState newState)
            {
                if (!ItemMarkerProMax.Plugin.MarkersEnabled || __instance.m_playerIndex == -1)
                    return true;

                ItemMarkerTag markerTag = null;
                bool flag = false;
                if (newState.status == eNavMarkerStatus.Visible
                    && newState.style != eNavMarkerStyle.PlayerPingResourceLocker
                    && newState.style != eNavMarkerStyle.PlayerPingResourceBox)
                {
                    var colliders = Physics.OverlapSphere(newState.worldPos, 0.001f, LayerManager.MASK_PING_TARGET);
                    foreach (var collider in colliders)
                    {
                        markerTag = collider.GetComponent<ItemMarkerTag>();
                        if (markerTag == null)
                            continue;
                        if (markerTag.ItemMarker.Style != newState.style)
                            continue;
                        if (markerTag.ItemMarker.OnPlayerPing())
                        {
                            newState.worldPos = markerTag.ItemMarker.WorldPos;
                            newState.status = eNavMarkerStatus.Visible;
                            flag = true;
                        }
                        break;
                    }
                }

                if (flag)
                {
                    __instance.m_markerHideTimer = Clock.Time + markerTag.ItemMarker.PlayerPingFadeOutTime;
                    __instance.transform.position = newState.worldPos;
                    __instance.m_marker.SetStyle(newState.style);
                    __instance.m_marker.SetVisible(false);
                    __instance.LastVisibleTerminalItemId = newState.terminalItemId;
                    __instance.m_sound.UpdatePosition(newState.worldPos);

                    if (newState.style != eNavMarkerStyle.TerminalPing)
                    {
                        if (PlayerManager.HasLocalPlayerAgent() && PlayerManager.GetLocalPlayerSlotIndex() != __instance.m_playerIndex)
                        {
                            if (newState.style == eNavMarkerStyle.LocationBeacon || newState.style == eNavMarkerStyle.PlayerPingLookat)
                            {
                                __instance.m_sound.Post(EVENTS.PING_RECEIVED_GENERIC, true);
                            }
                            else
                            {
                                __instance.m_sound.Post(EVENTS.PING_RECEIVED_SPECIFIC, true);
                            }
                        }
                    }
                    var onSyncedStateChange = __instance.OnSyncedStateChange;
                    onSyncedStateChange?.Invoke(__instance.m_playerIndex, newState);
                    return false;
                }

                return true;
            }
        }

        [HarmonyPatch(typeof(LG_GenericTerminalItem), nameof(LG_GenericTerminalItem.PlayPing))]
        private class LG_GenericTerminalItem__PlayPing__Patch
        {
            private static void Postfix(LG_GenericTerminalItem __instance)
            {
                if (ItemMarkerProMax.Plugin.MarkersEnabled) ItemMarkerManager.OnTerminalPing(__instance.GetInstanceID());
            }
        }

        [HarmonyPatch(typeof(ItemSpawnManager), nameof(ItemSpawnManager.SpawnItem))]
        private class ItemSpawnManager__SpawnItem__Patch
        {
            private static void Postfix(global::Item __result)
            {
                var itemInLevel = __result?.TryCast<ItemInLevel>();
                if (itemInLevel == null)
                    return;

                if (itemInLevel.GetComponent<ItemInLevel_Marker>() == null)
                    itemInLevel.gameObject.AddComponent<ItemInLevel_Marker>().SetupNavMarker(itemInLevel);

                if (itemInLevel.CourseNode != null)
                    return;

                if (itemInLevel.internalSync == null || itemInLevel.internalSync.GetCurrentState().status != ePickupItemStatus.PlacedInLevel)
                    return;

                if (itemInLevel.Get_pItemData().originCourseNode.TryGet(out var node))
                {
                    itemInLevel.CourseNode = node;
                    return;
                }
                var terminalItem = itemInLevel.GetComponent<iTerminalItem>();
                if (terminalItem != null)
                {
                    if (terminalItem.SpawnNode == null)
                    {
                        var area = terminalItem.Cast<LG_GenericTerminalItem>().GetComponentInParent<LG_Area>();
                        if (area != null)
                            terminalItem.SpawnNode = area.m_courseNode;
                    }
                    if (itemInLevel.CourseNode == null && terminalItem.SpawnNode != null)
                    {
                        itemInLevel.CourseNode = terminalItem.SpawnNode;
                        return;
                    }
                }

                var pickupItem = itemInLevel.transform.parent?.parent?.GetComponentInChildren<LG_PickupItem>();
                if (pickupItem != null)
                {
                    itemInLevel.CourseNode = pickupItem.SpawnNode;
                    return;
                }
            }
        }

        [HarmonyPatch(typeof(LG_ResourceContainer_Storage), nameof(LG_ResourceContainer_Storage.SetSpawnNode))]
        private class LG_ResourceContainer_Storage__SetSpawnNode__Patch
        {
            private static void Postfix(LG_ResourceContainer_Storage __instance, GameObject obj, AIG_CourseNode spawnNode)
            {
                foreach (var item in obj.GetComponentsInChildren<ItemInLevel>())
                {
                    if (item.CourseNode == null && item.internalSync.GetCurrentState().status == ePickupItemStatus.PlacedInLevel)
                    {
                        item.CourseNode = spawnNode;
                    }
                }
            }
        }

        [HarmonyPatch(typeof(CarryItemPickup_Core), nameof(CarryItemPickup_Core.OnCustomDataUpdated))]
        private class CarryItemPickup_Core__OnCustomDataUpdated__Patch
        {
            private static void Postfix(CarryItemPickup_Core __instance, pItemData_Custom customDataCopy)
            {
                if (!ItemInLevel_Marker.ItemInLevelMarkerLookup.TryGetValue(__instance.GetInstanceID(), out var marker))
                    return;
                marker.OnItemCustomDataUpdate(customDataCopy);
            }
        }

        [HarmonyPatch(typeof(ResourcePackPickup), nameof(ResourcePackPickup.OnCustomDataUpdated))]
        private class ResourcePackPickup__OnCustomDataUpdated__Patch
        {
            private static void Postfix(ResourcePackPickup __instance, pItemData_Custom customDataCopy)
            {
                if (!ItemInLevel_Marker.ItemInLevelMarkerLookup.TryGetValue(__instance.GetInstanceID(), out var marker))
                    return;
                marker.OnItemCustomDataUpdate(customDataCopy);
            }
        }

        [HarmonyPatch(typeof(ConsumablePickup_Core), nameof(ConsumablePickup_Core.OnCustomDataUpdated))]
        private class ConsumablePickup_Core__OnCustomDataUpdated__Patch
        {
            private static void Postfix(ConsumablePickup_Core __instance, pItemData_Custom customDataCopy)
            {
                if (!ItemInLevel_Marker.ItemInLevelMarkerLookup.TryGetValue(__instance.GetInstanceID(), out var marker))
                    return;
                marker.OnItemCustomDataUpdate(customDataCopy);
            }
        }

        [HarmonyPatch(typeof(LG_ComputerTerminal), nameof(LG_ComputerTerminal.Setup))]
        private class LG_ComputerTerminal__Setup__Patch
        {
            private static void Postfix(LG_ComputerTerminal __instance)
            {
                if (__instance.GetComponent<LG_ComputerTerminal_Marker>() == null)
                    __instance.gameObject.AddComponent<LG_ComputerTerminal_Marker>().SetupNavMarker(__instance);
            }
        }

        [HarmonyPatch(typeof(LG_GenericTerminalItem), nameof(LG_GenericTerminalItem.Setup))]
        private class LG_GenericTerminalItem__Setup__Patch
        {
            private static void Postfix(LG_GenericTerminalItem __instance, string key)
            {
                ItemMarkerManager.OnTerminalItemKeyUpdate(__instance.GetInstanceID(), key);
            }
        }

        [HarmonyPatch(typeof(LG_WardenObjective_Reactor), nameof(LG_WardenObjective_Reactor.OnBuildDone))]
        private class LG_WardenObjective_Reactor__OnBuildDone__Patch
        {
            private static void Postfix(LG_WardenObjective_Reactor __instance)
            {
                if (__instance.SpawnNode != null && __instance.m_terminal != null)
                {
                    if (!__instance.SpawnNode.m_zone.TerminalsSpawnedInZone.Contains(__instance.m_terminal))
                        __instance.SpawnNode.m_zone.TerminalsSpawnedInZone.Add(__instance.m_terminal);
                }
            }
        }

        [HarmonyPatch(typeof(LG_BulkheadDoorController_Core), nameof(LG_BulkheadDoorController_Core.Setup))]
        private class LG_BulkheadDoorController_Core__Setup__Patch
        {
            private static void Postfix(LG_BulkheadDoorController_Core __instance)
            {
                if (__instance.GetComponent<LG_BulkheadDoorController_Marker>() == null)
                    __instance.gameObject.AddComponent<LG_BulkheadDoorController_Marker>().SetupNavMarker(__instance);
            }
        }

        [HarmonyPatch(typeof(LG_PowerGenerator_Core), nameof(LG_PowerGenerator_Core.Setup))]
        private class LG_PowerGenerator_Core__Setup__Patch
        {
            private static void Postfix(LG_PowerGenerator_Core __instance)
            {
                if (__instance.GetComponent<LG_PowerGenerator_Marker>() == null)
                    __instance.gameObject.AddComponent<LG_PowerGenerator_Marker>().SetupNavMarker(__instance);
            }
        }

        [HarmonyPatch(typeof(LG_HSU), nameof(LG_HSU.Setup))]
        private class LG_HSU__Setup__Patch
        {
            private static void Postfix(LG_HSU __instance)
            {
                if (__instance.GetComponent<LG_HSU_Marker>() == null)
                    __instance.gameObject.AddComponent<LG_HSU_Marker>().SetupNavMarker(__instance);
            }
        }

        [HarmonyPatch(typeof(LG_HSUActivator_Core), nameof(LG_HSUActivator_Core.SetupAsWardenObjective))]
        private class LG_HSUActivator_Core__SetupAsWardenObjective__Patch
        {
            private static void Postfix(LG_HSUActivator_Core __instance)
            {
                if (__instance.GetComponent<LG_HSUActivator_Marker>() == null)
                    __instance.gameObject.AddComponent<LG_HSUActivator_Marker>().SetupNavMarker(__instance);
            }
        }

        [HarmonyPatch(typeof(LG_HSUActivator_Core), nameof(LG_HSUActivator_Core.SetupFromCustomGeomorph))]
        private class LG_HSUActivator_Core__SetupFromCustomGeomorph__Patch
        {
            private static void Postfix(LG_HSUActivator_Core __instance)
            {
                if (__instance.GetComponent<LG_HSUActivator_Marker>() == null)
                    __instance.gameObject.AddComponent<LG_HSUActivator_Marker>().SetupNavMarker(__instance);
            }
        }

        [HarmonyPatch(typeof(LG_SecurityDoor_Locks), nameof(LG_SecurityDoor_Locks.SetupForBulkheadDC))]
        private class LG_SecurityDoor_Locks__SetupForBulkheadDC__Patch
        {
            private static void Postfix(LG_SecurityDoor_Locks __instance)
            {
                if (__instance.GetComponent<LG_SecurityDoor_Locks_Marker>() == null)
                    __instance.gameObject.AddComponent<LG_SecurityDoor_Locks_Marker>().SetupNavMarker(__instance);
            }
        }

        [HarmonyPatch(typeof(LG_SecurityDoor_Locks), nameof(LG_SecurityDoor_Locks.SetupForGateKey))]
        private class LG_SecurityDoor_Locks__SetupForGateKey__Patch
        {
            private static void Postfix(LG_SecurityDoor_Locks __instance)
            {
                if (__instance.GetComponent<LG_SecurityDoor_Locks_Marker>() == null)
                    __instance.gameObject.AddComponent<LG_SecurityDoor_Locks_Marker>().SetupNavMarker(__instance);
            }
        }

        [HarmonyPatch(typeof(LG_SecurityDoor_Locks), nameof(LG_SecurityDoor_Locks.SetupForPowerGenerator))]
        private class LG_SecurityDoor_Locks__SetupForPowerGenerator__Patch
        {
            private static void Postfix(LG_SecurityDoor_Locks __instance)
            {
                if (__instance.GetComponent<LG_SecurityDoor_Locks_Marker>() == null)
                    __instance.gameObject.AddComponent<LG_SecurityDoor_Locks_Marker>().SetupNavMarker(__instance);
            }
        }

        [HarmonyPatch(typeof(LG_DisinfectionStation), nameof(LG_DisinfectionStation.Setup))]
        private class LG_DisinfectionStation__Setup__Patch
        {
            private static void Postfix(LG_DisinfectionStation __instance)
            {
                if (__instance.GetComponent<LG_DisinfectionStation_Marker>() == null)
                    __instance.gameObject.AddComponent<LG_DisinfectionStation_Marker>().SetupNavMarker(__instance);
            }
        }
    }
}
