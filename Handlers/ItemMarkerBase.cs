using AIGraph;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using Hikaria.ItemMarker.Framework;
using Hikaria.ItemMarker.Features;
using Hikaria.ItemMarker.Managers;
using Hikaria.ItemMarker.SessionMarks;
using Il2CppInterop.Runtime.Attributes;
using LevelGeneration;
using Player;
using SNetwork;
using System.Collections;
using UnityEngine;

namespace Hikaria.ItemMarker.Handlers;

public abstract class ItemMarkerBase : MonoBehaviour
{
    public ItemMarkerBase(IntPtr ptr) : base(ptr) { }

    [HideFromIl2Cpp]
    public virtual void SetupNavMarker(Component comp)
    {
        m_marker ??= GuiManager.NavMarkerLayer.PrepareGenericMarker(comp.gameObject);
        m_marker.SetStyle(m_markerStyle);
        // The title is a child of the icon holder in the NavMarkerGeneric prefab, so the icon scale below would drag it
        // along. Capture the untouched prefab title transform first, then keep it at its upstream world size / offset.
        CaptureTitleBaseline();
        // The configured [Markers] multipliers are applied on top of the baselines here. Opacity keeps each marker's
        // own normal / ADS baseline; the icon size comes from one shared baseline, so every managed type is handed the
        // same scale value, compressed by the near-field ratio once the player is closer than 2 m (NearFieldIconScale) so
        // the icon stops growing there while the game's own root curve keeps running. IconManager also normalises every
        // custom sprite: the canvas to the same 4-unit longest side and the visible content into the reference box
        // (IconSpriteGeometry / IconContentNormalization), so the mod's own icons end up one visible size; the game-owned
        // facility sprites stay unmeasured (README 标记外观配置). The baselines themselves stay untouched and the holder
        // scale is always recomputed from them, so reapplying never accumulates.
        ApplyIconHolderScale(force: true);
        m_marker.SetPinEnabled(m_markerShowPin);
        m_marker.SetColor(m_markerColor);
        m_marker.SetAlpha(EffectiveAlpha);
        m_marker.SetVisible(false);
        m_marker.m_title.fontSizeMax = m_markerTitleFontSize;
        m_marker.m_title.fontSizeMin = m_markerTitleFontSize;
        m_terminalItem ??= comp.GetComponentInChildren<LG_GenericTerminalItem>();
        if (m_terminalItem != null && m_terminalItem.SpawnNode == null)
        {
            var area = m_terminalItem.GetComponentInParent<LG_Area>();
            if (area != null)
                m_terminalItem.SpawnNode = area.m_courseNode;
        }
        if (!string.IsNullOrEmpty(m_markerTitle))
            m_marker.SetTitle(m_markerTitle);
        else if (m_terminalItem != null && !string.IsNullOrEmpty(m_terminalItem.TerminalItemKey))
            m_marker.SetTitle(m_terminalItem.TerminalItemKey);
        else
            m_marker.SetTitle(comp.gameObject.name);
        m_marker.m_title.rectTransform.sizeDelta = new Vector2(m_marker.m_title.rectTransform.sizeDelta.x * 5f, m_marker.m_title.rectTransform.sizeDelta.y);
        if (m_markerAlwaysShowTitle)
        {
            m_marker.m_stateOptions[(int)NavMarkerState.Visible] |= NavMarkerOption.Title;
        }
        if (m_markerAlwaysShowDistance)
        {
            m_marker.m_stateOptions[(int)NavMarkerState.Visible] |= NavMarkerOption.Distance;
        }
        m_stateOptions = m_marker.m_stateOptions;
        if (m_overridePlayerPing)
        {
            foreach (var collider in comp.GetComponentsInChildren<Collider>(true))
            {
                if (collider.GetComponent<ItemMarkerTag>() == null)
                    collider.gameObject.AddComponent<ItemMarkerTag>().Setup(this);
            }
        }

        enabled = m_markerVisibleUpdateMode == ItemMarkerVisibleUpdateModeType.World || m_markerVisibleUpdateMode == ItemMarkerVisibleUpdateModeType.Custom;
        if (!enabled)
            CoroutineManager.StartCoroutine(UpdateMarkerAlphaCoroutine().WrapToIl2Cpp());
        SNetEventAPI.OnResetSession += OnResetSession;
        SNetEventAPI.OnRecallComplete += OnRecallComplete;
        SNetEventAPI.OnBufferCommand += OnBufferCommand;
        ItemMarkerManager.RegisterItemMarkerAutoUpdate(this);
        if (m_terminalItem != null)
            ItemMarkerManager.RegisterTerminalItemMarker(m_terminalItem.GetInstanceID(), this);
        ItemMarkerManager.RegisterItemMarker(this);
        if (m_sessionHost == null && comp != null)
            m_sessionHost = comp;
        SessionMarkIndex.OnMarkerRegistered(this, comp);
    }

    /// <summary>The native component that hosted this marker; the index reads it for seeding existing markers.</summary>
    [HideFromIl2Cpp]
    internal Component SessionMarkHost => m_sessionHost;

    [HideFromIl2Cpp]
    public virtual bool OnPlayerPing()
    {
        if (!IsDiscovered && m_discoverOnPlayerPing)
            IsDiscovered = true;

        // The window is opened first, then the show and the native ping follow in that order: a marker the player has not
        // discovered (one this mod only marks for a session command) must not be held back by the session gate during the very
        // ping that asks for it, and the temporary display is the game's own, not the session layer.
        m_markerForceVisibleTimer = Clock.Time + m_markerPlayerPingFadeOutTime;
        AttemptInteract(eNavMarkerInteractionType.Show);
        m_marker.Ping(m_markerPlayerPingFadeOutTime);

        if (!enabled)
            CoroutineManager.StartCoroutine(HideDelay(m_markerPlayerPingFadeOutTime + 0.01f).WrapToIl2Cpp());

        return true;
    }

    [HideFromIl2Cpp]
    public virtual bool OnTerminalPing()
    {
        if (!IsDiscovered && m_discoverOnTerminalPing)
            IsDiscovered = true;

        // Same order as the player ping: the window first, then the show and the native ping - see OnPlayerPing.
        m_markerForceVisibleTimer = Clock.Time + m_markerTerminalPingFadeOutTime;
        AttemptInteract(eNavMarkerInteractionType.Show);
        m_marker.Ping(m_markerTerminalPingFadeOutTime);

        if (!enabled)
            CoroutineManager.StartCoroutine(HideDelay(m_markerTerminalPingFadeOutTime + 0.01f).WrapToIl2Cpp());

        return true;
    }

