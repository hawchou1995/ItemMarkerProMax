using Il2CppInterop.Runtime.Attributes;
using LevelGeneration;
using UnityEngine;

namespace Hikaria.ItemMarker.Handlers.Markers
{
    public class LG_PowerGenerator_Marker : ItemMarkerBase
    {
        public LG_PowerGenerator_Marker(IntPtr ptr) : base(ptr) { }

        [HideFromIl2Cpp]
        public override void SetupNavMarker(Component comp)
        {
            m_gene = comp.Cast<LG_PowerGenerator_Core>();
            m_gene.add_OnSyncStatusChanged((Action<ePowerGeneratorStatus>)OnSyncStateChange);

            m_marker = GuiManager.NavMarkerLayer.PrepareGenericMarker(comp.gameObject);
            m_markerColor = new Color(1f, 0.647f, 0f);
            m_markerVisibleUpdateMode = ItemMarkerVisibleUpdateModeType.Manual;
            m_markerStyle = eNavMarkerStyle.PlayerPingGenerator;
            m_terminalItem = m_gene.m_terminalItem.Cast<LG_GenericTerminalItem>();
            m_markerTitle = m_terminalItem.TerminalItemKey;
            m_markerShowPin = true;

            base.SetupNavMarker(comp);
        }

        [HideFromIl2Cpp]
        private void OnSyncStateChange(ePowerGeneratorStatus status)
        {
            if (!IsDiscovered)
            {
                AttemptInteract(eNavMarkerInteractionType.Hide);
                return;
            }

            if (m_gene.m_powerCellInteraction.Cast<LG_GenericCarryItemInteractionTarget>().isActiveAndEnabled)
                AttemptInteract(eNavMarkerInteractionType.Show);
            else
                AttemptInteract(eNavMarkerInteractionType.Hide);
        }

        [HideFromIl2Cpp]
        protected override void OnManualUpdate()
        {
            if (!m_gene.m_graphics.m_gfxSlot.active)
            {
                AttemptInteract(eNavMarkerInteractionType.Hide);
                return;
            }

            if (m_gene.m_powerCellInteraction.Cast<LG_GenericCarryItemInteractionTarget>().isActiveAndEnabled)
                AttemptInteract(eNavMarkerInteractionType.Show);
            else
                AttemptInteract(eNavMarkerInteractionType.Hide);
        }

        /// <summary>
        /// A session scan may only light this generator while the game still offers the cell interaction and the generator's
        /// own graphics slot is alive - the two conditions <see cref="OnManualUpdate"/> uses to show or hide it. A generator
        /// that already holds its cell is therefore neither lit nor counted, and a defunct one is not woken up either.
        /// Unreadable state keeps the mark.
        /// </summary>
        [HideFromIl2Cpp]
        internal override bool SessionMarkUsable
        {
            get
            {
                try
                {
                    return m_gene != null
                        && m_gene.m_graphics.m_gfxSlot.active
                        && m_gene.m_powerCellInteraction.Cast<LG_GenericCarryItemInteractionTarget>().isActiveAndEnabled;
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

        private LG_PowerGenerator_Core m_gene;
    }
}
