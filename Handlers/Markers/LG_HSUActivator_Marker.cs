using Il2CppInterop.Runtime.Attributes;
using LevelGeneration;
using UnityEngine;

namespace Hikaria.ItemMarker.Handlers.Markers
{
    public class LG_HSUActivator_Marker : ItemMarkerBase
    {
        public LG_HSUActivator_Marker(IntPtr ptr) : base(ptr) { }

        [HideFromIl2Cpp]
        public override void SetupNavMarker(Component comp)
        {
            m_hsuActivator = comp.Cast<LG_HSUActivator_Core>();
            m_marker = GuiManager.NavMarkerLayer.PrepareGenericMarker(comp.gameObject);
            m_markerColor = new Color(0.467f, 0.098f, 1f);
            m_markerVisibleUpdateMode = ItemMarkerVisibleUpdateModeType.Manual;
            m_markerStyle = eNavMarkerStyle.PlayerPingGenerator;
            m_terminalItem = m_hsuActivator.m_terminalItem.Cast<LG_GenericTerminalItem>();
            m_markerTitle = m_terminalItem.TerminalItemKey;
            m_markerShowPin = true;

            base.SetupNavMarker(comp);
        }

        [HideFromIl2Cpp]
        protected override void OnManualUpdate()
        {
            if (m_hsuActivator.m_insertHSUInteraction.Cast<LG_GenericCarryItemInteractionTarget>().isActiveAndEnabled)
                AttemptInteract(eNavMarkerInteractionType.Show);
            else
                AttemptInteract(eNavMarkerInteractionType.Hide);
        }

        /// <summary>
        /// A session scan may only light this activator while the game still offers the "insert HSU" interaction; an
        /// activator that is already used is neither lit nor counted. Unreadable state keeps the mark.
        /// </summary>
        [HideFromIl2Cpp]
        internal override bool SessionMarkUsable
        {
            get
            {
                try
                {
                    return m_hsuActivator != null
                        && m_hsuActivator.m_insertHSUInteraction.Cast<LG_GenericCarryItemInteractionTarget>().isActiveAndEnabled;
                }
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

        private LG_HSUActivator_Core m_hsuActivator;
    }
}