    /// <summary>
    /// Course-node gate of this marker, unchanged: an instance within the configured number of nodes of the player's own node
    /// shows, every other one hides. The session source is deliberately not consulted here: a marker it lights on its own has
    /// no other source and is written by the one periodic session pass instead, so an event can never paint a different answer
    /// for the same marker in the same frame, and a marker the player discovered keeps exactly this rule.
    /// </summary>
    [HideFromIl2Cpp]
    public virtual void OnPlayerCourseNodeChanged(AIG_CourseNode newNode)
    {
        if (!IsDiscovered && !m_sessionHighlighted)
            return;

        if (SessionMarkOnlyDisplay)
            return;

        AIG_CourseNode node = CourseNode;
        if (newNode == null || node == null || node.m_zone == null)
        {
            AttemptInteract(eNavMarkerInteractionType.Hide);
            return;
        }
        if (AIG_CourseGraph.GetDistanceBetweenToNodes(node, LocalPlayerAgent.CourseNode) <= m_markerVisibleCourseNodeDistance)
            AttemptInteract(eNavMarkerInteractionType.Show);
        else
            AttemptInteract(eNavMarkerInteractionType.Hide);
    }

    /// <summary>
    /// Zone gate of this marker, unchanged: a marker of the player's zone shows, every other one hides - that is the upstream
    /// rule, and no session flag widens it any more. An explicitly queried other-zone facility is still recorded as that zone's
    /// mark (the entry, its zone and its sharing are the scan's business), but it is painted when the player really is in that
    /// zone, by the one periodic session pass. <c>-R</c> and a new run clear the session flag and the plain rule takes over.
    /// </summary>
    [HideFromIl2Cpp]
    public virtual void OnPlayerZoneChanged(LG_Zone newZone)
    {
        if (!IsDiscovered && !m_sessionHighlighted)
            return;

        if (SessionMarkOnlyDisplay)
            return;

        AIG_CourseNode node = CourseNode;
        if (newZone == null || node == null || node.m_zone == null)
        {
            AttemptInteract(eNavMarkerInteractionType.Hide);
            return;
        }
        if (node.m_zone.ID == newZone.ID)
            AttemptInteract(eNavMarkerInteractionType.Show);
        else
            AttemptInteract(eNavMarkerInteractionType.Hide);
    }

    /// <summary>
    /// Dimension gate of this marker, unchanged: a marker on the player's floor shows, every other one hides. The session
    /// source is not consulted here at all - a marker it lights on its own has no other source and is written by the one
    /// periodic pass instead, and a marker the player discovered keeps exactly this rule.
    /// </summary>
    [HideFromIl2Cpp]
    public virtual void OnPlayerDimensionChanged(Dimension newDim)
    {
        if (!IsDiscovered && !m_sessionHighlighted)
            return;

        // The session layer is not decided by an event any more: the 0.2 s pass owns it, so nothing here can write a
        // different answer for the same marker in the same frame.
        if (SessionMarkOnlyDisplay)
            return;

        AIG_CourseNode node = CourseNode;
        if (newDim == null || node == null || node.m_dimension == null)
        {
            AttemptInteract(eNavMarkerInteractionType.Hide);
            return;
        }
        if (node.m_dimension.DimensionIndex == newDim.DimensionIndex)
            AttemptInteract(eNavMarkerInteractionType.Show);
        else
            AttemptInteract(eNavMarkerInteractionType.Hide);
    }

    [HideFromIl2Cpp]
    internal void OnTerminalItemKeyUpdate(string key)
    {
        if (m_markerTitleUseTerminalItemKey)
            m_marker.SetTitle(key);
    }

    /// <summary>
    /// The live item this marker belongs to, or null for a facility marker. The session scan uses it for the facts only an
    /// item has: its container, its pickup state and its public name.
    /// </summary>
    [HideFromIl2Cpp]
    internal virtual ItemInLevel SessionMarkItemSource => null;

    /// <summary>
    /// Whether this instance may be session-marked right now. An item that was picked up (or is otherwise not placed in the
    /// level) is not eligible, which is what keeps the existing pickup / put-back rules in charge.
    /// </summary>
    [HideFromIl2Cpp]
    internal virtual bool SessionMarkEligible => true;

    /// <summary>
    /// Whether this marker's own game state allows a session scan to light it right now. A facility that is used up -
    /// a generator that already holds its cell, a bulkhead that is no longer interactive, a door that is already open,
    /// an HSU whose sample is gone - answers false, so the scan neither highlights nor counts it: the terminal never
    /// reports a hit the player cannot see, and the session mark also never wakes a defunct device. The base answer is
    /// "always usable" (items and terminals); the manual facility markers report the very condition their own update
    /// uses. Read-only, and deliberately independent of distance, camera, ADS and opacity - the game keeps deciding
    /// those for any marker that is visible.
    /// </summary>
    [HideFromIl2Cpp]
    internal virtual bool SessionMarkUsable => true;

    /// <summary>The terminal item key this marker already resolved, used as the scan's matching key.</summary>
    [HideFromIl2Cpp]
    internal LG_GenericTerminalItem SessionMarkTerminalItem => m_terminalItem;

    /// <summary>Title this marker shows today; the facility families are matched on it, exactly like the reference terminal did.</summary>
    [HideFromIl2Cpp]
    internal string SessionMarkTitleText => MarkerTitle;

    /// <summary>
    /// The fixed facility kind an <em>explicit</em> session query has to name, or null for the markers that existed before the
    /// session command (those are selected by their own terminal key and title words, exactly as the reference terminal did).
    /// A kind is what both machines identify the instance by, so it is a constant of the marker type and never the live
    /// title; and the session scan refuses a kind unless the player named it or scanned with <c>-A</c>, which is what keeps
    /// the added door and container bodies out of a plain <c>NB</c>.
    /// </summary>
    [HideFromIl2Cpp]
    internal virtual string SessionMarkFacilityKind => null;

    /// <summary>Whether this marker is lit by a session command right now (read-only; the write path stays SetSessionHighlight).</summary>
    [HideFromIl2Cpp]
    internal bool SessionMarkHighlighted => m_sessionHighlighted;

    /// <summary>
    /// True while the session command is this marker's <em>only</em> display source: it carries a session mark and the player has
    /// not discovered the instance himself. Exactly that layer is decided by the one periodic session pass
    /// (<see cref="RefreshSessionMarkVisibility"/>) - the marker's own update and its three event gates deliberately return early
    /// for it, so no second writer can produce a different answer for the same marker in the same frame. Every other marker keeps
    /// the rules it always had, and the session source is never consulted for it.
    /// </summary>
    [HideFromIl2Cpp]
    internal bool SessionMarkOnlyDisplay => m_sessionHighlighted && !IsDiscovered;

    /// <summary>
    /// The node this marker's visibility rules should use. Normally the instance's own course node; a session mark whose own
    /// node is unknown falls back to the same two proofs the scan used to accept it - the node its terminal item carries and
    /// the area it is parented to (the reference's <c>FindParentArea</c>). Only the session gates read this; without a session
    /// mark every rule keeps reading <see cref="CourseNode"/>, so the mod's normal display cannot change.
    /// </summary>
    [HideFromIl2Cpp]
    internal AIG_CourseNode SessionMarkNode
    {
        get
        {
            AIG_CourseNode own = CourseNode;
            if (own != null)
                return own;

            if (m_terminalItem != null)
            {
                AIG_CourseNode spawned = m_terminalItem.SpawnNode;
                if (spawned != null)
                    return spawned;

                AIG_CourseNode fromTerminalArea = SessionMarkFacilityNode.AreaOf(m_terminalItem);
                if (fromTerminalArea != null)
                    return fromTerminalArea;
            }

            return SessionMarkFacilityNode.AreaOf(this);
        }
    }

