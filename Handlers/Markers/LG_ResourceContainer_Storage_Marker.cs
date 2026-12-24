using AIGraph;
using Hikaria.ItemMarker.Framework;
using Hikaria.ItemMarker.Features;
using Il2CppInterop.Runtime.Attributes;
using LevelGeneration;
using UnityEngine;

namespace Hikaria.ItemMarker.Handlers.Markers
{
    /// <summary>
    /// The box body of a resource container (<c>LG_ResourceContainer_Storage</c>) as one session-only target. It exists so an
    /// explicit query can point at the container itself - the thing a teammate has to walk to - which the mod had no marker
    /// for: <c>ItemInLevel_Marker</c> marks what is <em>inside</em> a box, one entry per item.
    /// <para>
    /// One storage produces exactly one of these markers, created once at the container's own setup point
    /// (<see cref="LG_ResourceContainer_Storage.Setup"/>), so a box holding four items is still one container icon plus the
    /// four item icons of the unopened-box rule - never one container icon per item. An empty box therefore contributes one
    /// facility target and no item at all; nothing here ever invents a resource entry, and the entry it does produce is a
    /// facility (<see cref="SessionMarkIdentityKind.PlacedBlock"/> with the fixed kind text) which no resource filter can
    /// select - <c>NB RES</c> answers with resources, <c>NB CONTAINER</c> with boxes, <c>NB -A</c> with both, and the two are
    /// never the same entry.
    /// </para>
    /// <para>
    /// No display of its own: <c>Manual</c>, no game callback that shows it, nothing that discovers it.
    /// </para>
    /// </summary>
    public class LG_ResourceContainer_Storage_Marker : ItemMarkerBase
    {
        public LG_ResourceContainer_Storage_Marker(IntPtr ptr) : base(ptr) { }

        [HideFromIl2Cpp]
        public override void SetupNavMarker(Component comp)
        {
            m_storage = comp.Cast<LG_ResourceContainer_Storage>();
            m_markerColor = new Color(0.45f, 0.75f, 0.55f);
            m_markerVisibleUpdateMode = ItemMarkerVisibleUpdateModeType.Manual;
            m_markerStyle = eNavMarkerStyle.LocationBeacon;
            m_markerTitle = FacilityKind;
            m_markerShowPin = true;

            base.SetupNavMarker(comp);
        }

        [HideFromIl2Cpp]
        internal override string SessionMarkFacilityKind => FacilityKind;

        /// <summary>
        /// A box body has no display of its own: without a session mark it is dark, and with one the single periodic session pass
        /// decides it - zone, floor, distance and the mark itself. Nothing here can light it early, so the box body keeps exactly
        /// the behaviour it had and this file never widens the container coverage.
        /// </summary>
        [HideFromIl2Cpp]
        protected override void OnManualUpdate()
        {
            if (!SessionMarkHighlighted)
                AttemptInteract(eNavMarkerInteractionType.Hide);
        }

        /// <summary>
        /// The node the container was registered under: the container's own core carries it
        /// (<c>iLG_ResourceContainer_Core.SpawnNode</c>), which is the value the level generator handed the storage when it
        /// placed it. A container whose core is not readable yet falls back to the area it sits in; one this machine cannot
        /// place at all is refused by the scan instead of being marked somewhere it does not live.
        /// </summary>
        [HideFromIl2Cpp]
        public override AIG_CourseNode CourseNode
        {
            get
            {
                try
                {
                    iLG_ResourceContainer_Core core = m_storage != null ? m_storage.m_core : null;
                    AIG_CourseNode node = core != null ? core.SpawnNode : null;
                    if (node != null)
                        return node;
                }
                catch (Exception)
                {
                }

                return SessionMarkFacilityNode.AreaOf(this);
            }
        }

        /// <summary>
        /// The number of items the container currently holds, as the game counts them. Read-only, and only used to keep the
        /// "one container, not one per item" rule visible: the marker is one marker whatever this answers, and the items
        /// inside keep their own markers and their own unopened-box flashing.
        /// </summary>
        [HideFromIl2Cpp]
        internal int ItemCount
        {
            get
            {
                try
                {
                    return m_storage != null ? m_storage.m_numberOfItems : 0;
                }
                catch (Exception)
                {
                    return 0;
                }
            }
        }

        internal const string FacilityKind = Framework.SessionMarkFacilityKind.Container;

        private LG_ResourceContainer_Storage m_storage;
    }
}
