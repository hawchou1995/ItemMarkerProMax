using System.Diagnostics;
using AIGraph;
using Gear;
using Hikaria.ItemMarker.Framework;
using Hikaria.ItemMarker.Features;
using Hikaria.ItemMarker.Handlers;
using Hikaria.ItemMarker.Handlers.Markers;
using Hikaria.ItemMarker.Managers;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using LevelGeneration;
using Player;
using SNetwork;
using UnityEngine;

namespace Hikaria.ItemMarker.SessionMarks;

/// <summary>One instance a scan decided to mark, with the live marker that will show it.</summary>
internal sealed class SessionMarkTarget
{
    internal SessionMarkItem Data;
    internal ItemMarkerBase Marker;

    /// <summary>
    /// True when this target was named by an explicit other-zone query (<c>NB … ZONE_n</c> naming another zone). Only a
    /// facility can carry it: items are never taken from another zone. It is the record of what the command answered - the entry
    /// and its zone are addressed exactly as before - and it no longer widens the display: the zone, floor and distance of the
    /// marker's one session gate decide the icon, so such a mark shows once the player really is in that zone.
    /// </summary>
    internal bool CrossZone;

    /// <summary>
    /// True when this entry may travel: the machine could prove where the instance lives <em>and</em> an identity both
    /// machines can compute. The entry itself still keeps a stable id of its own when this is false
    /// (<see cref="SessionMarkItem.Kind"/> then answers for it), so the store, the checkpoint and a re-scan all keep it -
    /// it is simply never put on the wire.
    /// </summary>
    internal bool Identified;

    /// <summary>
    /// Which of the reference's registries this instance belongs to, kept on the target so the one share receipt can report
    /// what a command really selected. It is a count source only: it never travels, never changes a decision and never
    /// reaches the wire format.
    /// </summary>
    internal SessionMarkTargetKind Kind;
}

/// <summary>
/// The only place that walks the level for the session command. It works on the markers this mod already created - the
/// item marker of every spawned <c>ItemInLevel</c> and the facility markers - so a scan never builds a second parallel
/// marker set and never touches the game's own nav markers. Every walk happens once per command, never per frame.
/// <para>
/// It is also the only place that decides what a candidate <em>is</em> and how it is identified across machines: the
/// classification reads the real pickup class the instance carries, and the identity prefers the game's own replicated
/// instance key, then the container identity plus the fixed slot, then the block plus the level-placed position. A
/// candidate for which none of those can be established is never put on the wire at all.
/// </para>
/// </summary>
internal static class SessionMarkScanner
{
    /// <summary>
    /// The zones of the loaded level, read from the live <c>LG_Zone</c> components so an explicit number is matched against
    /// what the level really shows. Only zones the game instantiated are listed, which is why a number that this level does
    /// not use is refused instead of guessed at.
    /// </summary>
    internal static List<SessionMarkZoneInfo> ReadZones() => ReadZones(null);

    /// <summary>
    /// Same live-zone read, also collecting the zone components from the one native query when the caller needs to resolve
    /// the chosen zone component afterwards. Passing the list here avoids a second <c>FindObjectsOfType&lt;LG_Zone&gt;</c>
    /// in the same explicit-zone command.
    /// </summary>
    internal static List<SessionMarkZoneInfo> ReadZones(List<LG_Zone> liveZones)
    {
        var zones = new List<SessionMarkZoneInfo>();
        LG_Zone[] found = UnityEngine.Object.FindObjectsOfType<LG_Zone>();
        if (found == null)
            return zones;

        for (int index = 0; index < found.Length; index++)
        {
            LG_Zone zone = found[index];
            if (zone == null)
                continue;

            liveZones?.Add(zone);
            int displayNumber = 0;
            LG_NavInfo navInfo = zone.NavInfo;
            if (navInfo != null)
                displayNumber = navInfo.Number;

            zones.Add(new SessionMarkZoneInfo(
                displayNumber,
                zone.Alias,
                zone.AliasName,
                zone.ID,
                DimensionIndex(zone),
                zone.IDinLayer));
        }

        return zones;
    }

    /// <summary>Finds the first live zone with this id in the components of one already-read zone list (no scene query).</summary>
    internal static LG_Zone FindZone(IReadOnlyList<LG_Zone> liveZones, int zoneId)
    {
        if (liveZones == null)
            return null;

        for (int index = 0; index < liveZones.Count; index++)
        {
            LG_Zone zone = liveZones[index];
            if (zone != null && zone.ID == zoneId)
                return zone;
        }

        return null;
    }

