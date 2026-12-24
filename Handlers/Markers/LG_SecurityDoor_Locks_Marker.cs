using Hikaria.ItemMarker.Framework;
using Il2CppInterop.Runtime.Attributes;
using LevelGeneration;
using UnityEngine;

namespace Hikaria.ItemMarker.Handlers.Markers
{
    public class LG_SecurityDoor_Locks_Marker : ItemMarkerBase
    {
        public LG_SecurityDoor_Locks_Marker(IntPtr ptr) : base(ptr) { }

        [HideFromIl2Cpp]
        public override void SetupNavMarker(Component comp)
        {
            m_locks = comp.Cast<LG_SecurityDoor_Locks>();
            m_door = m_locks.m_door;
            m_marker = GuiManager.NavMarkerLayer.PlaceCustomMarker(NavMarkerOption.WaypointTitle, m_locks.m_intOpenDoor.gameObject, string.Empty, 0, false);
            m_markerColor = new Color(0.467f, 0.098f, 1f);
            m_markerVisibleUpdateMode = ItemMarkerVisibleUpdateModeType.Manual;
            m_terminalItem = m_door.m_terminalItem.Cast<LG_GenericTerminalItem>();
            m_markerTitle = m_terminalItem.TerminalItemKey;
            m_markerStyle = eNavMarkerStyle.LocationBeacon;
            // The icon uses the shared [Markers] baseline (there is no per-type icon size), but this marker's title must
            // keep the size/offset it had upstream: the door's historical holder scale was smaller than the shared one, so
            // its title baseline is declared here (before base.SetupNavMarker runs) and the historical title scale after
            // it. Only the title compensation uses that value; the icon stays on the shared baseline.
            SetTitleHolderBaseline(MarkerTitleGeometry.SecurityDoorHolderBaseline);
            m_locks.add_OnApproached((Action)OnApproached);
            m_door.m_sync.add_OnDoorStateChange((Action<pDoorState, bool>)OnDoorStateChange);
            m_overridePlayerPing = false;
            m_markerShowPin = true;

            base.SetupNavMarker(comp);

            m_marker.SetVisualStates(NavMarkerOption.WaypointTitle, NavMarkerOption.WaypointTitle, NavMarkerOption.Empty);
            m_stateOptions = m_marker.m_stateOptions;

            // The prefab title scale 1 is replaced by 1.75 here. Going through the base hook (instead of writing the
            // transform) keeps that 1.75 as the title baseline while the holder-scale compensation stays applied, so a
            // later [Markers] icon-size change cannot reset the title to the prefab value 1.
            SetTitleBaseLocalScale(Vector3.one * 1.75f);
            m_marker.m_title.fontSizeMax = 50;
            m_marker.m_title.fontSizeMin = 15;
        }

        [HideFromIl2Cpp]
        private void OnApproached()
        {
            IsDiscovered = true;
        }

        [HideFromIl2Cpp]
        private void OnDoorStateChange(pDoorState state, bool isRecall)
        {
            if (!IsDiscovered)
            {
                AttemptInteract(eNavMarkerInteractionType.Hide);
                return;
            }

            OnManualUpdate();
        }

        [HideFromIl2Cpp]
        protected override void OnManualUpdate()
        {
            switch (m_door.m_sync.GetCurrentSyncState().status)
            {
                case eDoorStatus.Closed_LockedWithBulkheadDC:
                    m_markerColor = ColorExt.Hex("#92A9B7");
                    m_marker.SetColor(m_markerColor);
                    m_markerTitle = $"<color=orange>::REQ::</color>\n<color=white>{m_locks.LinkedBulkheadDoorController.PublicName}</color>";
                    m_marker.SetTitle(m_markerTitle);
                    AttemptInteract(eNavMarkerInteractionType.Show);
                    break;
                case eDoorStatus.Closed_LockedWithKeyItem:
                    m_markerColor = ColorExt.Hex("#FF9DE7");
                    m_marker.SetColor(m_markerColor);
                    m_markerTitle = $"<color=orange>::REQ::</color>\n<color=white>{m_locks.m_gateKeyItemNeeded.PublicName}</color>";
                    m_marker.SetTitle(m_markerTitle);
                    AttemptInteract(eNavMarkerInteractionType.Show);
                    break;
                case eDoorStatus.Closed_LockedWithPowerGenerator:
                    m_markerColor = ColorExt.Hex("#FFA500");
                    m_marker.SetColor(m_markerColor);
                    m_markerTitle = $"<color=orange>::REQ::</color>\n<color=white>{m_locks.m_powerGeneratorNeeded.PublicName}</color>";
                    m_marker.SetTitle(m_markerTitle);
                    AttemptInteract(eNavMarkerInteractionType.Show);
                    break;
                case eDoorStatus.Unlocked:
                case eDoorStatus.Open:
                case eDoorStatus.Opening:
                case eDoorStatus.Closed:
                default:
                    AttemptInteract(eNavMarkerInteractionType.Hide);
                    break;
            }
        }

        /// <summary>
        /// A session scan may only light this door while it still requires something - the three locked states
        /// <see cref="OnManualUpdate"/> shows it in. An already unlocked or open door is neither lit nor counted, and the
        /// "::REQ::" title/colour work stays exactly where it is: the session command never rewrites this marker's text.
        /// Unreadable state keeps the mark.
        /// </summary>
        [HideFromIl2Cpp]
        internal override bool SessionMarkUsable
        {
            get
            {
                try
                {
                    return m_door != null && RequiresKeyOrPower(m_door.m_sync.GetCurrentSyncState().status);
                }
                catch (Exception) { return true; }
            }
        }

        /// <summary>The door states the upstream marker shows (see the switch in <see cref="OnManualUpdate"/>).</summary>
        [HideFromIl2Cpp]
        private static bool RequiresKeyOrPower(eDoorStatus status)
            => status == eDoorStatus.Closed_LockedWithBulkheadDC
                || status == eDoorStatus.Closed_LockedWithKeyItem
                || status == eDoorStatus.Closed_LockedWithPowerGenerator;

        [HideFromIl2Cpp]
        protected override void OnDevUpdate()
        {
            OnManualUpdate();
        }

        private LG_SecurityDoor_Locks m_locks;
        private LG_SecurityDoor m_door;
    }
}
