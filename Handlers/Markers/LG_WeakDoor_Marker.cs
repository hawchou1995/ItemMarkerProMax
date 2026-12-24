using AIGraph;
using Hikaria.ItemMarker.Framework;
using Hikaria.ItemMarker.Features;
using Il2CppInterop.Runtime.Attributes;
using LevelGeneration;
using UnityEngine;

namespace Hikaria.ItemMarker.Handlers.Markers
{
    /// <summary>
    /// The ordinary door of the level - <c>LG_WeakDoor</c>, the one that is hacked or forced - as a session-only target. It is
    /// deliberately <em>not</em> the bulkhead controller: that one has its own marker, its own key and its own state, and this
    /// build never answers a weak-door query with it.
    /// <para>
    /// The marker is created once, at the game's own setup point of the door (<see cref="LG_WeakDoor.Setup"/>), and it has no
    /// display of its own: its update mode is <c>Manual</c>, nothing discovers it, and it does not take part in the player's
    /// native ping (<c>m_overridePlayerPing = false</c>, so no <c>ItemMarkerTag</c> is put on the door's colliders). Without a
    /// session mark from <c>NB WEAKDOOR</c> / <c>NB DOOR</c> / <c>NB -A</c> it stays hidden - the mod's normal display is
    /// exactly what it was before this file existed.
    /// </para>
    /// <para>
    /// The one thing it does subscribe to is the door's own state change of the game's door sync, the same native callback
    /// the existing locks marker uses. A <c>Manual</c> marker is never polled by the base update, so without that callback a
    /// door the command lit would keep its icon after the player opened it; with it, the very state change that opens the
    /// door re-evaluates the mark, and the subscription is removed again in <see cref="OnDestroy"/>.
    /// </para>
    /// </summary>
    public class LG_WeakDoor_Marker : ItemMarkerBase
    {
        public LG_WeakDoor_Marker(IntPtr ptr) : base(ptr) { }

        [HideFromIl2Cpp]
        public override void SetupNavMarker(Component comp)
        {
            m_door = comp.Cast<LG_WeakDoor>();
            m_markerColor = new Color(0.66f, 0.55f, 0.42f);
            m_markerVisibleUpdateMode = ItemMarkerVisibleUpdateModeType.Manual;
            m_markerStyle = eNavMarkerStyle.LocationBeacon;
            m_markerTitle = FacilityKind;
            m_markerShowPin = true;

            // This marker is a pure session marker: the player's own ping must not be answered by it. With the base
            // override on, every collider of the door would carry an ItemMarkerTag and a ping would light this icon for
            // its fade-out window - a second, unproven source for a door the session command did not name. Off, the game
            // keeps its own ping behaviour and this marker is only ever lit by SetSessionHighlight.
            m_overridePlayerPing = false;

            base.SetupNavMarker(comp);

            // The base call above is where the native marker exists; only from here on may the door's own state change call
            // back into this marker. Manual markers are not polled, so this subscription is the refresh path (see
            // OnDoorStateChange) and OnDestroy removes exactly it again.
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

        /// <summary>
        /// The kind an explicit query has to name. A constant of this type, so both machines identify the door by the same text
        /// and a plain <c>NB</c> never selects it (see <see cref="SessionMarkVisibility.ExplicitFacilityKind"/>).
        /// </summary>
        [HideFromIl2Cpp]
        internal override string SessionMarkFacilityKind => FacilityKind;

        /// <summary>
        /// The door's own course node: the terminal item the door was built with carries it, and a door without one falls back
        /// to the area it was placed in - the same fallback the item spawn path of this mod already uses. Without a node the
        /// door cannot be tied to a zone or a dimension, and a session scan refuses it instead of guessing.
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
                    // A half-built door simply has no node yet; the area below is the fallback.
                }

                return SessionMarkFacilityNode.AreaOf(this);
            }
        }

        /// <summary>
        /// Whether this door is still a barrier - the very condition <see cref="OnManualUpdate"/> paints it with. An open,
        /// unlocked, opening or destroyed door is neither lit nor counted, so the terminal never reports a hit the player
        /// cannot use. Unreadable state keeps the mark.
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
        /// The one display rule of this door: a barrier is drawn <em>only</em> while an explicit session command is what
        /// asked for it. The base update does not poll a <c>Manual</c> marker, so this answers through
        /// <see cref="RefreshSessionDisplay"/> - the same call the door's own state change makes - and the two can never
        /// disagree about when the icon is due.
        /// </summary>
        [HideFromIl2Cpp]
        protected override void OnManualUpdate() => RefreshSessionDisplay();

        /// <summary>
        /// The door's own sync reported a state change - the native callback of <c>iLG_Door_Sync</c>, the one the existing
        /// locks marker uses as well. The door may just have been opened, unlocked, destroyed or glued, and the icon has to
        /// follow that in the same frame instead of staying where the session command last put it.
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
        /// (never marked by a command, or <c>-R</c> / a new run cleared it), an unreadable state, or a door the player can
        /// already walk through. Reads the game's own sync state, so the display rule and the usability answer agree.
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
        /// The one place that writes the icon: one door state in, the session decision (<see cref="SessionMarkVisibility.SessionDoorShows"/>)
        /// out. Every path - the base hook, the door's own state change - ends here, so the two can never disagree.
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

        /// <summary>The key this marker answers to and the kind the wire carries. Same text, one definition.</summary>
        internal const string FacilityKind = Framework.SessionMarkFacilityKind.WeakDoor;

        private LG_WeakDoor m_door;

        // The two objects the door callback subscription consists of, kept so OnDestroy can undo exactly that subscription
        // instead of cancelling a lookalike: the sync wrapper the call was made on, and the IL2CPP delegate instance that was
        // really handed to the native side.
        private iLG_Door_Sync m_doorSync;
        private Il2CppSystem.Action<pDoorState, bool> m_doorStateHandler;
    }
}
