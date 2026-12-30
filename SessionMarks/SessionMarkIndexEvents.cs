using Player;
using Gear;
using HarmonyLib;
using LevelGeneration;
using UnityEngine;

namespace Hikaria.ItemMarker.SessionMarks;

// Native lifecycle hooks that maintain the session index. Every hook only updates our own bookkeeping: none of them
// writes a native table, a replicator, a sync id or a Unity transform, so the game's own iteration and state stay intact.
// Marker creation happens later, paced by SessionMarkIndex.Tick, never inside one of these callbacks.
// The item Setup / OnDespawn methods are virtual and several pickup classes override them without
// necessarily calling the base body, so every real override is hooked next to the base method; registration is idempotent.
// OnCustomDataUpdated is deliberately not hooked here: the three legacy derived pickup hooks in Features/ItemMarker.cs
// already forward it through the marker into SessionMarkIndex.OnItemCustomData once.

[HarmonyPatch(typeof(ItemReplicationManager), nameof(ItemReplicationManager.OnItemSpawn))]
internal static class SessionMarkIndexItemSpawnPatch
{
    private static void Postfix(ItemReplicator replicator)
    {
        try { SessionMarkIndex.OnReplicatedSpawn(replicator); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(ItemInLevel), nameof(ItemInLevel.Setup))]
internal static class SessionMarkIndexItemSetupPatch
{
    private static void Postfix(ItemInLevel __instance)
    {
        try { SessionMarkIndex.OnItemSetup(__instance); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(CommodityPickup_Core), nameof(CommodityPickup_Core.Setup))]
internal static class SessionMarkIndexCommoditySetupPatch
{
    private static void Postfix(CommodityPickup_Core __instance)
    {
        try { SessionMarkIndex.OnItemSetup(__instance); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(ConsumablePickup_Core), nameof(ConsumablePickup_Core.Setup))]
internal static class SessionMarkIndexConsumableSetupPatch
{
    private static void Postfix(ConsumablePickup_Core __instance)
    {
        try { SessionMarkIndex.OnItemSetup(__instance); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(CarryItemPickup_Core), nameof(CarryItemPickup_Core.Setup))]
internal static class SessionMarkIndexCarrySetupPatch
{
    private static void Postfix(CarryItemPickup_Core __instance)
    {
        try { SessionMarkIndex.OnItemSetup(__instance); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(KeyItemPickup_Core), nameof(KeyItemPickup_Core.Setup))]
internal static class SessionMarkIndexKeySetupPatch
{
    private static void Postfix(KeyItemPickup_Core __instance)
    {
        try { SessionMarkIndex.OnItemSetup(__instance); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(GenericSmallPickupItem_Core), nameof(GenericSmallPickupItem_Core.Setup))]
internal static class SessionMarkIndexGenericSmallSetupPatch
{
    private static void Postfix(GenericSmallPickupItem_Core __instance)
    {
        try { SessionMarkIndex.OnItemSetup(__instance); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(HeavyFogRepellerPickup), nameof(HeavyFogRepellerPickup.Setup))]
internal static class SessionMarkIndexHeavyFogSetupPatch
{
    private static void Postfix(HeavyFogRepellerPickup __instance)
    {
        try { SessionMarkIndex.OnItemSetup(__instance); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(ResourcePackPickup), nameof(ResourcePackPickup.Setup))]
internal static class SessionMarkIndexResourcePackSetupPatch
{
    private static void Postfix(ResourcePackPickup __instance)
    {
        try { SessionMarkIndex.OnItemSetup(__instance); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(ItemInLevel), nameof(ItemInLevel.OnPlacedInLevel))]
internal static class SessionMarkIndexItemPlacedPatch
{
    private static void Postfix(ItemInLevel __instance)
    {
        try { SessionMarkIndex.OnItemPlaced(__instance); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(ItemInLevel), nameof(ItemInLevel.OnPickedUp))]
internal static class SessionMarkIndexItemPickedUpPatch
{
    private static void Postfix(ItemInLevel __instance)
    {
        try { SessionMarkIndex.OnItemPickedUp(__instance); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(ItemInLevel), nameof(ItemInLevel.OnDespawn))]
internal static class SessionMarkIndexItemDespawnPatch
{
    private static void Prefix(ItemInLevel __instance)
    {
        try { SessionMarkIndex.OnItemDespawned(__instance); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(ArtifactPickup_Core), nameof(ArtifactPickup_Core.OnDespawn))]
internal static class SessionMarkIndexArtifactDespawnPatch
{
    private static void Prefix(ArtifactPickup_Core __instance)
    {
        try { SessionMarkIndex.OnItemDespawned(__instance); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(HeavyFogRepellerPickup), nameof(HeavyFogRepellerPickup.OnDespawn))]
internal static class SessionMarkIndexHeavyFogDespawnPatch
{
    private static void Prefix(HeavyFogRepellerPickup __instance)
    {
        try { SessionMarkIndex.OnItemDespawned(__instance); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(LG_ResourceContainer_Storage), nameof(LG_ResourceContainer_Storage.OnItemAdded))]
internal static class SessionMarkIndexContainerAddedPatch
{
    private static void Postfix(LG_ResourceContainer_Storage __instance, GameObject pickupGO)
    {
        try { SessionMarkIndex.OnContainerItemAdded(__instance, pickupGO); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(LG_ResourceContainer_Storage), nameof(LG_ResourceContainer_Storage.OnItemRemoved))]
internal static class SessionMarkIndexContainerRemovedPatch
{
    private static void Prefix(LG_ResourceContainer_Storage __instance, GameObject pickupGO)
    {
        try { SessionMarkIndex.OnContainerItemRemoved(__instance, pickupGO); }
        catch (Exception) { }
    }
}