    /// <summary>
    /// Whether this marker found it cannot serve its instance at all and destroyed itself while being set up. The session
    /// scan asks once per instance and remembers the answer for the rest of the level, so a command never adds (and
    /// immediately destroys) one component per command for an instance that refused the first one.
    /// </summary>
    [HideFromIl2Cpp]
    internal bool SessionMarkHostRefused => m_sessionHostRefused;

    /// <summary>Called by a marker that is about to destroy itself: the instance refused this marker for good.</summary>
    [HideFromIl2Cpp]
    internal void SessionMarkRefuseHost() => m_sessionHostRefused = true;

    /// <summary>
    /// Turns the session mark on or off. It is the only write path: on, the marker registers itself with the manager and
    /// re-evaluates its visibility immediately (so the next frame paints it); off, it unregisters and re-evaluates, which is
    /// what makes <c>-R</c> drop only session marks and leave a normally discovered item exactly as it was.
    /// <para>
    /// <paramref name="crossZone"/> records what was queried; it does not widen the display. NB-only markers are visible
    /// throughout the player's own zone and dimension until normal discovery takes over.
    /// <paramref name="provenZoneId"/> and <paramref name="provenDimension"/> are the placement the scan proved for this
    /// instance; they are what the one session gate uses when the marker's own course node cannot prove either one (see
    /// <see cref="TrySessionMarkPlacement"/>). All of them are always cleared together with the highlight itself, so none of
    /// them can survive a <c>-R</c>, a rollback, a new run or a teammate's entry from another zone.
    /// </para>
    /// <para>
    /// The proof is "a dimension the scan could read", never "a non-zero zone": zone id 0 is the level's own spawn zone, and
    /// treating it as "unknown" is what hid every session mark of the first zone while it looked unproven. An unprovable
    /// dimension leaves the marker on its own gates instead.
    /// </para>
    /// <para>
    /// Re-evaluation goes through <see cref="RefreshSessionMarkVisibility"/>: a marker that carries nothing but the session
    /// source is written to the state the one session gate answers, and only when that state changed - no title is
    /// rewritten and nothing is measured for a marker whose icon already shows the right thing.
    /// </para>
    /// </summary>
    [HideFromIl2Cpp]
    internal void SetSessionHighlight(bool highlighted, bool crossZone = false, int provenZoneId = 0,
        int provenDimension = -1)
    {
        bool requestedCrossZone = highlighted && crossZone;
        bool proven = highlighted && provenDimension >= 0;
        int requestedZoneId = proven ? provenZoneId : SessionMarkVisibility.UnknownZone;
        int requestedDimension = proven ? provenDimension : -1;
        bool changed = m_sessionHighlighted != highlighted
            || m_sessionCrossZone != requestedCrossZone
            || m_sessionZoneId != requestedZoneId
            || m_sessionDimension != requestedDimension;
        m_sessionHighlighted = highlighted;
        m_sessionCrossZone = requestedCrossZone;
        m_sessionZoneId = requestedZoneId;
        m_sessionDimension = requestedDimension;
        m_sessionPlacementProven = proven;

        if (highlighted)
            ItemMarkerManager.RegisterSessionHighlight(this);
        else
        {
            ItemMarkerManager.UnregisterSessionHighlight(this);
            CancelSessionShow();
        }

        if (changed && !IsDiscovered)
            RefreshSessionMarkVisibility(false);
    }

    /// <summary>
    /// Re-evaluates the display of one marker for the session source. A marker the session command alone lights is written to
    /// the state the single session gate answers; every other marker keeps the rules it always had.
    /// <para>
    /// Two callers: the session runtime's 0.2 s pass (<paramref name="periodic"/> true), which touches nothing but that
    /// session-only layer, and an immediate refresh for an undiscovered marker whose session state just changed.
    /// Discovered markers retain their own display without a title or visibility rewrite from a command.
    /// </para>
    /// </summary>
    [HideFromIl2Cpp]
    internal void RefreshSessionMarkVisibility(bool periodic)
    {
        if (m_marker == null)
            return;

        if (SessionMarkOnlyDisplay)
        {
            if (!periodic)
            {
                // Show is the gate: AttemptInteract demotes it to Hide whenever the session placement does not hold, so no
                // caller - an event, a command or a ForceUpdate - can bypass that one decision.
                AttemptInteract(eNavMarkerInteractionType.Show);
                return;
            }

            // Check the zone and dimension before reading game-specific eligibility.
            WriteVisible(SessionMarkSpaceAllows() && SessionMarkInstanceAllows()
                ? eNavMarkerInteractionType.Show
                : eNavMarkerInteractionType.Hide);
            return;
        }

        // A discovered marker, or one without a session mark, belongs to its own rules. The periodic pass has nothing to
        // re-evaluate for it, and rewriting its title twice a second is exactly the cost this build removes.
        if (periodic)
            return;

        ForceUpdate();
    }

    /// <summary>
    /// Whether this instance may carry a mark at all right now. It is asked only after the placement already allowed it, and only
    /// by the 0.2 s pass: an item that is not placed in the level any more (picked up, carried, put away), or a facility whose own
    /// game state reports it used up or open, answers false. Those are the very answers its own update already uses, so the pass
    /// can never light something the marker itself would have hidden. An item inside a closed container is still placed in the
    /// level, so the closed-box marks of a scan stay exactly as they are.
    /// </summary>
    [HideFromIl2Cpp]
    private bool SessionMarkInstanceAllows()
    {
        try
        {
            return SessionMarkEligible && SessionMarkUsable;
        }
        catch (Exception)
        {
            // An unreadable instance state is not a target.
            return false;
        }
    }

    /// <summary>
    /// NB-only marks have no distance or expiry: the current zone and dimension must match. Ordinary discovery and native
    /// Ping retain their own visibility rules; keep the live tracking check without sampling its position.
    /// </summary>
    [HideFromIl2Cpp]
    private bool SessionMarkSpaceAllows()
    {
        if (!SessionMarkOnlyDisplay)
            return true;

        // Dev mode draws every marker of this mod on purpose, and a native ping's window is the game's own temporary
        // display of an instance - neither is the session layer.
        if (ItemMarkerManager.DevMode || m_markerForceVisibleTimer >= Clock.Time)
            return true;

        SessionMarkLocalView view = SessionMarkRuntime.LocalView;
        if (view == null || !view.Valid || m_marker == null)
            return false;

        if (!TrySessionMarkPlacement(out int zoneId, out int dimension) || !view.Contains(zoneId, dimension))
            return false;

        try
        {
            return m_marker.TrackingTrans != null;
        }
        catch (Exception)
        {
            // A dead handle or an unreadable transform is "not here": the session layer never draws on a guess.
            return false;
        }
    }

