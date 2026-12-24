using AIGraph;
using HarmonyLib;
using Hikaria.ItemMarker.Framework;
using Hikaria.ItemMarker.Handlers.Markers;
using LevelGeneration;
using UnityEngine;

namespace Hikaria.ItemMarker.Features
{
    /// <summary>
    /// The place this build attaches its three session-only facility markers, and the two small readings they share.
    /// <para>
    /// Every attach point is a game <em>setup</em> method - the point at which the level generation registers one instance -
    /// so the work happens once per instance while the level is built, never in a per-frame scene sweep. The twenty-two patches
    /// of the ported feature are untouched and still own their own markers; these hooks only create the markers the port did
    /// not have.
    /// </para>
    /// <para>
    /// A hook never runs away with the game: one unreadable instance is logged once and skipped, and the game's own setup
    /// continues. Nothing here reads a scene, writes a game object's state or shows anything.
    /// </para>
    /// </summary>
    internal static class SessionMarkFacilityNode
    {
        /// <summary>
        /// The area a component was placed in, as its course node. This is the fallback the item spawn path of this mod already
        /// uses when the game has not given an instance its own node; a component in no area has no node and is refused.
        /// </summary>
        internal static AIG_CourseNode AreaOf(Component comp)
        {
            if (comp == null)
                return null;

            try
            {
                LG_Area area = comp.GetComponentInParent<LG_Area>();
                return area != null ? area.m_courseNode : null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// The two readings the added door markers share, and the attach rule that keeps one door covered once.
    /// </summary>
    internal static class SessionMarkFacilityDoor
    {
        /// <summary>
        /// The session-scan state of one door status. The mapping lives here, next to the two markers that read it, so both of
        /// them can never disagree about what "still closed" means; what that state <em>decides</em> is
        /// <see cref="SessionMarkVisibility.DoorBlocks"/>.
        /// </summary>
        internal static SessionMarkDoorState StateOf(eDoorStatus status)
        {
            switch (status)
            {
                case eDoorStatus.Closed:
                case eDoorStatus.TryOpenStuckInGlue:
                case eDoorStatus.TryOpenStuckBroken:
                    return SessionMarkDoorState.Closed;

                case eDoorStatus.Closed_LockedWithKeyItem:
                case eDoorStatus.Closed_LockedWithChainedPuzzle:
                case eDoorStatus.Closed_LockedWithChainedPuzzle_Alarm:
                case eDoorStatus.Closed_LockedWithPowerGenerator:
                case eDoorStatus.Closed_LockedWithBulkheadDC:
                case eDoorStatus.Closed_LockedWithNoKey:
                case eDoorStatus.ChainedPuzzleActivated:
                    return SessionMarkDoorState.ClosedLocked;

                case eDoorStatus.Closed_BrokenCantOpen:
                    return SessionMarkDoorState.ClosedBroken;

                case eDoorStatus.GluedMax:
                    return SessionMarkDoorState.Glued;

                case eDoorStatus.Unlocked:
                case eDoorStatus.Open:
                case eDoorStatus.Opening:
                    return SessionMarkDoorState.Open;

                case eDoorStatus.Destroyed:
                    return SessionMarkDoorState.Gone;

                default:
                    return SessionMarkDoorState.Unknown;
            }
        }

        /// <summary>
        /// Attaches the security-door marker to the door, whatever component triggered it. The marker is hosted by the door
        /// itself, so one door has one marker, one position and therefore one cross-machine identity.
        /// </summary>
        internal static void Attach(LG_SecurityDoor door, LG_SecurityDoor_Locks locks)
        {
            if (door == null)
                return;

            GameObject host = door.gameObject;
            if (host == null)
                return;

            if (host.GetComponent<LG_SecurityDoor_Marker>() != null)
                return;

            host.AddComponent<LG_SecurityDoor_Marker>().SetupNavMarker(locks != null ? locks : (Component)door);
        }

        /// <summary>
        /// Attaches for the two locks setups the existing locks marker does not cover. Their door has no other marker, so this
        /// is the only entry a scan can produce for it; a door the locks family already owns is refused here as well.
        /// </summary>
        internal static void AttachForLocks(LG_SecurityDoor_Locks locks)
        {
            if (locks == null)
                return;

            if (locks.GetComponent<LG_SecurityDoor_Locks_Marker>() != null)
                return;

            Attach(locks.m_door, locks);
        }

        // One line per session is enough for "an instance could not be prepared": a level that trips this would otherwise
        // repeat it for every door and container of the expedition.
        private static bool _failureLogged;

        internal static void ReportFailure(string what, Exception exception)
        {
            if (_failureLogged)
                return;

            _failureLogged = true;
            Logs.LogWarning("A session-mark target could not be prepared on this machine and was skipped ("
                + what + "); the rest of the level is unaffected. This line is written once per session: " + exception.Message);
        }
    }

    /// <summary>
    /// One ordinary door was set up: it becomes a session target under <c>NB WEAKDOOR</c> / <c>NB DOOR</c> / <c>NB -A</c>.
    /// Nothing about the door's own behaviour is touched - no state is written, no callback is subscribed.
    /// </summary>
    [HarmonyPatch(typeof(LG_WeakDoor), nameof(LG_WeakDoor.Setup))]
    internal static class LG_WeakDoor__Setup__SessionMarkPatch
    {
        private static void Postfix(LG_WeakDoor __instance)
        {
            if (__instance == null)
                return;

            try
            {
                if (__instance.GetComponent<LG_WeakDoor_Marker>() != null)
                    return;

                __instance.gameObject.AddComponent<LG_WeakDoor_Marker>().SetupNavMarker(__instance);
            }
            catch (Exception exception)
            {
                SessionMarkFacilityDoor.ReportFailure("weak door", exception);
            }
        }
    }

    /// <summary>
    /// A security door whose prefab carries <em>no</em> locks component. Doors that do carry one belong to the locks family:
    /// their marker is created by the three locked setups of <c>LG_SecurityDoor_Locks</c> (unchanged) or, for the two setups
    /// that family never covered, by the two hooks below. The serialized <c>m_locksComp</c> reference decides that before any
    /// script setup has run, so the rule cannot depend on which setup happens first.
    /// </summary>
    [HarmonyPatch(typeof(LG_SecurityDoor), nameof(LG_SecurityDoor.Setup))]
    internal static class LG_SecurityDoor__Setup__SessionMarkPatch
    {
        private static void Postfix(LG_SecurityDoor __instance)
        {
            if (__instance == null)
                return;

            try
            {
                if (__instance.m_locksComp != null)
                    return;

                SessionMarkFacilityDoor.Attach(__instance, null);
            }
            catch (Exception exception)
            {
                SessionMarkFacilityDoor.ReportFailure("security door", exception);
            }
        }
    }

    /// <summary>
    /// A locks component set up for a chained puzzle: a locked security door the existing locks marker never created a marker
    /// for (it hooks only the bulkhead, gate-key and power-generator setups).
    /// </summary>
    [HarmonyPatch(typeof(LG_SecurityDoor_Locks), nameof(LG_SecurityDoor_Locks.SetupForChainedPuzzle))]
    internal static class LG_SecurityDoor_Locks__SetupForChainedPuzzle__SessionMarkPatch
    {
        private static void Postfix(LG_SecurityDoor_Locks __instance)
        {
            try
            {
                SessionMarkFacilityDoor.AttachForLocks(__instance);
            }
            catch (Exception exception)
            {
                SessionMarkFacilityDoor.ReportFailure("chained-puzzle security door", exception);
            }
        }
    }

    /// <summary>
    /// A locks component set up as "closed, locked, no key": the second locked security-door state the existing locks marker
    /// does not cover.
    /// </summary>
    [HarmonyPatch(typeof(LG_SecurityDoor_Locks), nameof(LG_SecurityDoor_Locks.SetupAsLockedNoKey))]
    internal static class LG_SecurityDoor_Locks__SetupAsLockedNoKey__SessionMarkPatch
    {
        private static void Postfix(LG_SecurityDoor_Locks __instance)
        {
            try
            {
                SessionMarkFacilityDoor.AttachForLocks(__instance);
            }
            catch (Exception exception)
            {
                SessionMarkFacilityDoor.ReportFailure("locked-no-key security door", exception);
            }
        }
    }

    /// <summary>
    /// One resource container was set up: its box body becomes a session target under <c>NB CONTAINER</c> / <c>NB -A</c>. The
    /// storage is the game's own spawn registration point for that container, and the component check keeps it to exactly one
    /// marker per box, however many items end up inside.
    /// </summary>
    [HarmonyPatch(typeof(LG_ResourceContainer_Storage), nameof(LG_ResourceContainer_Storage.Setup))]
    internal static class LG_ResourceContainer_Storage__Setup__SessionMarkPatch
    {
        private static void Postfix(LG_ResourceContainer_Storage __instance)
        {
            if (__instance == null)
                return;

            try
            {
                if (__instance.GetComponent<LG_ResourceContainer_Storage_Marker>() != null)
                    return;

                __instance.gameObject.AddComponent<LG_ResourceContainer_Storage_Marker>().SetupNavMarker(__instance);
            }
            catch (Exception exception)
            {
                SessionMarkFacilityDoor.ReportFailure("resource container", exception);
            }
        }
    }
}