    /// <summary>
    /// Dimension of a zone as a plain int, or -1 when this machine cannot read one. The negative answer is the "unknown"
    /// sentinel: dimension index 0 is a real dimension (the spawn area's), so 0 must never double as "unreadable".
    /// </summary>
    internal static int DimensionIndex(LG_Zone zone)
    {
        if (zone == null)
            return -1;

        try
        {
            Dimension dimension = zone.Dimension;
            if (dimension != null)
                return (int)dimension.DimensionIndex;
        }
        catch (Exception)
        {
            // A half-built zone has no dimension reference yet; its own raw index below is the fallback.
        }

        try
        {
            return (int)zone.DimensionIndex;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    /// <summary>Dimension of a node, or -1 when neither the node nor its zone can answer one.</summary>
    internal static int DimensionIndex(AIG_CourseNode node)
    {
        if (node != null)
        {
            try
            {
                Dimension dimension = node.m_dimension;
                if (dimension != null)
                    return (int)dimension.DimensionIndex;
            }
            catch (Exception)
            {
            }

            return DimensionIndex(node.m_zone);
        }

        return -1;
    }

    /// <summary>
    /// Collects every instance the plan selects. The reference terminal worked from its own nine registries, which it built
    /// by enumerating the level; this scan works from the markers this mod creates for the very same instances, so the two
    /// see the same universe - including an instance whose creation hook has not run yet, because
    /// <see cref="EnsureSessionMarkHosts"/> runs first.
    /// <para>
    /// An instance is taken when the plan selects it and when the zone it may belong to can be proven - by its course node
    /// or, exactly like the reference, by the <c>FloorItemLocation</c> text it carries. When the plan named another zone
    /// explicitly only the stationary devices may be taken from it; a resource pack, a consumable or a loose key item of a
    /// zone the player is not in is not something the reference command ever offered.
    /// </para>
    /// </summary>
    internal static void Scan(
        in SessionMarkPlan plan,
        LG_Zone targetZone,
        int targetDimension,
        bool crossZone,
        List<SessionMarkTarget> results)
    {
        results.Clear();
        if (targetZone == null)
            return;

        // One pass per command (never per frame): every live instance of a type the reference could mark gets this mod's
        // marker, so the scan is not limited to the hosts whose creation hook happened to run first.
        EnsureSessionMarkHosts();

        // The zone the command answers for is read once here, not once per instance: the whole scan compares against this id and
        // this display number.
        int targetZoneNumber = DisplayNumber(targetZone);
        int targetZoneId = 0;
        try
        {
            targetZoneId = targetZone.ID;
        }
        catch (Exception)
        {
            // An unreadable zone id matches no instance, so every candidate below answers "not this zone" instead of guessing.
        }
        // The markers of this mod, one snapshot per command: never a scene walk here.
        List<ItemMarkerBase> markers = ItemMarkerManager.SnapshotMarkers();

        for (int index = 0; index < markers.Count; index++)
        {
            ItemMarkerBase marker = markers[index];
            if (marker == null)
                continue;

            try
            {
                if (marker.SessionMarkItemSource != null)
                    CollectItem(plan, targetZone, targetZoneNumber, targetZoneId, targetDimension, crossZone, marker, results);
                else
                    CollectFacility(plan, targetZoneNumber, targetZoneId, targetDimension, crossZone, marker, results);
            }
            catch (Exception)
            {
                // One unreadable instance may never abort the whole scan.
            }
        }
    }

    // The eight instance types the sweep must cover, in the exact order SweepScene walks them. Indexes are the only thing
    // the per-slice bookkeeping keeps; the names are resolved once when the completion line is written.
    private static readonly string[] SweepTypeNames =
    {
        "ItemInLevel",
        "LG_ComputerTerminal",
        "LG_HSU",
        "LG_BulkheadDoorController_Core",
        "LG_PowerGenerator_Core",
        "LG_ResourceContainer_Storage",
        "LG_WeakDoor",
        "LG_SecurityDoor",
    };

    private static readonly Func<IEnumerable<SessionMarkSweepSlice>> CreateSweep = SweepScene;

    internal static bool SceneReady => SceneIndex.SweptThisLevel;

    /// <summary>Name of the type index carried by a <see cref="SessionMarkSweepSlice"/> ("none" when no slice ran).</summary>
    internal static string SweepTypeName(int typeIndex)
        => typeIndex >= 0 && typeIndex < SweepTypeNames.Length ? SweepTypeNames[typeIndex] : "none";

    /// <summary>
    /// Advances the factory warmup by exactly one slice (one native lookup or one paced host-creation batch). The call is
    /// made from the host's Update on the Unity main thread; nothing here moves Unity API to another thread.
    /// </summary>
    internal static void WarmupStep()
    {
        if (!SceneReady)
        {
            SceneIndex.BeginWarmup();
            SceneIndex.Advance(CreateSweep, finish: false);
        }
    }

    private static void EnsureSessionMarkHosts()
    {
        bool levelLive = IsLevelLive();
        SceneIndex.BeginCommand();
        if (!SceneIndex.NeedsCommandSweep(levelLive))
        {
            SceneIndex.NoteSkippedSweep();
            return;
        }

        // The command completes only whatever the factory warmup hasn't already done.
        SceneIndex.Advance(CreateSweep, finish: true);
    }

    private static IEnumerable<SessionMarkSweepSlice> SweepScene()
    {
        foreach (var work in HostAll<ItemInLevel, ItemInLevel_Marker>(0)) yield return work;
        foreach (var work in HostAll<LG_ComputerTerminal, LG_ComputerTerminal_Marker>(1)) yield return work;
        foreach (var work in HostAll<LG_HSU, LG_HSU_Marker>(2)) yield return work;
        foreach (var work in HostAll<LG_BulkheadDoorController_Core, LG_BulkheadDoorController_Marker>(3)) yield return work;
        foreach (var work in HostAll<LG_PowerGenerator_Core, LG_PowerGenerator_Marker>(4)) yield return work;
        foreach (var work in HostAll<LG_ResourceContainer_Storage, LG_ResourceContainer_Storage_Marker>(5)) yield return work;
        foreach (var work in HostAll<LG_WeakDoor, LG_WeakDoor_Marker>(6)) yield return work;
        foreach (var work in HostAll<LG_SecurityDoor, LG_SecurityDoor_Marker>(7)) yield return work;
    }

    /// <summary>
    /// Whether the game is inside a running level right now. Only then is the level's sweep cached: while the level is
    /// still being built every command sweeps, because that is the window in which instances are still appearing. A state
    /// this machine cannot read answers "not live", i.e. the safe direction (sweep instead of reuse).
    /// </summary>
    private static bool IsLevelLive()
    {
        try
        {
            return GameStateManager.CurrentStateName is eGameStateName.InLevel or eGameStateName.Slim;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Indexes one instance type: a native <c>FindObjectsOfType</c> lookup is its own slice, and marker hosting happens in
    /// later slices that never share a frame with a lookup. A host slice stops once the pacer's time budget / host cap /
    /// instance cap is reached, so a slow marker creation cannot pile another one onto the same frame. Coverage, the
    /// already-hosted skip (<see cref="Host{TMarker}"/>) and the security-door locks skip are unchanged.
    /// </summary>
    private static IEnumerable<SessionMarkSweepSlice> HostAll<TInstance, TMarker>(int typeIndex)
        where TInstance : Component where TMarker : ItemMarkerBase
    {
        long lookupStarted = Stopwatch.GetTimestamp();
        TInstance[] found = UnityEngine.Object.FindObjectsOfType<TInstance>();
        long lookupTicks = Stopwatch.GetTimestamp() - lookupStarted;
        // The native query is one frame's work, separate from component creation: yielding here ends this frame's slice.
        yield return new SessionMarkSweepSlice(SessionMarkSweepSliceKind.Lookup, typeIndex, 0, 0, lookupTicks);
        if (found == null || found.Length == 0)
            yield break;

        bool skipLockedSecurityDoors = typeof(TMarker) == typeof(LG_SecurityDoor_Marker);
        int index = 0;
        while (index < found.Length)
        {
            long sliceStarted = Stopwatch.GetTimestamp();
            int examined = 0;
            int added = 0;
            while (index < found.Length)
            {
                TInstance instance = found[index++];
                examined++;
                if (instance != null && skipLockedSecurityDoors
                    && instance.GetComponent<LG_SecurityDoor_Locks_Marker>() != null)
                {
                    // A security door the locks marker already owns is not hosted twice.
                }
                else if (Host<TMarker>(instance))
                {
                    added++;
                }

                if (!SessionMarkWarmupPacer.ContinueHostSlice(examined, added, Stopwatch.GetTimestamp() - sliceStarted))
                    break;
            }

            long sliceTicks = Stopwatch.GetTimestamp() - sliceStarted;
            yield return new SessionMarkSweepSlice(SessionMarkSweepSliceKind.Host, typeIndex, examined, added, sliceTicks);
        }
    }

    /// <summary>
    /// Gives one instance this mod's marker if it does not carry one yet, and answers whether it created one. An instance
    /// that already refused a marker of this type this level is not asked again (see <see cref="SessionMarkUnhostable"/>),
    /// so the sweep of a level can never add and destroy one component per command.
    /// </summary>
    private static bool Host<TMarker>(Component instance) where TMarker : ItemMarkerBase
    {
        if (instance == null)
            return false;

        try
        {
            if (instance.GetComponent<TMarker>() != null)
                return false;

            // An instance that already refused a marker of this type this level is not asked again: the marker it would
            // create destroys itself on the spot, so trying again would only add and destroy one component per command.
            int instanceId = InstanceIdOf(instance);
            if (Unhostable.Contains(instanceId))
                return false;

            TMarker marker = instance.gameObject.AddComponent<TMarker>();
            marker.SetupNavMarker(instance);
            if (!marker.SessionMarkHostRefused)
                return true;

            Unhostable.Note(instanceId);
            return false;
        }
        catch (Exception)
        {
            // One instance this machine cannot host is skipped; every other instance of the level is still considered.
            Unhostable.Note(InstanceIdOf(instance));
            return false;
        }
    }

    /// <summary>
    /// The instance id Unity assigns to one object on this client. Only ever used as a key of this machine's own
    /// bookkeeping - it is <em>not</em> an identity and nothing of it ever reaches the wire.
    /// </summary>
    private static int InstanceIdOf(Component instance)
    {
        try
        {
            return instance != null ? instance.GetInstanceID() : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static void CollectItem(
        in SessionMarkPlan plan,
        LG_Zone targetZone,
        int targetZoneNumber,
        int targetZoneId,
        int targetDimension,
        bool crossZone,
        ItemMarkerBase marker,
        List<SessionMarkTarget> results)
    {
        ItemInLevel item = marker.SessionMarkItemSource;
        if (item == null || !marker.SessionMarkEligible)
            return;

        LG_GenericTerminalItem terminalItem = TerminalItemOf(marker);
        SessionMarkItemFacts facts = ReadFacts(item, terminalItem != null ? terminalItem.TerminalItemKey : null);

        SessionMarkCategory? classified = SessionMarkFilters.Classify(facts);
        if (classified == null)
            return;

        // The item groups are never taken from another zone: the reference scanned its three item registries only while the
        // query zone was the terminal's own zone (flag4, NetmapOverridePatch.cs:298/311/368/404). That rule, the group's own
        // switch and the placement proofs are all decided by one function, so the render path and the regression suite can
        // never disagree about whether this instance is shown.
        SessionMarkTargetKind kind = KindOf(classified.Value);

        // Where the instance lives, through the same proofs the reference used: its own course node, the node the terminal
        // item it was built with carries, then the area it is parented to (the reference's FindParentArea), and finally the
        // FloorItemLocation text the game itself stores on the terminal item.
        // The chain is the shared proof (<see cref="SessionMarkItemPlacement"/>): own node, the node of the terminal item the
        // instance was built with, the node of the container that really holds it, then the area it is parented to. The
        // source is kept because the share gate below reads the same answer the placement was taken from.
        AIG_CourseNode node = PlacementNodeOf(item, terminalItem, out SessionMarkNodeSource placementSource);

        LG_Zone zone = node != null ? node.m_zone : null;
        bool nodePlacementKnown = node != null && zone != null;
        bool originZone = nodePlacementKnown && zone.ID == targetZoneId;
        // The floor text is only consulted when this machine cannot place the instance at all: a real node wins over the text in
        // SessionMarkParity.ProvenZone, so reading the text first would be a native read whose answer is thrown away.
        bool floorProves = !nodePlacementKnown && FloorLocationProvesZone(terminalItem, targetZoneNumber);
        // A real node wins: a floor text never makes an instance pass for a zone its own node contradicts (see
        // SessionMarkParity.ProvenZone). Only an instance this machine cannot place at all is answered by its text.
        bool zoneProven = SessionMarkParity.ProvenZone(nodePlacementKnown, originZone, floorProves);
        // A dimension this machine cannot read on either side is not a contradiction: it is not a proof, so the instance is
        // not dropped here - the marker stays on its own gates and the placement simply stays unproven.
        int nodeDimension = node != null ? DimensionIndex(node) : -1;
        bool dimensionContradicts = nodePlacementKnown && !originZone && targetDimension >= 0 && nodeDimension >= 0
            && nodeDimension != targetDimension;
        if (!SessionMarkParity.IsDisplayed(plan, new SessionMarkParity.SessionMarkCandidate(
                kind, facts.Key, facts.PublicName, facts.Archetype, null,
                crossZone, zoneProven, dimensionContradicts)))
            return;

        // A selected instance is marked here whatever its identity answer is: the identity only decides whether the entry
        // may travel. An instance that is provably placed and provably identified is shared; everything else keeps a
        // stable id of its own (the container's slot, this machine's own ordinal inside that container) and stays local,
        // so no shared scan ever addresses a lookalike elsewhere and a checkpoint can still restore exactly this one.
        SessionMarkIdentityKind identityKind = Identify(item, facts, out ulong keyHash, out int slot, out ulong instance);

        bool identified = SessionMarkItemPlacement.IdentifiedForSharing(placementSource, zone != null, identityKind);
        results.Add(BuildTarget(
            marker, kind, node, targetZone, targetZoneNumber, targetZoneId, targetDimension,
            keyHash, slot, instance, identityKind, false, identified));
    }

    private static void CollectFacility(
        in SessionMarkPlan plan,
        int targetZoneNumber,
        int targetZoneId,
        int targetDimension,
        bool crossZone,
        ItemMarkerBase marker,
        List<SessionMarkTarget> results)
    {
        // The device family this marker stands for, decided before any native field of the instance is read. A marker type the
        // reference's device registries do not name - the disinfection station, the HSU activator, anything this build does not
        // know - is not a session target at all: answering it as a terminal would report a terminal that is not there and let it
        // travel as one. Deciding it first also means such a marker never costs a node, a position or a terminal-item read.
        // A facility kind this build added (the ordinary weak door, the security door the locks marker does not cover, the
        // container body) is only a target of an explicit query - a word the player typed, or -A -, which the shared decision
        // keeps enforcing per kind (a security door follows the reference's own no-filter rule). Every device family may be
        // answered for another zone, exactly like the reference, which is what the same decision checks through the placement
        // proofs.
        if (!SessionMarkParity.TryFacilityKindFor(marker.GetType().Name, marker.SessionMarkFacilityKind,
                out SessionMarkTargetKind kind))
            return;

        AIG_CourseNode node = marker.CourseNode;
        if (node == null)
            node = SessionMarkFacilityNode.AreaOf(marker);

        LG_Zone zone = node != null ? node.m_zone : null;
        bool nodePlacementKnown = zone != null;
        bool originZone = nodePlacementKnown && zone.ID == targetZoneId;
        // The floor text is read only for an instance this machine cannot place at all: a real node wins over the text in
        // SessionMarkParity.ProvenZone, so reading it first would be a native read whose answer is thrown away.
        bool floorProves = !nodePlacementKnown && FloorLocationProvesZone(TerminalItemOf(marker), targetZoneNumber);
        bool zoneProven = SessionMarkParity.ProvenZone(nodePlacementKnown, originZone, floorProves);
        // Same guard as the item path: an unreadable dimension is not a contradiction, and a real node on another floor is.
        int facilityDimension = node != null ? DimensionIndex(node) : -1;
        bool dimensionContradicts = nodePlacementKnown && !originZone && targetDimension >= 0 && facilityDimension >= 0
            && facilityDimension != targetDimension;

        FacilityText(marker, out string key, out string title);
        if (!SessionMarkParity.IsDisplayed(plan, new SessionMarkParity.SessionMarkCandidate(
                kind, key, title, null, marker.SessionMarkFacilityKind,
                crossZone, zoneProven, dimensionContradicts)))
            return;

        ulong keyHash = SessionMarkKeys.HashFirst(key, title, null);
        ulong instance = 0UL;
        SessionMarkIdentityKind identityKind = SessionMarkIdentityKind.None;
        if (nodePlacementKnown && keyHash != 0UL && TryFacilityIdentity(marker, out ulong placed))
        {
            instance = placed;
            identityKind = SessionMarkIdentityKind.PlacedBlock;
        }
        else
        {
            // Unprovable identity: the mark is still shown here, it only never travels. The position it does carry is
            // what lets a checkpoint find that very instance again.
            TryFacilityIdentity(marker, out instance);
        }

        bool identified = SessionMarkParity.IdentifiedForSharing(nodePlacementKnown, identityKind);
        results.Add(BuildTarget(
            marker, kind, node, null, targetZoneNumber, targetZoneId, targetDimension,
            keyHash, -1, instance, identityKind, crossZone, identified));
    }

    /// <summary>
    /// One selected instance as the session data the store, the wire and the checkpoint use. The node, the zone id and the
    /// dimension come from the instance when this machine could place it; otherwise the zone the scan proved stands in -
    /// with that zone's own dimension, which is the dimension its floor is on - so the entry still owns a stable id of its
    /// own and the marker knows where it belongs. Such an entry never travels (<paramref name="identified"/> is what the
    /// caller decided, and it is never true for a placement this machine could not prove), so an unproven placement can
    /// never address a lookalike on another machine.
    /// </summary>
    private static SessionMarkTarget BuildTarget(
        ItemMarkerBase marker,
        SessionMarkTargetKind kind,
        AIG_CourseNode node,
        LG_Zone targetZone,
        int targetZoneNumber,
        int targetZoneId,
        int targetDimension,
        ulong keyHash,
        int slot,
        ulong instance,
        SessionMarkIdentityKind identityKind,
        bool crossZone,
        bool identified)
    {
        LG_Zone zone = node != null ? node.m_zone : null;
        // The marker paints with this pair when the instance's own node cannot prove where it lives, so it is the proven
        // zone and that zone's dimension - never the number the player typed and never the query's own dimension. The zone id
        // is the one the command read once, so a target never pays a native read of its own.
        int provenDimension = node != null ? DimensionIndex(node) : DimensionIndex(targetZone);
        return new SessionMarkTarget
        {
            Data = new SessionMarkItem(
                zone != null ? DisplayNumber(zone) : targetZoneNumber,
                zone != null ? zone.ID : targetZoneId,
                node != null ? node.NodeID : 0,
                provenDimension >= 0 ? provenDimension : targetDimension,
                keyHash,
                slot,
                instance,
                identityKind),
            Kind = kind,
            Marker = marker,
            CrossZone = crossZone,
            // The wire format has one "no node" sentinel (node id 0), so an instance whose own node answers 0 keeps its local
            // mark and its local visibility and is simply never put on the wire - the receiver could not tell it from an
            // entry without a node. A zone id of 0 (the spawn area) is a real zone and is not affected.
            Identified = identified && provenDimension >= 0
                && SessionMarkItemPlacement.CanTravelWithNode(node != null, node != null ? node.NodeID : 0),
        };
    }

    /// <summary>
    /// The terminal item of a marker. The item registry of the reference read this component's
    /// <c>TerminalItemKey</c>/<c>FloorItemLocation</c>; the device markers of this mod cache the same component, so the two
    /// interfaces answer with the same text whatever path created the marker.
    /// </summary>
    private static LG_GenericTerminalItem TerminalItemOf(ItemMarkerBase marker)
    {
        if (marker == null)
            return null;

        LG_GenericTerminalItem captured = marker.SessionMarkTerminalItem;
        if (captured != null)
            return captured;

        try
        {
            return marker.GetComponentInChildren<LG_GenericTerminalItem>(true);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The node of one item, through the shared proof chain (<see cref="SessionMarkItemPlacement"/>): the instance's own
    /// node, the node of the terminal item it was built with, the node the container that really holds it was registered
    /// under, and finally the area it is parented to. Each read is guarded on its own, so an unreadable source is answered
    /// by the next one instead of taking the whole placement down.
    /// </summary>
    private static AIG_CourseNode PlacementNodeOf(ItemInLevel item, LG_GenericTerminalItem terminalItem)
        => PlacementNodeOf(item, terminalItem, out _);

    /// <summary>
    /// The same chain with the source it answered from, for the scan that has to say so. The scan and the resolver both
    /// call this, so an entry of a marker whose node is only reachable through the container step is matched instead of
    /// silently refused.
    /// </summary>
    private static AIG_CourseNode PlacementNodeOf(ItemInLevel item, LG_GenericTerminalItem terminalItem, out SessionMarkNodeSource source)
    {
        AIG_CourseNode own = ItemNode(item);
        AIG_CourseNode terminal = terminalItem != null ? TerminalNode(terminalItem) : null;
        AIG_CourseNode container = ContainerNode(item);
        AIG_CourseNode area = SessionMarkFacilityNode.AreaOf(item);
        source = SessionMarkItemPlacement.Choose(own != null, terminal != null, container != null, area != null);
        switch (source)
        {
            case SessionMarkNodeSource.Own:
                return own;
            case SessionMarkNodeSource.Terminal:
                return terminal;
            case SessionMarkNodeSource.Container:
                return container;
            case SessionMarkNodeSource.Area:
                return area;
            default:
                AIG_CourseNode pickupNode = PickupStateNode(item);
                if (pickupNode != null)
                    source = SessionMarkNodeSource.PickupState;
                return pickupNode;
        }
    }

    private static AIG_CourseNode PickupStateNode(ItemInLevel item)
    {
        try
        {
            var sync = item.internalSync;
            if (sync == null)
                return null;

            var state = sync.GetCurrentState();
            return state.status == ePickupItemStatus.PlacedInLevel && state.placement.node.TryGet(out var node)
                ? node : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The instance's own course node, or null when it has none or the read fails.</summary>
    private static AIG_CourseNode ItemNode(ItemInLevel item)
    {
        if (item == null)
            return null;

        try
        {
            return item.CourseNode;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The node the terminal item an instance was built from carries, or null.</summary>
    private static AIG_CourseNode TerminalNode(LG_GenericTerminalItem terminalItem)
    {
        try
        {
            return terminalItem.SpawnNode;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The node of the container that really holds this instance: <c>iLG_ResourceContainer_Core.SpawnNode</c>, the value
    /// the level generator handed that very container - the same placement its own body marker uses. Read from the item's
    /// own <c>container</c> field, so no other container, no neighbouring instance and no player position is ever used.
    /// Answers null for a loose item, for a container whose core is not readable yet, and for an instance this machine
    /// cannot tie to a container at all.
    /// </summary>
    private static AIG_CourseNode ContainerNode(ItemInLevel item)
    {
        if (item == null)
            return null;

        try
        {
            LG_ResourceContainer_Storage container = item.container;
            if (container == null)
                return null;

            Transform own = item.transform;
            if (own == null)
                return null;

            // The container field can outlive the moment the instance really sat in that box: a picked up or moved item keeps
            // the old pointer. Ownership is therefore proven on the real object tree - the instance hangs under the container
            // itself, or under one of the container's serialized storage slots (the same relation SlotOrdinal uses) - and
            // never assumed. A read that fails proves nothing either way and stays at "no container node".
            bool underContainer = IsSelfOrAncestor(own, container.transform);
            bool underProvenSlot = SlotOrdinal(item, container) != SessionMarkContainerSlot.Unresolved;
            if (!SessionMarkItemPlacement.ContainerOwns(true, underContainer, underProvenSlot))
                return null;

            iLG_ResourceContainer_Core core = container.m_core;
            return core != null ? core.SpawnNode : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Whether the instance's own floor text names the zone the scan is aimed at.</summary>
    private static bool FloorLocationProvesZone(LG_GenericTerminalItem terminalItem, int targetZoneNumber)
    {
        if (terminalItem == null || targetZoneNumber <= 0)
            return false;

        try
        {
            return SessionMarkParity.FloorLocationNamesZone(terminalItem.FloorItemLocation, targetZoneNumber);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>The item category as the fine-grained target kind the parity rules need.</summary>
    private static SessionMarkTargetKind KindOf(SessionMarkCategory category)
    {
        switch (category)
        {
            case SessionMarkCategory.Consumable:
                return SessionMarkTargetKind.Consumable;
            case SessionMarkCategory.ResourcePack:
                return SessionMarkTargetKind.ResourcePack;
            default:
                return SessionMarkTargetKind.KeyItem;
        }
    }

    /// <summary>
    /// Reads the same identity facts for a new scan, an incoming entry and a checkpoint. Preserves legacy identities;
    /// pickups without a proven slot or spawn wrapper can instead travel by their own synchronized pickup state.
    /// </summary>
    internal static SessionMarkIdentityKind Identify(
        ItemInLevel item,
        in SessionMarkItemFacts facts,
        out ulong keyHash,
        out int slot,
        out ulong instance,
        SessionMarkIdentityKind expected = SessionMarkIdentityKind.None)
    {
        keyHash = SessionMarkKeys.HashFirst(facts.Key, facts.PublicName, facts.Archetype);
        slot = -1;
        instance = 0UL;

        if (item == null)
            return SessionMarkIdentityKind.None;

        if (expected == SessionMarkIdentityKind.Replicator)
        {
            instance = ReplicatorKey(item);
            return instance != 0UL ? SessionMarkIdentityKind.Replicator : SessionMarkIdentityKind.None;
        }

        if (expected == SessionMarkIdentityKind.PickupReplicator)
            return TryPickupIdentity(item, out keyHash, out instance)
                ? SessionMarkIdentityKind.PickupReplicator : SessionMarkIdentityKind.None;

        LG_ResourceContainer_Storage container = null;
        try
        {
            container = item.container;
        }
        catch (Exception)
        {
            container = null;
        }

        bool containerItem = container != null;
        int containerSlot = containerItem ? SlotOrdinal(item, container) : SessionMarkContainerSlot.Unresolved;
        ulong containerIdentity = containerItem ? ContainerIdentity(container) : 0UL;
        // Keep an existing shared slot or wrapper identity, but prefer the pickup's own network ID to positions or local ordinals.
        bool slotProven = containerSlot >= 0 && containerIdentity != 0UL;
        ulong replicated = slotProven ? 0UL : ReplicatorKey(item);
        if (expected == SessionMarkIdentityKind.None && !slotProven && replicated == 0UL
            && TryPickupIdentity(item, out ulong pickupKey, out ulong pickupInstance))
        {
            keyHash = pickupKey;
            instance = pickupInstance;
            return SessionMarkIdentityKind.PickupReplicator;
        }

        ulong position = PositionIdentity(item);
        int localOrdinal = -1;
        if (containerItem && !slotProven && replicated == 0UL)
        {
            UnresolvedSlotOrdinal();
            localOrdinal = LocalOrdinal(container, item);
        }

        return SessionMarkInstanceIdentity.Decide(
            containerItem,
            containerSlot,
            containerIdentity,
            replicated,
            position,
            localOrdinal,
            out slot,
            out instance);
    }

    /// <summary>
    /// This machine's own ordinal of one instance inside one container, from the per-run instance map. Keys are native
    /// handles, so the answer is meaningful here only - which is exactly why the entry built from it never travels.
    /// </summary>
    private static int LocalOrdinal(LG_ResourceContainer_Storage container, ItemInLevel item)
    {
        try
        {
            return LocalOrdinals.OrdinalFor(HandleOf(container), HandleOf(item));
        }
        catch (Exception)
        {
            return -1;
        }
    }

    /// <summary>The native address of one object as a plain number, or 0 when it cannot be read. A local map key only.</summary>
    private static ulong HandleOf(UnityEngine.Object instance)
    {
        if (instance == null)
            return 0UL;

        try
        {
            return unchecked((ulong)instance.Pointer.ToInt64());
        }
        catch (Exception)
        {
            return 0UL;
        }
    }

    /// <summary>
    /// The identity text of one facility marker and the hash both machines compare. A marker that carries a facility kind
    /// (the door and container bodies this build adds) is identified by that fixed kind: the same text on every machine, and
    /// never a live title that a client could change. Every other facility keeps the reference rule - its terminal item key
    /// and the title it shows - so the existing kinds answer exactly as before.
    /// </summary>
    internal static bool TryFacilityKey(ItemMarkerBase marker, out string key, out string title, out ulong keyHash)
    {
        FacilityText(marker, out key, out title);
        keyHash = SessionMarkKeys.HashFirst(key, title, null);
        return keyHash != 0UL;
    }

    /// <summary>
    /// The two texts a facility is selected and identified by, without hashing them: the fixed kind for the marker types this
    /// build added, otherwise the terminal item key and the title the marker shows. The scan needs the pair before it decides,
    /// so both readers share this one definition instead of each re-deriving the rule.
    /// </summary>
    internal static void FacilityText(ItemMarkerBase marker, out string key, out string title)
    {
        string kind = marker != null ? marker.SessionMarkFacilityKind : null;
        if (kind != null)
        {
            key = kind;
            title = kind;
            return;
        }

        LG_GenericTerminalItem terminalItem = TerminalItemOf(marker);
        key = terminalItem != null ? terminalItem.TerminalItemKey : null;
        title = marker != null ? marker.SessionMarkTitleText : null;
    }

    private static bool TryFacilityIdentity(ItemMarkerBase marker, out ulong instance)
    {
        instance = 0UL;
        try
        {
            Transform transform = marker != null ? marker.transform : null;
            if (transform == null)
                return false;

            Vector3 position = transform.position;
            instance = SessionMarkKeys.CombinePosition(position.x, position.y, position.z);
            return instance != 0UL;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Turns a received entry - or one restored from a checkpoint - back into one live marker of this machine. The node,
    /// the zone id and the dimension have to agree, then the identifying text, then the <em>same</em> identity kind with
    /// the same discriminator; four instances that share a key are told apart by their own container slot (or by this
    /// machine's own ordinal for that instance), and a loose item by its own replicator key or its own level-placed
    /// position. When more than one candidate answers, the entry is refused: a wrong marker is worse than a missing one,
    /// and the damage stays inside that single entry.
    /// <para>
    /// The candidate facts are read exactly the way the scan read them - the same node fallback, the same terminal item,
    /// the same identity function - because a resolver that re-derived them differently would silently refuse every entry
    /// of a marker the scan had to place through its fallback.
    /// </para>
    /// </summary>
    internal static bool TryResolve(in SessionMarkItem data, out ItemMarkerBase marker, List<ItemMarkerBase> snapshot = null)
    {
        marker = null;
        List<ItemMarkerBase> markers = snapshot ?? ItemMarkerManager.SnapshotMarkers();
        int matches = 0;

        for (int index = 0; index < markers.Count; index++)
        {
            ItemMarkerBase candidate = markers[index];
            if (candidate == null)
                continue;

            try
            {
                if (candidate.SessionMarkItemSource != null)
                {
                    if (!MatchesItem(candidate, data))
                        continue;
                }
                else if (!MatchesFacility(candidate, data))
                {
                    continue;
                }

                matches++;
                if (!SessionMarkMatch.ExactlyOne(matches))
                {
                    marker = null;
                    return false;
                }

                marker = candidate;
            }
            catch (Exception)
            {
                // A dead native handle cannot be matched; it also cannot be marked.
            }
        }

        return marker != null;
    }

    private static bool MatchesItem(ItemMarkerBase candidate, in SessionMarkItem data)
    {
        if (!candidate.SessionMarkEligible)
            return false;

        ItemInLevel item = candidate.SessionMarkItemSource;
        if (item == null)
            return false;

        // The very same readings the scan used: the terminal item through the shared reader, the node through the shared
        // fallback chain, the identity through the shared decision.
        LG_GenericTerminalItem terminalItem = TerminalItemOf(candidate);
        AIG_CourseNode node = PlacementNodeOf(item, terminalItem);
        LG_Zone zone = node != null ? node.m_zone : null;
        int nodeId = node != null ? node.NodeID : 0;
        if (data.NodeId != 0 && nodeId != data.NodeId)
            return false;
        SessionMarkItemFacts facts = ReadFacts(item, terminalItem != null ? terminalItem.TerminalItemKey : null);
        SessionMarkIdentityKind kind = Identify(item, facts, out ulong keyHash, out int slot, out ulong instance, data.Kind);

        return SessionMarkMatch.Accepts(data, new SessionMarkMatchFacts(
            eligible: true,
            nodeKnown: node != null,
            nodeId: nodeId,
            zoneKnown: zone != null,
            zoneId: zone != null ? zone.ID : 0,
            dimensionIndex: node != null ? DimensionIndex(node) : -1,
            keyHash,
            kind,
            slot,
            instance,
            zoneProven: FloorLocationProvesZone(terminalItem, data.ZoneNumber)));
    }

    private static bool MatchesFacility(ItemMarkerBase candidate, in SessionMarkItem data)
    {
        AIG_CourseNode node = candidate.CourseNode;
        if (node == null)
            node = SessionMarkFacilityNode.AreaOf(candidate);

        LG_Zone zone = node != null ? node.m_zone : null;

        if (!TryFacilityKey(candidate, out _, out _, out ulong keyHash))
            return false;

        ulong instance = 0UL;
        SessionMarkIdentityKind kind = SessionMarkIdentityKind.None;
        if (node != null && zone != null && TryFacilityIdentity(candidate, out ulong placed))
        {
            instance = placed;
            kind = SessionMarkIdentityKind.PlacedBlock;
        }
        else
        {
            TryFacilityIdentity(candidate, out instance);
        }

        return SessionMarkMatch.Accepts(data, new SessionMarkMatchFacts(
            eligible: true,
            nodeKnown: node != null,
            nodeId: node != null ? node.NodeID : 0,
            zoneKnown: zone != null,
            zoneId: zone != null ? zone.ID : 0,
            dimensionIndex: node != null ? DimensionIndex(node) : -1,
            keyHash,
            kind,
            slot: -1,
            instance,
            zoneProven: FloorLocationProvesZone(TerminalItemOf(candidate), data.ZoneNumber)));
    }

    /// <summary>
    /// What the instance really is, read from the pickup class it carries. These classes derive from <c>ItemInLevel</c>, so
    /// the cast is an exact class test and never a guess; an instance that is none of them is not classified at all, which
    /// is what keeps a battery or a fog repeller out of a <c>RES</c> scan.
    /// </summary>
    internal static SessionMarkItemFacts ReadFacts(ItemInLevel item, string terminalKey)
    {
        bool consumable = false;
        bool resourcePack = false;
        bool carryKey = false;

        try
        {
            consumable = item.TryCast<ConsumablePickup_Core>() != null;
        }
        catch (Exception)
        {
        }

        try
        {
            resourcePack = item.TryCast<ResourcePackPickup>() != null;
        }
        catch (Exception)
        {
        }

        try
        {
            carryKey = item.TryCast<KeyItemPickup_Core>() != null || item.TryCast<CarryItemPickup_Core>() != null;
        }
        catch (Exception)
        {
        }

        return new SessionMarkItemFacts(consumable, resourcePack, carryKey, terminalKey, SafeName(item, true), SafeName(item, false));
    }

    private static string SafeName(ItemInLevel item, bool publicName)
    {
        try
        {
            return publicName ? item.PublicName : item.ArchetypeName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Slot of an item inside its container, taken from the container itself instead of from an enumeration order: the
    /// game serializes <c>LG_ResourceContainer_Storage.m_storageSlots</c>, and every <c>StorageSlot</c> holds its own align
    /// transform per content kind. The spawned item sits under the align transform of the slot the level filled, so
    /// (slot index, content kind) is the same pair on every machine of the session - while
    /// <c>GetComponentsInChildren</c> follows the order in which <em>this</em> client happened to spawn the items, which
    /// is exactly what could differ between two clients.
    /// <para>
    /// Nothing is guessed: if the item cannot be tied to exactly one align transform of this container (no storage slots,
    /// a container built at runtime, a dead handle), the answer is <see cref="SessionMarkContainerSlot.Unresolved"/> and the
    /// entry is refused instead of being matched to "the same-looking twin" somewhere else. Four items in one container
    /// keep four distinct ordinals because they sit in four different slots.
    /// </para>
    /// </summary>
    internal static int SlotOrdinal(ItemInLevel item, LG_ResourceContainer_Storage container)
    {
        if (item == null || container == null)
            return SessionMarkContainerSlot.Unresolved;

        try
        {
            Il2CppReferenceArray<StorageSlot> slots = container.m_storageSlots;
            if (slots == null || slots.Length == 0)
                return SessionMarkContainerSlot.Unresolved;

            Transform own = item.transform;
            if (own == null)
                return SessionMarkContainerSlot.Unresolved;

            for (int slotIndex = 0; slotIndex < slots.Length; slotIndex++)
            {
                StorageSlot slot = slots[slotIndex];
                if (slot == null)
                    continue;

                for (int kind = 0; kind < SessionMarkContainerSlot.AlignKinds; kind++)
                {
                    Transform align = AlignTransform(slot, kind);
                    if (align == null)
                        continue;

                    if (IsSelfOrAncestor(own, align))
                        return SessionMarkContainerSlot.Encode(slotIndex, kind);
                }
            }
        }
        catch (Exception)
        {
            // A dead handle, an absent native array: this instance simply has no slot this machine can prove.
        }

        return SessionMarkContainerSlot.Unresolved;
    }

    /// <summary>
    /// The align transform of one content kind of a serialized storage slot, in the fixed order the encoder uses. Every
    /// read is a plain property read of the game's own slot data; nothing is written.
    /// </summary>
    private static Transform AlignTransform(StorageSlot slot, int kind)
    {
        switch (kind)
        {
            case 0: return slot.ResourcePack;
            case 1: return slot.CommoditySmall;
            case 2: return slot.CommodityMedium;
            case 3: return slot.CommodityLarge;
            case 4: return slot.Consumable;
            case 5: return slot.Keycard;
            case 6: return slot.Prop;
            default: return null;
        }
    }

    /// <summary>
    /// Whether <paramref name="candidate"/> is the transform itself or one of its (bounded) parents - the item is spawned
    /// under the align transform of its slot, and this is the only relation used to place it.
    /// </summary>
    private static bool IsSelfOrAncestor(Transform transform, Transform candidate)
    {
        Transform current = transform;
        for (int depth = 0; depth < MaxSlotAncestorDepth && current != null; depth++)
        {
            if (current == candidate)
                return true;

            current = current.parent;
        }

        return false;
    }

    /// <summary>
    /// An unresolved container item had neither a provable slot nor a usable replication identity; reported once per session.
    /// </summary>
    private static void UnresolvedSlotOrdinal()
    {
        if (!_slotUnresolvedLogged)
        {
            _slotUnresolvedLogged = true;
            Logs.LogWarning("A container item had no provable storage slot or usable replication identity, so its NB mark stayed local. "
                + "This line is written once per session.");
        }

    }

    /// <summary>
    /// Identity of a container: the position the level placed it at. Two containers of one level never share a position,
    /// and the position is the same number on every machine of the session, which is what makes "this container, this slot"
    /// mean the same thing everywhere.
    /// </summary>
    private static ulong ContainerIdentity(LG_ResourceContainer_Storage container)
    {
        if (container == null)
            return 0UL;

        try
        {
            Vector3 position = container.transform.position;
            return SessionMarkKeys.CombinePosition(position.x, position.y, position.z);
        }
        catch (Exception)
        {
            return 0UL;
        }
    }

    /// <summary>Identity of a loose level-placed item when the game did not hand it a replicated instance key.</summary>
    private static ulong PositionIdentity(ItemInLevel item)
    {
        try
        {
            Vector3 position = item.transform.position;
            return SessionMarkKeys.CombinePosition(position.x, position.y, position.z);
        }
        catch (Exception)
        {
            return 0UL;
        }
    }

    private static bool TryPickupIdentity(ItemInLevel item, out ulong keyHash, out ulong instance)
    {
        keyHash = instance = 0UL;
        try
        {
            // Level-placed resource packs and consumables use their own sync component even when they have no spawn wrapper.
            IReplicator replicator = item.internalSync?.GetReplicator();
            if (replicator == null)
                return false;

            ushort key = replicator.Key;
            // A default or stale key must not identify an item whose replicator isn't registered under that key.
            if (key is 0 or ushort.MaxValue || !SNet_Replication.TryGetReplicator(key, out var registered)
                || registered == null || registered.Pointer != replicator.Pointer)
                return false;

            var block = item.ItemDataBlock;
            return block != null && SessionMarkInstanceIdentity.TryPickupReplicator(
                block.persistentID, (int)replicator.Type, key, out keyHash, out instance);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>The game's own replicated instance key of this item, or 0 when it has none (not spawned by replication).</summary>
    private static ulong ReplicatorKey(ItemInLevel item)
    {
        try
        {
            ReplicatedItemWrapper wrapper = item.ReplicationWrapper;
            if (wrapper == null)
                return 0UL;

            var replicator = wrapper.Replicator;
            return replicator != null ? replicator.Key : 0UL;
        }
        catch (Exception)
        {
            return 0UL;
        }
    }

    private static int DisplayNumber(LG_Zone zone)
    {
        try
        {
            LG_NavInfo navInfo = zone.NavInfo;
            return navInfo != null ? navInfo.Number : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>The local player's course node, used as the origin of a chat command.</summary>
    internal static AIG_CourseNode LocalNode()
    {
        try
        {
            PlayerAgent agent = PlayerManager.GetLocalPlayerAgent();
            return agent != null ? agent.CourseNode : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Zone id of the local player's course node, or <see cref="SessionMarkVisibility.UnknownZone"/> when it cannot be read.
    /// Used to tell an incoming facility mark of another zone (which may show here, in this dimension) from one of this
    /// zone. Zone id 0 is the spawn area's own id, so it is answered as a real zone like any other.
    /// </summary>
    internal static int LocalZoneId()
    {
        try
        {
            AIG_CourseNode node = LocalNode();
            LG_Zone zone = node != null ? node.m_zone : null;
            return zone != null ? zone.ID : SessionMarkVisibility.UnknownZone;
        }
        catch (Exception)
        {
            return SessionMarkVisibility.UnknownZone;
        }
    }

    /// <summary>How many parent steps an item is followed when it is tied to its container's slot. Deliberately small.</summary>
    private const int MaxSlotAncestorDepth = 6;

    // One line per session is enough for "this machine could not establish the level's own container slot": a level whose
    // containers expose no slots would otherwise repeat it for every item of every scan.
    private static bool _slotUnresolvedLogged;

    // This machine's own ordinal of every container item it has seen this run. Only entries the level's serialized slots
    // cannot place use it, and those never travel (SessionMarkIdentityKind.LocalInstance); it is what keeps four copies of
    // one key inside one box four marks and lets a checkpoint find each of them again.
    private static readonly SessionMarkInstanceMap LocalOrdinals = new();

    // Instances that refused this mod's marker once this level. Asking them again would add and destroy one component per
    // command for the rest of the run (see SessionMarkUnhostable).
    private static readonly SessionMarkUnhostable Unhostable = new();

    // The bounded scene walk of this level: one sweep, then every later command of the same level reuses it (see
    // SessionMarkSceneIndex). Its counters are what a diagnostics run reports per command.
    private static readonly SessionMarkSceneIndex SceneIndex = new();

    /// <summary>
    /// The sweep counters of this level, for the optional command diagnostic. It is a read-only snapshot: the numbers are
    /// cumulative for the level and are reset by <see cref="ForgetPerLevelState"/>.
    /// </summary>
    internal static SessionMarkSceneIndex SceneIndexSnapshot => SceneIndex;

    /// <summary>
    /// Drops everything that only makes sense inside one level: the local ordinals of the containers of that level, the
    /// instances that refused a marker there, and the level's one scene sweep. Called when an expedition or a level starts,
    /// so a reused native handle or a reused instance id can never leak an answer from the previous level into this one -
    /// and so the first command of the new level sweeps again.
    /// </summary>
    internal static void ForgetPerLevelState()
    {
        LocalOrdinals.Clear();
        Unhostable.Clear();
        SceneIndex.Invalidate();
        _slotUnresolvedLogged = false;
    }

    /// <summary>
    /// Drops the level's one scene sweep and nothing else. A rollback rebuilds the instances of the current level, so the
    /// sweep of this level no longer describes what is in the scene; the next command has to walk it again. The two maps the
    /// scan keeps for exact identification are deliberately left alone: the local ordinals of the container items and the
    /// instances that refused a marker still belong to this level and are exactly what a checkpoint needs to find each item
    /// again - clearing them here would lose the identity of the very entries the rollback is restoring. Read-only for
    /// everything else: no mark, no store entry and no marker is touched.
    /// </summary>
    internal static void InvalidateSceneSweep() => SceneIndex.Invalidate();
}