    /// <summary>
    /// The placement of one instance, read from a single <see cref="SessionMarkNode"/>: its zone id and its floor. The instance's
    /// own node proves both when it carries a zone - the same order every other rule of this marker uses, including the
    /// terminal-item and area fallbacks of that property - and the placement the scan proved decides only when it cannot. False
    /// means this machine cannot tell where the instance lives, which is never "the player's zone" and never "this floor".
    /// <para>
    /// One property read for both answers on purpose: the gate asks this once per marker, so no marker of the pass pays for a
    /// second walk of the node chain.
    /// </para>
    /// </summary>
    [HideFromIl2Cpp]
    private bool TrySessionMarkPlacement(out int zoneId, out int dimension)
    {
        zoneId = SessionMarkVisibility.UnknownZone;
        dimension = -1;

        bool nodePlaced = false;
        try
        {
            AIG_CourseNode node = SessionMarkNode;
            if (node != null && node.m_zone != null)
            {
                nodePlaced = true;
                zoneId = node.m_zone.ID;
                Dimension nodeDimension = node.m_dimension;
                if (nodeDimension != null)
                    dimension = (int)nodeDimension.DimensionIndex;
            }
        }
        catch (Exception)
        {
            return false;
        }

        // An unreadable floor is not a contradiction: the proof the scan carried answers it, exactly like the zone proof below.
        if (dimension < 0 && m_sessionPlacementProven)
            dimension = m_sessionDimension;

        if (nodePlaced)
            return true;

        if (!m_sessionPlacementProven)
            return false;

        zoneId = m_sessionZoneId;
        return zoneId != SessionMarkVisibility.UnknownZone && dimension >= 0;
    }

    [HideFromIl2Cpp]
    public bool IsDiscovered
    {
        get => m_isDiscovered;
        set
        {
            m_isDiscovered = value;
            ForceUpdate();
        }
    }

    /// <summary>
    /// The one place a marker's visible state is written for a caller that has not decided yet, and therefore the one place the
    /// session layer can be held back: a Show is demoted to Hide whenever <see cref="SessionMarkSpaceAllows"/> answers "not here".
    /// The periodic pass also uses that placement decision. NB alone cannot show a marker outside the local zone or dimension.
    /// Discovered markers and native Ping keep their own behavior.
    /// </summary>
    [HideFromIl2Cpp]
    public void AttemptInteract(eNavMarkerInteractionType interaction)
    {
        if (interaction == eNavMarkerInteractionType.Show && !SessionMarkSpaceAllows())
            interaction = eNavMarkerInteractionType.Hide;

        WriteVisible(interaction);
    }

    /// <summary>
    /// The native write of one already-decided visible state, and nothing else: it is the one place <c>SetVisible</c> is called,
    /// it writes only when the state really changes, and it deliberately asks no question of its own. The 0.2 s pass decides once
    /// - the placement and then the instance's own answer - and calls this directly.
    /// </summary>
    [HideFromIl2Cpp]
    private void WriteVisible(eNavMarkerInteractionType interaction)
    {
        if (!ItemMarkerProMax.Plugin.MarkersEnabled) interaction = eNavMarkerInteractionType.Hide;
        if (interaction == eNavMarkerInteractionType.Show)
        {
            if (!m_marker.IsVisible)
            {
                // Only the NB-only hidden->visible write is paced per frame; a ping window, dev mode, ordinary discovery
                // and every Hide keep their immediate write.
                if (SessionShowPaced() && !TryPaceSessionShow())
                    return;
                m_marker.SetVisible(true);
            }
        }
        else if (interaction == eNavMarkerInteractionType.Hide)
        {
            CancelSessionShow();
            if (m_marker.IsVisible)
                m_marker.SetVisible(false);
        }
    }

    // Queued first Show of an NB-only marker (see NbShowPacer): local instance key, whether a deferred write waits, and
    // whether the drain is writing it now. Managed state only, so a destroyed marker can still cancel its own entry.
    private int m_sessionShowKey;
    private bool m_sessionShowPending;
    private bool m_sessionShowReleasing;

    [HideFromIl2Cpp]
    private bool SessionShowPaced()
        => !m_sessionShowReleasing && SessionMarkOnlyDisplay && !ItemMarkerManager.DevMode && m_markerForceVisibleTimer < Clock.Time;

    [HideFromIl2Cpp]
    private bool TryPaceSessionShow()
    {
        m_sessionShowKey = GetInstanceID();
        if (ItemMarkerManager.RequestSessionShow(this, m_sessionShowKey))
            return true;
        m_sessionShowPending = true;
        return false;
    }

    /// <summary>Drops a queued Show (hide, clear, reset, destroy); managed state only, safe on a dead native handle.</summary>
    [HideFromIl2Cpp]
    internal void CancelSessionShow()
    {
        if (!m_sessionShowPending)
            return;
        m_sessionShowPending = false;
        ItemMarkerManager.CancelSessionShow(m_sessionShowKey);
    }

    /// <summary>Writes a queued Show now after re-checking alive, NB-only, still highlighted, zone/dimension and instance
    /// eligibility through the one session gate. Called only from the pacer's frame drain.</summary>
    [HideFromIl2Cpp]
    internal bool ReleaseSessionShow()
    {
        if (!m_sessionShowPending)
            return false;
        m_sessionShowPending = false;
        if (!ItemMarkerProMax.Plugin.MarkersEnabled || m_marker == null || m_marker.IsVisible || !SessionMarkOnlyDisplay)
            return false;
        if (!SessionMarkSpaceAllows() || !SessionMarkInstanceAllows())
            return false;
        m_sessionShowReleasing = true;
        try
        {
            WriteVisible(eNavMarkerInteractionType.Show);
        }
        finally
        {
            m_sessionShowReleasing = false;
        }
        return true;
    }

    [HideFromIl2Cpp]
    internal virtual void ApplyModuleVisibility(bool active)
    {
        if (m_marker == null) return;
        if (active) ForceUpdate();
        else
        {
            m_markerForceVisibleTimer = 0f;
            WriteVisible(eNavMarkerInteractionType.Hide);
        }
    }

    protected virtual void Update()
    {
        if (!ItemMarkerProMax.Plugin.MarkersEnabled) return;
        if (m_marker == null)
            return;

        if (m_updateTimer > Clock.Time)
            return;

        m_updateTimer = Clock.Time + 0.2f;

        // Same 0.2 s cadence as the visibility update. Keeps the near-field size current without touching the alpha,
        // sprite or visibility paths; the holder scale is recomputed from the baselines and only written when it changed.
        ApplyIconHolderScale(force: false);

        if (ItemMarkerManager.DevMode)
        {
            OnDevUpdate();
            return;
        }

        if (m_markerForceVisibleTimer >= Clock.Time)
        {
            AttemptInteract(eNavMarkerInteractionType.Show);
            return;
        }

        if (!IsDiscovered && !m_sessionHighlighted)
        {
            AttemptInteract(eNavMarkerInteractionType.Hide);
            return;
        }

        if (LocalPlayerAgent == null)
        {
            AttemptInteract(eNavMarkerInteractionType.Hide);
            return;
        }

        switch (m_markerVisibleUpdateMode)
        {
            case ItemMarkerVisibleUpdateModeType.World:
                OnWorldUpdate();
                break;
            case ItemMarkerVisibleUpdateModeType.Custom:
                OnCustomUpdate();
                break;
        }
    }

