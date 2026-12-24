using AIGraph;
using Hikaria.ItemMarker.Framework;
using Hikaria.ItemMarker.Features;
using Il2CppInterop.Runtime.Attributes;
using LevelGeneration;
using UnityEngine;

namespace Hikaria.ItemMarker.Handlers.Markers
{
    /// <summary>
    /// A security door the existing <c>LG_SecurityDoor_Locks_Marker</c> does not cover. That marker owns the three locked
    /// setups of <c>LG_SecurityDoor_Locks</c> (bulkhead controller, gate key, power generator) and is left exactly as it is;
    /// this one covers the doors those three never see:
    /// <list type="bullet">
    /// <item>the locks set up for a chained puzzle or as a plain "locked, no key" door - they create a locks component, but not
    /// the existing marker;</item>
    /// <item>a security door whose prefab carries no locks component at all.</item>
    /// </list>
    /// A door is never covered twice: the attach points exclude each other by the prefab's own <c>m_locksComp</c> reference
    /// (see <see cref="SessionMarkFacilityDoor"/>), so one door produces exactly one marker and therefore one session entry.
    /// <para>
    /// Like the weak door this marker has no display of its own: <c>Manual</c>, nothing discovers it, and it takes no part in
    /// the player's native ping (<c>m_overridePlayerPing = false</c>, so no <c>ItemMarkerTag</c> is put on the door's
    /// colliders). Without an explicit session query (<c>NB SECDOOR</c> / <c>NB DOOR</c> / <c>NB -A</c>) it stays hidden. The
    /// door's own state change is the refresh path a <c>Manual</c> marker otherwise lacks - the same native callback the
    /// existing locks marker subscribes to - and it is removed again in <see cref="OnDestroy"/>.
    /// </para>
    /// </summary>
    public class LG_SecurityDoor_Marker : ItemMarkerBase
    {
        public LG_SecurityDoor_Marker(IntPtr ptr) : base(ptr) { }

        [HideFromIl2Cpp]
        public override void SetupNavMarker(Component comp)
        {
            m_locks = comp.TryCast<LG_SecurityDoor_Locks>();
            m_door = m_locks != null ? m_locks.m_door : comp.TryCast<LG_SecurityDoor>();
            if (m_door == null)
            {
                // A door whose own component cannot be resolved has nothing to mark, and the attach rule refuses a door that
                // already carries this component (<see cref="SessionMarkFacilityDoor.Attach"/>: one door, one marker). Both
                // paths pass a live door, so this is the defensive case - and it must not leave the component behind, or an
                // unmarkable door would occupy its own host for the rest of the level and no later attempt could host a
                // marker there. Rejecting it here keeps the host free instead of widening what a session query may mark.
                Destroy(this);
                return;
            }

            m_markerColor = new Color(0.55f, 0.62f, 0.72f);
            m_markerVisibleUpdateMode = ItemMarkerVisibleUpdateModeType.Manual;
            m_markerStyle = eNavMarkerStyle.LocationBeacon;
            m_markerTitle = FacilityKind;
            m_markerShowPin = true;

            // A pure session marker: the player's own ping must not be answered by it. With the base override on, every
            // collider of the door would carry an ItemMarkerTag and a ping would light this icon for its fade-out window - a
            // second, unproven source for a door an explicit query did not name. Off, the game keeps its own ping behaviour
            // and this marker is only ever lit by SetSessionHighlight.
            m_overridePlayerPing = false;

            // The marker component always sits on the door, so the identity the scan reads (this component's own position) is
            // the door's position on both attach paths; the appearance still goes through the shared base call with the
            // component that triggered the attach, exactly like every marker of the port.
            base.SetupNavMarker(comp);

            // Only from here on does the native marker exist, so only from here on may the door's own state change call
            // back into this marker. Manual markers are not polled; this is the refresh path and OnDestroy removes it again.
            //
            // Both halves of the subscription are kept, because they have to be the same two objects on the way out: the sync
            // wrapper this call was made on, and the delegate instance that was really handed to the native side. The cast
            // below crosses into Il2CppSystem.Action<T1,T2> through its op_Implicit, which allocates a new IL2CPP delegate -
            // so converting the same method a second time on removal would address a different delegate object.
            m_doorSync = m_door.m_sync;
            if (m_doorSync != null)
            {
                m_doorStateHandler = (Action<pDoorState, bool>)OnDoorStateChange;
                m_doorSync.add_OnDoorStateChange(m_doorStateHandler);
            }
        }

        [HideFromIl2Cpp]
        internal override string SessionMarkFacilityKind => FacilityKind;

