using Il2CppInterop.Runtime.Attributes;
using LevelGeneration;
using UnityEngine;

namespace Hikaria.ItemMarker.Handlers.Markers
{
    public class LG_DisinfectionStation_Marker : ItemMarkerBase
    {
        public LG_DisinfectionStation_Marker(IntPtr ptr) : base(ptr) { }

        [HideFromIl2Cpp]
        public override void SetupNavMarker(Component comp)
        {
            m_station = comp.Cast<LG_DisinfectionStation>();
            m_marker = GuiManager.NavMarkerLayer.PrepareGenericMarker(comp.gameObject);
            m_markerColor = new Color(0.49f, 0.77f, 0.78f);
            m_markerVisibleUpdateMode = ItemMarkerVisibleUpdateModeType.Manual;
            m_markerStyle = eNavMarkerStyle.PlayerPingDisinfection;
            m_terminalItem = m_station.m_terminalItem.Cast<LG_GenericTerminalItem>();
            m_markerTitle = m_terminalItem.TerminalItemKey;
            m_markerShowPin = true;

            base.SetupNavMarker(comp);
        }

        [HideFromIl2Cpp]
        protected override void OnManualUpdate()
        {
            if (m_station.m_interact.IsActive)
                AttemptInteract(eNavMarkerInteractionType.Show);
            else
                AttemptInteract(eNavMarkerInteractionType.Hide);
        }

        /// <summary>
        /// A session scan may only light this station while the game still offers its interaction; a spent station is
        /// neither lit nor counted. Unreadable state keeps the mark.
        /// </summary>
        [HideFromIl2Cpp]
        internal override bool SessionMarkUsable
        {
            get
            {
                try { return m_station != null && m_station.m_interact.IsActive; }
                catch (Exception) { return true; }
            }
        }

        [HideFromIl2Cpp]
        protected override void OnDevUpdate()
        {
            if (m_markerForceVisibleTimer >= Clock.Time)
            {
                AttemptInteract(eNavMarkerInteractionType.Show);
                return;
            }

            OnManualUpdate();
        }

        private LG_DisinfectionStation m_station;
    }
}