    /// <summary>
    /// World gate of this marker, unchanged: an instance within this marker's own configured distance shows, every other one
    /// hides. The session source is not part of this decision any more - a session mark widens nothing here; the marker the
    /// session command alone lights is written by the one periodic pass, and the marker the player discovered keeps exactly the
    /// distance rule it had before a command existed.
    /// </summary>
    [HideFromIl2Cpp]
    protected virtual void OnWorldUpdate()
    {
        if (SessionMarkOnlyDisplay)
            return;

        bool withinWorldDistance = Vector3.Distance(m_marker.TrackingTrans.position, LocalPlayerAgent.transform.position) <= m_markerVisibleWorldDistance;
        if (withinWorldDistance)
            AttemptInteract(eNavMarkerInteractionType.Show);
        else
            AttemptInteract(eNavMarkerInteractionType.Hide);
    }

    [HideFromIl2Cpp]
    protected virtual void OnCustomUpdate() { }

    protected virtual void OnDestroy()
    {
        CancelSessionShow();
        if (m_marker != null)
            GuiManager.NavMarkerLayer.RemoveMarker(m_marker);
        SNetEventAPI.OnResetSession -= OnResetSession;
        SNetEventAPI.OnRecallComplete -= OnRecallComplete;
        SNetEventAPI.OnBufferCommand -= OnBufferCommand;
        ItemMarkerManager.UnregisterItemMarkerAutoUpdate(this);
        if (m_terminalItem != null)
            ItemMarkerManager.UnregisterTerminalItemMarker(m_terminalItem.GetInstanceID(), this);
        ItemMarkerManager.UnregisterItemMarker(this);
        SessionMarkIndex.OnMarkerDestroyed(this);
    }

    protected virtual void FixedUpdate()
    {
        UpdateMarkerAlpha();
    }

    [HideFromIl2Cpp]
    public void ForceUpdate()
    {
        if (!ItemMarkerProMax.Plugin.MarkersEnabled) return;
        if (m_marker == null)
            return;

        UpdateMarkerTitle();

        if (m_markerForceVisibleTimer >= Clock.Time)
        {
            AttemptInteract(eNavMarkerInteractionType.Show);
            return;
        }

        if (ItemMarkerManager.DevMode)
        {
            OnDevUpdate();
            return;
        }

        if (LocalPlayerAgent == null || LocalPlayerAgent.CourseNode == null)
        {
            AttemptInteract(eNavMarkerInteractionType.Hide);
            return;
        }

        // A session mark is independent of normal discovery: without this the icon would stay hidden until the player
        // found the item himself, and -R could not hide it again without erasing a real discovery.
        if (!IsDiscovered && !m_sessionHighlighted)
        {
            AttemptInteract(eNavMarkerInteractionType.Hide);
            return;
        }

        switch (m_markerVisibleUpdateMode)
        {
            case ItemMarkerVisibleUpdateModeType.World:
                OnWorldUpdate();
                break;
            case ItemMarkerVisibleUpdateModeType.CourseNode:
                OnPlayerCourseNodeChanged(LocalPlayerAgent.CourseNode);
                break;
            case ItemMarkerVisibleUpdateModeType.Zone:
                OnPlayerZoneChanged(LocalPlayerAgent.m_lastEnteredZone);
                break;
            case ItemMarkerVisibleUpdateModeType.Dimension:
                OnPlayerDimensionChanged(LocalPlayerAgent.Dimension);
                break;
            case ItemMarkerVisibleUpdateModeType.Manual:
                OnManualUpdate();
                break;
            case ItemMarkerVisibleUpdateModeType.Custom:
                OnCustomUpdate();
                break;
        }
    }

    [HideFromIl2Cpp]
    protected virtual void OnManualUpdate() { }

    [HideFromIl2Cpp]
    internal void DoDevModeUpdate() { OnDevUpdate(); }

    [HideFromIl2Cpp]
    internal void DoEnterDevMode() { OnEnterDevMode(); }

    [HideFromIl2Cpp]
    internal void DoExitDevMode() { OnExitDevMode(); }

    [HideFromIl2Cpp]
    protected virtual void OnEnterDevMode()
    {
        m_marker.m_stateOptions[(int)NavMarkerState.Visible] |= NavMarkerOption.Title;
        m_marker.m_stateOptions[(int)NavMarkerState.Visible] |= NavMarkerOption.Distance;
        m_marker.SetState(m_marker.m_currentState);
        ForceUpdate();
    }

    [HideFromIl2Cpp]
    protected virtual void OnExitDevMode()
    {
        m_marker.m_stateOptions = m_stateOptions;
        m_marker.SetState(m_marker.m_currentState);
        ForceUpdate();
    }

    [HideFromIl2Cpp]
    protected virtual void OnDevUpdate() { }

    [HideFromIl2Cpp]
    protected IEnumerator HideDelay(float delay)
    {
        yield return new WaitForSecondsRealtime(delay);
        ForceUpdate();
    }

    [HideFromIl2Cpp]
    private IEnumerator UpdateMarkerAlphaCoroutine()
    {
        var yielder = new WaitForFixedUpdate();

        while (m_marker != null)
        {
            UpdateMarkerAlpha();
            yield return yielder;
        }
    }

    [HideFromIl2Cpp]
    public void UpdateMarkerTitle()
    {
        m_marker.SetTitle(MarkerTitle);
    }

    /// <summary>
    /// Writes the alpha this marker would have anyway: its own normal baseline, or its ADS baseline while the aim button is
    /// held, each with the configured opacity multiplier layered on top. Nothing else writes an alpha of this mod's markers
    /// any more - the closed-container pulse and its per-frame repaint are gone, which is what removes the flicker and the
    /// per-frame native write that came with it.
    /// </summary>
    [HideFromIl2Cpp]
    public void UpdateMarkerAlpha()
    {
        if (!ItemMarkerProMax.Plugin.MarkersEnabled) return;
        if (m_marker != null && m_marker.IsVisible)
        {
            // Normal and ADS keep their own baseline; only the configured opacity multiplier is layered on top.
            if (AimButtonHeld)
                m_marker.SetAlpha(EffectiveAlphaADS);
            else
                m_marker.SetAlpha(EffectiveAlpha);
        }
    }

    /// <summary>
    /// Re-applies the configured opacity and icon-size multipliers to this marker. Called on the Unity main thread
    /// after a [Markers] setting changed; sprites, tint, distance, pin and visibility state are untouched, and every
    /// value is recomputed from the captured baselines (one shared icon baseline, the current near-field ratio, each
    /// marker's own alpha, the prefab title transform), so a repeated call cannot compound any of them. The holder scale
    /// is written unconditionally here, so a value that was skipped by the update-throttled guard is refreshed too.
    /// </summary>
    [HideFromIl2Cpp]
    internal void ApplyMarkerVisualMultipliers()
    {
        if (m_marker == null)
            return;

        ApplyIconHolderScale(force: true);
        UpdateMarkerAlpha();
    }