        /// <summary>
        /// The door's own course node, with the area it was placed in as the fallback (same rule as the weak door). A door this
        /// machine cannot place is refused by the scan instead of being marked somewhere it does not live.
        /// </summary>
        [HideFromIl2Cpp]
        public override AIG_CourseNode CourseNode
        {
            get
            {
                try
                {
                    iTerminalItem item = m_door != null ? m_door.m_terminalItem : null;
                    AIG_CourseNode node = item != null ? item.SpawnNode : null;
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
        /// Whether this door is still a barrier - the condition <see cref="OnManualUpdate"/> paints it with. The states the
        /// existing locks marker shows are covered by the same rule, so a door the locks family owns is not lit twice: the
        /// locks marker decides for its own doors, this one for its own.
        /// </summary>
        [HideFromIl2Cpp]
        internal override bool SessionMarkUsable
        {
            get
            {
                try
                {
                    return StillBlocks();
                }
                catch (Exception)
                {
                    return true;
                }
            }
        }

        /// <summary>
        /// The one display rule of this door: a barrier is drawn <em>only</em> while an explicit session command is what asked
        /// for it. The base update does not poll a <c>Manual</c> marker, so this answers through
        /// <see cref="RefreshSessionDisplay"/> - the same call the door's own state change makes - and the two can never
        /// disagree about when the icon is due.
        /// </summary>
        [HideFromIl2Cpp]
        protected override void OnManualUpdate() => RefreshSessionDisplay();

        /// <summary>
        /// The door's own sync reported a state change - the native callback of <c>iLG_Door_Sync</c>, the one the existing
        /// locks marker uses as well. A door that just opened, unlocked, broke or was glued must not keep the icon the session
        /// command gave it.
        /// <para>
        /// The state used here is the one the event itself carries, not a second reading of the sync: this callback runs while
        /// the door is changing state, and nothing here depends on the sync already holding the new value when it runs. An
        /// unreadable payload answers <c>None</c>, which is not a barrier, so the icon is dropped rather than kept.
        /// </para>
        /// </summary>
        [HideFromIl2Cpp]
        private void OnDoorStateChange(pDoorState state, bool isRecall)
        {
            eDoorStatus status;
            try
            {
                status = state.status;
            }
            catch (Exception)
            {
                status = eDoorStatus.None;
            }

            ApplyDoorStatus(status);
        }

        /// <summary>
        /// Shows this door while a session mark is set and the door still blocks, and hides it in every other case: no mark
        /// (never marked by a query, or <c>-R</c> / a new run cleared it), an unreadable state, or a door the player can already
        /// walk through. Reads the game's own sync state, so the display rule and the usability answer agree.
        /// </summary>
        [HideFromIl2Cpp]
        private void RefreshSessionDisplay()
        {
            eDoorStatus status;
            try
            {
                status = CurrentStatus();
            }
            catch (Exception)
            {
                status = eDoorStatus.None;
            }

            ApplyDoorStatus(status);
        }

        /// <summary>
        /// The one place that writes the icon: one door state in, the session decision
        /// (<see cref="SessionMarkVisibility.SessionDoorShows"/>) out. Every path - the base hook, the door's own state change -
        /// ends here, so the two can never disagree.
        /// </summary>
        [HideFromIl2Cpp]
        private void ApplyDoorStatus(eDoorStatus status)
        {
            if (m_marker == null)
                return;

            bool shows;
            try
            {
                shows = SessionMarkVisibility.SessionDoorShows(SessionMarkHighlighted, SessionMarkFacilityDoor.StateOf(status));
            }
            catch (Exception)
            {
                // A state this machine cannot read is not a barrier: the icon is dropped, never kept on a guess.
                shows = false;
            }

            AttemptInteract(shows ? eNavMarkerInteractionType.Show : eNavMarkerInteractionType.Hide);
        }

        /// <summary>Reads the door's own sync state. Read-only; nothing is written back to the door.</summary>
        [HideFromIl2Cpp]
        private eDoorStatus CurrentStatus() => m_door.m_sync.GetCurrentSyncState().status;

        [HideFromIl2Cpp]
        private bool StillBlocks() => SessionMarkVisibility.DoorBlocks(SessionMarkFacilityDoor.StateOf(CurrentStatus()));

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

        /// <summary>
        /// Removes exactly the one subscription <see cref="SetupNavMarker"/> made - on the same sync wrapper and with the very
        /// delegate instance the native side received - then runs the base cleanup (marker removal, the three session events and
        /// the manager's registrations). Unsubscribing is what keeps a destroyed door from calling into a marker of the previous
        /// level when the level rebuilds its doors.
        /// </summary>
        protected override void OnDestroy()
        {
            try
            {
                if (m_doorSync != null && m_doorStateHandler != null)
                    m_doorSync.remove_OnDoorStateChange(m_doorStateHandler);
            }
            catch (Exception)
            {
                // The native side is already gone; there is nothing left to unsubscribe from.
            }

            m_doorStateHandler = null;
            m_doorSync = null;

            base.OnDestroy();
        }

        internal const string FacilityKind = Framework.SessionMarkFacilityKind.SecurityDoor;

        private LG_SecurityDoor m_door;
        private LG_SecurityDoor_Locks m_locks;

        // The two objects the door callback subscription consists of, kept so OnDestroy can undo exactly that subscription
        // instead of cancelling a lookalike: the sync wrapper the call was made on, and the IL2CPP delegate instance that was
        // really handed to the native side.
        private iLG_Door_Sync m_doorSync;
        private Il2CppSystem.Action<pDoorState, bool> m_doorStateHandler;
    }
}
