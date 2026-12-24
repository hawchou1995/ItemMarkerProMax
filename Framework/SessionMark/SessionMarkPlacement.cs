namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// Where the course node of one instance came from. The scanner prefers the instance's own node, then the terminal item,
/// the container it still occupies and its parent area. The pickup's current synchronized placement is the last fallback.
/// </summary>
public enum SessionMarkNodeSource : byte
{
    /// <summary>No source answered: this machine cannot place the instance.</summary>
    None = 0,

    /// <summary>The instance's own <c>AIG_CourseNode</c> (<c>ItemInLevel.CourseNode</c>).</summary>
    Own = 1,

    /// <summary>The <c>SpawnNode</c> of the <c>LG_GenericTerminalItem</c> the instance was built with.</summary>
    Terminal = 2,

    /// <summary>
    /// The <c>SpawnNode</c> of the core of the container that really holds this instance
    /// (<c>iLG_ResourceContainer_Core.SpawnNode</c>, the node the level generator handed that container).
    /// </summary>
    Container = 3,

    /// <summary>The course node of the <c>LG_Area</c> the instance is parented to (the reference's FindParentArea).</summary>
    Area = 4,

    /// <summary>The course node in the pickup's current synchronized placed-in-level state.</summary>
    PickupState = 5,
}

/// <summary>
/// The placement proof of one item, in the one place the scan and the resolver both read it.
/// <para>
/// The chain is the reference's order plus the container step: an item inside a box has no course node of its own and no
/// terminal item, so without the container step the instance had no placement at all - it was marked on this machine
/// and never travelled, because <see cref="SessionMarkParity.IdentifiedForSharing"/> needs a proven placement. The
/// container step is not a guess: it is the node of the very container the item lies in (<see
/// cref="Hikaria.ItemMarker.Managers.ItemMarkerManager"/> is never consulted here), read from that container's own
/// native core - the same value the container body marker uses for its own placement.
/// </para>
/// <para>
/// Placement alone does not identify an item: it also needs a stable slot or a replicated instance key. Unresolved
/// items with neither proof still stay local, regardless of which source proved their placement.
/// </para>
/// Deliberately free of UnityEngine and game types so the headless verification project can link and exercise it.
/// </summary>
public static class SessionMarkItemPlacement
{
    /// <summary>
    /// The source the placement proof answers with: the first one that has an answer, in <see cref=
    /// "SessionMarkNodeSource"/> order. The caller reads the node from the source this returns, so the decision and the
    /// node it stands for can never disagree.
    /// </summary>
    public static SessionMarkNodeSource Choose(bool ownNode, bool terminalNode, bool containerNode, bool areaNode)
    {
        if (ownNode)
            return SessionMarkNodeSource.Own;

        if (terminalNode)
            return SessionMarkNodeSource.Terminal;

        if (containerNode)
            return SessionMarkNodeSource.Container;

        if (areaNode)
            return SessionMarkNodeSource.Area;

        return SessionMarkNodeSource.None;
    }
    /// <summary>
    /// Whether a placement is proven: one of the sources answered <em>and</em> the node it answered with carries a zone
    /// this machine could read (a node without a zone proves no place at all).
    /// </summary>
    public static bool ProvesPlacement(SessionMarkNodeSource source, bool nodeZoneKnown)
        => source != SessionMarkNodeSource.None && nodeZoneKnown;

    /// <summary>
    /// The share gate of one instance, fed with the answer of the proof chain above: an entry travels only when a
    /// placement is proven <em>and</em> its identity is one both machines compute. The rule itself stays
    /// <see cref="SessionMarkParity.IdentifiedForSharing"/> - this overload only supplies the placement, so a node found
    /// through the container step counts exactly like one found on the instance itself.
    /// </summary>
    public static bool IdentifiedForSharing(SessionMarkNodeSource source, bool nodeZoneKnown, SessionMarkIdentityKind identity)
        => SessionMarkParity.IdentifiedForSharing(ProvesPlacement(source, nodeZoneKnown), identity);

    /// <summary>
    /// Whether an entry may carry the node it was placed with. The shared-scan format has exactly one "no node" sentinel -
    /// node id 0 - so an instance whose own course node answers 0 must not travel: the receiver would read that entry as
    /// "no node" and could only accept it from a candidate that has none, while this machine's candidate does have one, so
    /// the two machines would never agree. Such an instance keeps its local mark and its local visibility; only the wire
    /// is withheld. A zone id of 0 is a different thing: the spawn area is a real zone and travels as before.
    /// </summary>
    public static bool CanTravelWithNode(bool nodeKnown, int nodeId) => nodeKnown && nodeId != 0;

    /// <summary>
    /// Whether the container reference of an item is still its physical owner. The game keeps that reference on the
    /// instance, and it can outlive the moment the item really sat in the box (a picked up or moved instance keeps the old
    /// pointer), so its node must not be used then. Two relations on the real object tree prove ownership: the item hangs
    /// under the container itself, or under one of the container's serialized storage slots. Without either, nothing is
    /// assumed - the placement stays unproven instead of borrowing a node from a container the item has already left.
    /// </summary>
    public static bool ContainerOwns(bool containerPresent, bool underContainer, bool underProvenSlot)
        => containerPresent && (underContainer || underProvenSlot);
}