    /// <summary>
    /// Writes this marker's icon holder scale: the configured shared baseline times the near-field ratio, always
    /// recomputed from the configured value and never from the scale written before, so it cannot accumulate. The title
    /// is compensated with the very same holder scale, so it keeps its world size and offset while the icon shrinks.
    /// The write is skipped while the value is unchanged - that only saves interop traffic, it never feeds back into the
    /// result - and <paramref name="force"/> makes a config change (or the initial setup) write regardless.
    /// </summary>
    [HideFromIl2Cpp]
    private void ApplyIconHolderScale(bool force)
    {
        if (m_marker == null)
            return;

        float holderScale = CurrentIconHolderScale();
        if (!force && float.IsFinite(m_appliedIconHolderScale) && Math.Abs(holderScale - m_appliedIconHolderScale) <= IconHolderScaleWriteEpsilon)
            return;

        m_appliedIconHolderScale = holderScale;
        m_marker.SetIconScale(holderScale);
        ApplyTitleCompensation(holderScale);
        // [Diagnostics] MarkerPlacement: the switch is read first, so a run with it off gathers nothing, formats nothing and
        // writes nothing - not even when some other log/verbose setting is on.
        ReportPlacement(holderScale);
    }

    /// <summary>
    /// Writes one bounded <c>[DIAG] marker placement:</c> line for this marker, if the diagnostic switch is on. Read-only:
    /// the sprite, the holder, the title and the near-field ratio are only read, and the budget in
    /// <see cref="MarkerPlacementLogBudget"/> caps the whole run at 200 lines and lets one marker repeat only after it moved
    /// or its holder scale changed. Everything is defensive - a diagnostic may never disturb the marker it describes - so
    /// a null camera, a null tracking transform, a game-owned sprite or a dead native handle simply show up in the line.
    /// </summary>
    [HideFromIl2Cpp]
    private void ReportPlacement(float holderScale)
    {
        if (!MarkerPlacementDiagnostics.Enabled || m_marker == null)
            return;

        try
        {
            Transform tracking = m_marker.TrackingTrans;
            Transform origin = DistanceOrigin();
            Transform holder = m_marker.m_iconHolder != null ? m_marker.m_iconHolder.transform : null;
            Vector3 iconWorld = holder != null ? holder.position : Vector3.zero;
            float holderLocalScale = holder != null ? holder.localScale.x : holderScale;
            float distance = tracking != null && origin != null
                ? Vector3.Distance(tracking.position, origin.position)
                : float.NaN;

            // What the marker actually applied to the icon node: the anchor decision, the draw mode it was taken for and the
            // offset itself (local units on the node, world units the player sees). A game-owned sprite reports "native"
            // content because this mod never measured it.
            Sprite sprite = DiagnosticIconSprite();
            float contentScale = float.NaN;
            if (sprite != null && IconManager.TryGetBottomAnchor(sprite, out IconBottomAnchorResult anchor))
                contentScale = anchor.ContentScale;

            Transform title = m_marker.m_titleSubObj != null ? m_marker.m_titleSubObj.transform : null;
            Vector3 titleOffset = title != null
                ? title.position - iconWorld
                : new Vector3(float.NaN, float.NaN, float.NaN);

            MarkerPlacementDiagnostics.Report(new MarkerPlacementSample(
                GetInstanceID(),
                m_markerStyle.ToString(),
                MarkerTitle,
                tracking != null,
                origin != null,
                distance,
                holderLocalScale,
                CurrentNearFieldFactor(),
                contentScale,
                m_iconAnchorDrawMode,
                m_iconAnchorKind,
                m_iconAnchorLocalY,
                m_iconAnchorWorldY,
                iconWorld,
                titleOffset));
        }
        catch (Exception)
        {
            // A diagnostic may never disturb the marker it describes.
        }
    }

    /// <summary>
    /// The sprite of this marker's icon holder, resolved once per marker and only while the diagnostic is on. Every style
    /// hierarchy is preferred and any other is only a fallback - the reported anchor then belongs to the icon that is drawn.
    /// </summary>
    [HideFromIl2Cpp]
    private Sprite DiagnosticIconSprite()
    {
        if (m_marker.m_iconHolder == null)
            return null;

        if (m_diagnosticIconRenderer != null)
        {
            Sprite cached = m_diagnosticIconRenderer.sprite;
            if (cached != null)
                return cached;
        }

        var renderers = m_marker.m_iconHolder.GetComponentsInChildren<SpriteRenderer>(true);
        SpriteRenderer active = null;
        SpriteRenderer inactive = null;
        for (int index = 0; index < renderers.Count; index++)
        {
            SpriteRenderer renderer = renderers[index];
            if (renderer == null || renderer.sprite == null)
                continue;

            if (renderer.gameObject.activeInHierarchy)
            {
                active = renderer;
                break;
            }

            inactive ??= renderer;
        }

        m_diagnosticIconRenderer = active ?? inactive;
        return m_diagnosticIconRenderer != null ? m_diagnosticIconRenderer.sprite : null;
    }

    /// <summary>
    /// Captures the title transform the prefab shipped with (local scale + local position) exactly once. It runs before
    /// the mod writes the holder scale, so the captured values are prefab values and never a previously compensated
    /// state - that is what keeps repeated applies from compounding.
    /// </summary>
    [HideFromIl2Cpp]
    private void CaptureTitleBaseline()
    {
        if (m_titleBaselineCaptured || m_marker == null || m_marker.m_titleSubObj == null)
            return;

        var titleTransform = m_marker.m_titleSubObj.transform;
        m_titleBaseLocalScale = titleTransform.localScale;
        m_titleBaseLocalPosition = titleTransform.localPosition;
        m_titleBaselineCaptured = true;
    }

    /// <summary>
    /// Keeps the title at the world size and world offset it had under this marker's own historical holder baseline
    /// (<see cref="m_titleHolderBaseline"/>, 0.4 for ordinary markers, 0.275 for the security door) while the icon holder
    /// is scaled. Only the captured baseline is read; the current (compensated) transform is never an input. Pin lives on
    /// the marker root, not under the holder, so it is not touched here or anywhere else.
    /// </summary>
    [HideFromIl2Cpp]
    private void ApplyTitleCompensation(float holderScale)
    {
        if (!m_titleBaselineCaptured || m_marker == null || m_marker.m_titleSubObj == null)
            return;

        float factor = MarkerTitleGeometry.CompensationFactor(holderScale, m_titleHolderBaseline);
        var titleTransform = m_marker.m_titleSubObj.transform;
        titleTransform.localScale = m_titleBaseLocalScale * factor;
        titleTransform.localPosition = m_titleBaseLocalPosition * factor;
    }

    /// <summary>
    /// Declares the holder scale this marker's title is compensated against. Ordinary markers keep the 0.4 default; the
    /// security-door marker declares 0.275 before <c>base.SetupNavMarker</c> because that is the holder scale its title
    /// was drawn with upstream (0.275 * 1.75 = 0.48125 world units). The icon size is unaffected - it keeps using the
    /// shared baseline - and the value is stored, so later compensation and config refreshes use it as well.
    /// </summary>
    [HideFromIl2Cpp]
    protected void SetTitleHolderBaseline(float holderBaseline)
    {
        m_titleHolderBaseline = float.IsFinite(holderBaseline) && holderBaseline > 0f
            ? holderBaseline
            : MarkerTitleGeometry.DefaultHolderBaseline;
        ApplyTitleCompensation(CurrentIconHolderScale());
    }

