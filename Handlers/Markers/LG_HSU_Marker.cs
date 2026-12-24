using Il2CppInterop.Runtime.Attributes;
using LevelGeneration;
using UnityEngine;

namespace Hikaria.ItemMarker.Handlers.Markers
{
    public class LG_HSU_Marker : ItemMarkerBase
    {
        public LG_HSU_Marker(IntPtr ptr) : base(ptr) { }

        [HideFromIl2Cpp]
        public override void SetupNavMarker(Component comp)
        {
            m_hsu = comp.Cast<LG_HSU>();
            m_marker = GuiManager.NavMarkerLayer.PrepareGenericMarker(comp.gameObject);
            m_markerColor = new Color(0.467f, 0.098f, 1f);
            m_markerVisibleUpdateMode = ItemMarkerVisibleUpdateModeType.Manual;
            m_markerStyle = eNavMarkerStyle.PlayerPingHSU;
            m_terminalItem = m_hsu.m_terminalItem.Cast<LG_GenericTerminalItem>();
            m_markerTitle = m_terminalItem.TerminalItemKey;
            m_markerShowPin = true;

            base.SetupNavMarker(comp);
        }

        // Unchanged upstream display rule; the session command reads the very same condition through SessionMarkUsable
        // below, so a used-up HSU is neither lit nor counted and the normal display of this marker does not change at all.
        [HideFromIl2Cpp]
        protected override void OnManualUpdate()
        {
            if (m_hsu.m_pickupSampleInteraction.IsActive)
                AttemptInteract(eNavMarkerInteractionType.Show);
            else
                AttemptInteract(eNavMarkerInteractionType.Hide);
        }

        /// <summary>
        /// A session scan may only light this HSU while the game still offers the sample interaction. An HSU whose sample
        /// was taken stays dark and is not counted; an unreadable state keeps the mark instead of dropping it wrongly.
        /// </summary>
        [HideFromIl2Cpp]
        internal override bool SessionMarkUsable
        {
            get
            {
                try { return m_hsu != null && m_hsu.m_pickupSampleInteraction.IsActive; }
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

        private LG_HSU m_hsu;
    }
}