    /// <summary>
    /// Declares the title local scale this marker is supposed to end up with and re-applies the compensation. The
    /// security-door marker replaces the prefab title scale 1 with 1.75 after <c>base.SetupNavMarker</c>; routing that
    /// override through here keeps the 1.75 across a later [Markers] change instead of resetting the title to 1.
    /// </summary>
    [HideFromIl2Cpp]
    protected void SetTitleBaseLocalScale(Vector3 baseLocalScale)
    {
        CaptureTitleBaseline();
        m_titleBaseLocalScale = baseLocalScale;
        ApplyTitleCompensation(CurrentIconHolderScale());
    }

    [HideFromIl2Cpp]
    private float EffectiveAlpha => MarkerVisualPolicy.CurrentOpacity(m_markerAlpha);

    [HideFromIl2Cpp]
    private float EffectiveAlphaADS => MarkerVisualPolicy.CurrentOpacity(m_markerAlphaADS);

    [HideFromIl2Cpp]
    // One shared icon size for every marker type: the policy owns the baseline, so no subclass can pick its own size.
    private float EffectiveIconScale => MarkerVisualPolicy.CurrentIconScale();

    /// <summary>
    /// The scale this marker's icon holder is given: the configured shared baseline times the near-field ratio. Always a
    /// product of two read-only inputs, never of the value written before.
    /// </summary>
    [HideFromIl2Cpp]
    private float CurrentIconHolderScale() => EffectiveIconScale * CurrentNearFieldFactor();

    /// <summary>
    /// Ratio that keeps this marker at its 2 m size when the player comes closer. The game scales the marker root every
    /// frame with <c>max(1 - min(distance / m_markerDisMax, 1), m_markerScaleMin)</c> (disassembly of
    /// <c>NavMarkerLayer.AfterCameraUpdate</c>, which only ever writes the root transform). Dividing the value at
    /// <see cref="NearFieldIconScale.CapDistance"/> by the value at the current distance cancels the sprite extent, the
    /// style chain and the GUI pixel scale, so only the two layer fields are needed and no screen-space conversion or
    /// field of view is involved. Reads only: the layer parameters are shared with the game's own markers and with
    /// other mods, so they are never written here.
    /// <para>
    /// Robustness: a missing camera, a dead native handle, a marker without a tracking transform, an unreadable layer
    /// parameter or a non-finite distance all yield 1, i.e. exactly today's size; the failure is logged once per marker
    /// instead of every 0.2 s tick. Distance 0 is a legal input (the ratio becomes the curve value at 2 m, a finite
    /// number), and distances beyond 2 m never change anything.
    /// </para>
    /// </summary>
    [HideFromIl2Cpp]
    private float CurrentNearFieldFactor()
    {
        if (m_marker == null)
            return 1f;

        try
        {
            var origin = DistanceOrigin();
            if (origin == null)
                return 1f;

            var tracking = m_marker.TrackingTrans;
            if (tracking == null)
                return 1f;

            var layer = GuiManager.NavMarkerLayer;
            if (layer == null)
                return 1f;

            float distance = Vector3.Distance(tracking.position, origin.position);
            return NearFieldIconScale.Factor(distance, layer.m_markerDisMax, layer.m_markerScaleMin);
        }
        catch (Exception ex)
        {
            if (!m_nearFieldFailureLogged)
            {
                m_nearFieldFailureLogged = true;
                Logs.LogWarning($"Could not read the native marker distance curve for one marker, so its near-field size cap stays off: {ex.Message}");
            }

            return 1f;
        }
    }

    /// <summary>
    /// Transform the marker distance is measured from. The nav layer's own camera is used first, because that is the
    /// camera the layer drives its markers with; <c>Camera.main</c> is the fallback (the runtime probe fitted the native
    /// curve against it) and null means "no cap". The lookup is cached for a moment, so ~117 markers in the same 0.2 s
    /// tick do not each resolve a camera.
    /// </summary>
    [HideFromIl2Cpp]
    private static Transform DistanceOrigin()
    {
        float now = Clock.Time;
        if (s_distanceOrigin != null && now - s_distanceOriginResolvedAt < DistanceOriginRefreshSeconds)
            return s_distanceOrigin;

        s_distanceOriginResolvedAt = now;
        s_distanceOrigin = null;
        var layer = GuiManager.NavMarkerLayer;
        Camera camera = layer != null ? layer.m_cam : null;
        if (camera == null)
            camera = Camera.main;
        if (camera != null)
            s_distanceOrigin = camera.transform;
        return s_distanceOrigin;
    }

    [HideFromIl2Cpp]
    public void OnResetSession()
    {
        ResetBuffer();
    }

    [HideFromIl2Cpp]
    protected virtual void ResetBuffer()
    {
        m_basicBuffers.Clear();
    }

    [HideFromIl2Cpp]
    public void OnRecallComplete(eBufferType bufferType)
    {
        if (GameStateManager.CurrentStateName < eGameStateName.InLevel)
            return;

        RecallBuffer(bufferType);

        ForceUpdate();
    }

    [HideFromIl2Cpp]
    protected virtual void CaptureToBuffer(eBufferType bufferType)
    {
        m_basicBuffers[bufferType] = new()
        {
            IsDiscovered = m_isDiscovered,
            IsVisible = m_marker.IsVisible
        };
    }

    [HideFromIl2Cpp]
    protected virtual void RecallBuffer(eBufferType bufferType)
    {
        if (!m_basicBuffers.TryGetValue(bufferType, out var state))
            return;

        m_marker.SetVisible(ItemMarkerProMax.Plugin.MarkersEnabled && state.IsVisible);
        m_isDiscovered = state.IsDiscovered;
    }

    [HideFromIl2Cpp]
    public void OnBufferCommand(pBufferCommand command)
    {
        if (command.operation == eBufferOperationType.StoreGameState)
        {
            CaptureToBuffer(command.type);
        }
    }

    [HideFromIl2Cpp]
    private bool AimButtonHeld
    {
        get
        {
            // The aim chain is five IL2CPP reads of the local player; every visible marker of one physics tick asks the
            // same question, so the answer is shared for that tick (Time.fixedTime) and that player only.
            float tick = Time.fixedTime;
            PlayerAgent player = LocalPlayerAgent;
            if (MarkerAimCache.TryGet(tick, player, out bool held))
                return held;
            held = ReadAimButtonHeld();
            MarkerAimCache.Store(tick, player, held);
            return held;
        }
    }

    /// <summary>The aim-state read of the local player; only called when <see cref="MarkerAimCache"/> has no answer for this tick yet.</summary>
    [HideFromIl2Cpp]
    private bool ReadAimButtonHeld()
    {
        if (LocalPlayerAgent == null || !LocalPlayerAgent.Alive)
            return false;
        var wieldSlot = LocalPlayerAgent.Inventory.WieldedSlot;
        if (wieldSlot < InventorySlot.GearStandard || wieldSlot > InventorySlot.GearClass)
            return false;
        return LocalPlayerAgent.Inventory.WieldedItem?.AimButtonHeld ?? false;
    }

    [HideFromIl2Cpp]
    public PlayerAgent LocalPlayerAgent
    {
        get
        {
            if (m_localPlayer == null)
                m_localPlayer = PlayerManager.GetLocalPlayerAgent();
            return m_localPlayer;
        }
    }

    [HideFromIl2Cpp]
    public virtual bool AllowDiscoverScan => !m_isDiscovered;
    [HideFromIl2Cpp]
    public virtual AIG_CourseNode CourseNode => m_terminalItem?.SpawnNode;
    [HideFromIl2Cpp]
    public virtual Vector3 WorldPos => m_marker.m_trackingObj.transform.position;
    [HideFromIl2Cpp]
    public bool IsVisible => m_marker.IsVisible;
    [HideFromIl2Cpp]
    public bool IsVisibleAndInFocus => m_marker.IsVisible && m_marker.m_currentState == NavMarkerState.InFocus;
    [HideFromIl2Cpp]
    public eNavMarkerStyle Style => m_markerStyle;
    [HideFromIl2Cpp]
    public bool AllowPing => m_markerShowPin;
    [HideFromIl2Cpp]
    public float PlayerPingFadeOutTime => m_markerPlayerPingFadeOutTime;
    [HideFromIl2Cpp]
    public float TerminalPingFadeOutTime => m_markerTerminalPingFadeOutTime;
    [HideFromIl2Cpp]
    internal ItemMarkerVisibleUpdateModeType VisibleUpdateMode => m_markerVisibleUpdateMode;
    [HideFromIl2Cpp]
    protected virtual string MarkerTitle => m_markerTitle;

    protected bool m_discoverOnPlayerPing = true;
    protected bool m_discoverOnTerminalPing = false;

    protected bool m_markerAlwaysShowTitle = false;
    protected bool m_markerAlwaysShowDistance = false;
    protected float m_markerPlayerPingFadeOutTime = 12f;
    protected float m_markerTerminalPingFadeOutTime = 18f;
    protected ItemMarkerVisibleUpdateModeType m_markerVisibleUpdateMode = ItemMarkerVisibleUpdateModeType.World;
    protected float m_markerVisibleWorldDistance = 30f;
    protected int m_markerVisibleCourseNodeDistance = 1;
    protected float m_markerAlpha = 0.9f;
    protected float m_markerAlphaADS = 0.4f;
    protected Color m_markerColor = Color.white;
    protected string m_markerTitle = string.Empty;
    protected eNavMarkerStyle m_markerStyle = eNavMarkerStyle.LocationBeacon;
    protected int m_markerTitleFontSize = 50;
    protected bool m_markerTitleUseTerminalItemKey = false;
    protected bool m_overridePlayerPing = true;
    protected bool m_markerShowPin = false;

    protected LG_GenericTerminalItem m_terminalItem;

    // The native component this marker was set up for; seeding the session index from already-registered markers reads it.
    private Component m_sessionHost;

    protected NavMarker m_marker;
    protected float m_updateTimer = 0f;
    protected float m_markerForceVisibleTimer = 0f;

    protected NavMarkerOption[] m_stateOptions;

    protected struct pBasicState
    {
        public bool IsDiscovered;
        public bool IsVisible;
    }

    protected readonly Dictionary<eBufferType, pBasicState> m_basicBuffers = new();

    private PlayerAgent m_localPlayer;
    private bool m_isDiscovered;

    // Session (NB) source, deliberately separate from m_isDiscovered: clearing the session marks may never erase a discovery
    // the player made himself, and a marker that was only ever lit by a session command has to go dark again without leaving
    // a ghost behind. The set of markers that carry one is what the runtime's 0.2 s pass walks, so a command never scans the
    // scene to find them again.
    private bool m_sessionHighlighted;

    // True only for a session mark an explicit other-zone query produced (NB … ZONE_n naming another zone). It is the record
    // of what the query answered - the entry, its zone and its sharing - and it never widens the display any more: the zone,
    // dimension and distance of the one session gate (SessionMarkSpaceAllows) decide the icon, so such a mark shows once the
    // player really is in that zone. Always reset together with the highlight itself.
    private bool m_sessionCrossZone;

    // The placement the scan proved for this instance: the zone and that zone's dimension, plus whether the pair is real.
    // They are read only by the one session gate, as the fallback of an instance whose own course node cannot prove either one
    // (see TrySessionMarkPlacement); they are written only by SetSessionHighlight and cleared with the highlight, so they can
    // Zone id 0 is a real zone (the spawn area) and is compared like every other id; "unknown" is SessionMarkVisibility.UnknownZone.
    private bool m_sessionPlacementProven;
    private int m_sessionZoneId = SessionMarkVisibility.UnknownZone;
    private int m_sessionDimension = -1;

    // True when this marker destroyed itself during its own setup - an item whose slot this mod does not mark, an item the
    // player excluded. The scan remembers that for the rest of the level instead of adding (and destroying) one component
    // per command; see SessionMarkUnhostable.
    private bool m_sessionHostRefused;

    // Captured prefab title transform (see CaptureTitleBaseline / ApplyTitleCompensation). The title sits under the icon
    // holder, so its local values are divided by the same factor the holder is multiplied with. Never read back once set.
    private bool m_titleBaselineCaptured;
    private Vector3 m_titleBaseLocalScale = Vector3.one;
    private Vector3 m_titleBaseLocalPosition;

    // Holder scale this marker's title is held at: 0.4 for ordinary markers, declared as 0.275 by the security door.
    private float m_titleHolderBaseline = MarkerTitleGeometry.DefaultHolderBaseline;

    // Holder scale written last, only used to skip an unchanged write in the throttled update; NaN means "write the
    // next one unconditionally". It is never an input of the computation itself.
    private float m_appliedIconHolderScale = float.NaN;
    private const float IconHolderScaleWriteEpsilon = 5e-4f;

    // One diagnostic per marker is enough: this runs at the 0.2 s cadence and a broken native handle would otherwise
    // flood the log with the same message.
    private bool m_nearFieldFailureLogged;

    // Visible-bottom anchor the item marker applied to the icon node that is actually drawn (see
    // ItemInLevel_Marker.ApplyIconSprite and IconAnchorPolicy): the decision, the draw mode it was taken for and the offset
    // in the node's own units and in world units. Only read by the optional placement diagnostic; a marker type without a
    // custom icon keeps the defaults (None / -1 / 0), which the diagnostic prints as "none".
    protected IconAnchorKind m_iconAnchorKind = IconAnchorKind.None;
    protected int m_iconAnchorDrawMode = -1;
    protected float m_iconAnchorLocalY;
    protected float m_iconAnchorWorldY;

    // Renderer the optional placement diagnostic reports the sprite of; resolved lazily and only while the switch is on.
    private SpriteRenderer m_diagnosticIconRenderer;

    // Camera the distance is measured from, cached for a moment because every managed marker asks in the same tick.
    private const float DistanceOriginRefreshSeconds = 0.5f;
    private static Transform s_distanceOrigin;
    private static float s_distanceOriginResolvedAt = float.NegativeInfinity;
}

public enum ItemMarkerVisibleUpdateModeType
{
    World,
    CourseNode,
    Zone,
    Dimension,
    Manual,
    Custom
}
