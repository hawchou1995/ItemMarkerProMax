namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// The decisions the session command adds on top of a marker's own display, kept free of game types so the regression suite
/// can assert their truth table instead of trusting the interop layer to be called correctly.
/// </summary>
public static class SessionMarkVisibility
{
    /// <summary>
    /// The zone id that means "this machine could not read a zone at all". It is a sentinel and never a zone:
    /// <c>LG_Zone.ID</c> 0 is a zone the level really assigns (the spawn area of a rundown is zone 0), so 0 must be treated like
    /// every other id and can never stand in for "unknown" - that conflation is what made a session mark of the spawn zone look
    /// unproven and hide a marker the player had already discovered.
    /// <para>
    /// The display itself is decided by <see cref="SessionMarkLocalView.Contains"/> plus the marker's own rules, and by nothing else. The
    /// earlier add-only helpers - <c>ZoneGateShows</c>, <c>WorldGateShows</c>, <c>SessionProofMayHide/Allows</c> and
    /// <c>SessionPlacementShows</c> - are gone on purpose: a marker the player discovered has to keep exactly its own rule (no
    /// session flag may widen or narrow it), and a marker the session command alone lights is written by the one periodic pass.
    /// </para>
    /// </summary>
    public const int UnknownZone = int.MinValue;
    /// <summary>
    /// Whether one session target may be lit at all - and therefore counted. A facility whose own game state says "used up
    /// or defunct" (cell already inserted, sample taken, bulkhead or door no longer interactive) is not a target: it is
    /// neither highlighted nor counted, so the terminal can never report a hit the player cannot see. Everything the
    /// player's own situation adds - distance, camera, ADS, opacity - is deliberately not part of this decision: while a
    /// marker is visible the game keeps deciding those, and none of them makes a target "fail".
    /// </summary>
    public static bool IsUsableTarget(bool markerGameStateAllows) => markerGameStateAllows;

    /// <summary>
    /// The single number the terminal answers with: every target of the scan that was really lit, nothing else. A scan that
    /// skipped <paramref name="unusable"/> used-up facilities reports the rest, and one that could mark nothing reports 0
    /// instead of a count of candidates it could not show.
    /// </summary>
    public static int MarkedCount(int scanned, int unusable)
    {
        if (scanned <= 0)
            return 0;

        int skipped = unusable < 0 ? 0 : unusable;
        return skipped >= scanned ? 0 : scanned - skipped;
    }

    /// <summary>
    /// Whether the local chat entry may consume one line: an exact <c>/NB</c> token <em>and</em> proof that this machine sent
    /// it. Nothing else is consumed - not ordinary text, not another client's message, not a line whose sender cannot be
    /// proven local - so no text another player typed is ever changed, swallowed or executed here.
    /// </summary>
    public static bool ChatLineIsOurs(bool commandLine, bool senderIsProvablyLocal)
        => commandLine && senderIsProvablyLocal;

    /// <summary>
    /// Whether a door of the level is still a barrier, i.e. still worth a mark. Only the closed family counts: an unlocked,
    /// opening, open or destroyed door is a door the player can walk through, and marking it would put an icon on something
    /// that is not a target any more. The state is read from the game's own door sync, and an unreadable one is mapped to
    /// <see cref="SessionMarkDoorState.Unknown"/> by the caller, which is <em>not</em> a barrier - the mark is then dropped
    /// instead of being kept on a door nobody could confirm.
    /// </summary>
    public static bool DoorBlocks(SessionMarkDoorState state)
        => state == SessionMarkDoorState.Closed
            || state == SessionMarkDoorState.ClosedLocked
            || state == SessionMarkDoorState.ClosedBroken
            || state == SessionMarkDoorState.Glued;

    /// <summary>
    /// Whether an explicit session command is what has to draw a door right now. The added door markers have no discovery
    /// of their own and no game callback that could light them, so the session mark is the <em>only</em> source: a door the
    /// scan lit is drawn while it still blocks (<see cref="DoorBlocks"/>), and the moment the command's mark is cleared -
    /// <c>-R</c>, a new run, a rejoin - the same state change hides it again. A door this machine cannot read never draws.
    /// </summary>
    public static bool SessionDoorShows(bool sessionHighlighted, SessionMarkDoorState state)
        => sessionHighlighted && DoorBlocks(state);

    /// <summary>
    /// Whether a facility kind this build added may be looked at for <paramref name="plan"/> at all. Those kinds - the
    /// ordinary weak door, the security door the locks marker does not cover and the container body - are only targets of an
    /// <em>explicit</em> query: <c>-A</c>, a line with no argument at all (which is <c>-A</c> in the zone it came from, see
    /// <see cref="SessionMarkPlan.All"/>), or a word the player typed (<c>NB WEAKDOOR</c>, <c>NB DOOR</c>,
    /// <c>NB CONTAINER</c>). Neither the reference's shipped word list nor its zone-only switch ever opted a new kind in by
    /// itself.
    /// </summary>
    public static bool ExplicitFacilityKind(in SessionMarkPlan plan) => plan.All || plan.ItemFilters.Length > 0;
}

/// <summary>
/// What a door of this level looks like to a session scan, reduced to the states that matter. The mapping from the game's
/// own <c>eDoorStatus</c> happens in the marker (it is the only place that may touch the game type); everything that
/// <em>decides</em> is here, where it can be asserted without a running game.
/// </summary>
public enum SessionMarkDoorState
{
    /// <summary>This machine could not read the door; never a barrier, so nothing is lit on a guess.</summary>
    Unknown = 0,

    /// <summary>Closed and free to open - still a barrier for a teammate walking behind you.</summary>
    Closed = 1,

    /// <summary>Closed and locked with a key item, a chained puzzle, a power generator or a bulkhead controller.</summary>
    ClosedLocked = 2,

    /// <summary>Closed and broken shut: it cannot be opened at all, which is still worth pointing at.</summary>
    ClosedBroken = 3,

    /// <summary>Closed and glued to the maximum; the glue can still be cleared.</summary>
    Glued = 4,

    /// <summary>Open, opening or already unlocked: the player can pass, so it is not a target.</summary>
    Open = 5,

    /// <summary>Destroyed or removed from the level.</summary>
    Gone = 6,
}

/// <summary>
/// The facility kinds this build adds as session-only targets. The value is the text both machines identify the instance by:
/// it is a constant of the marker type, so it can never drift between clients the way a live title could. It is also what an
/// explicit query names, and it is deliberately spelled so that no word of the shipped default list matches it - a plain
/// <c>NB</c> therefore stays exactly what it was.
/// </summary>
public static class SessionMarkFacilityKind
{
    /// <summary>An ordinary (non-bulkhead) door. Never the bulkhead controller: that one has its own marker and its own key.</summary>
    public const string WeakDoor = "WEAKDOOR";

    /// <summary>A security door the existing locks marker does not cover (chained puzzle, no-key lock, or no locks component).</summary>
    public const string SecurityDoor = "SECDOOR";

    /// <summary>The box body of a resource container, as one target - never one entry per item inside it.</summary>
    public const string Container = "CONTAINER";
}

/// <summary>
/// The bounded retry of a directed send. A dedicated Steam channel only becomes routable once the other side has accepted
/// the session, so a refusal says "not yet", not "never": dropping the peer for the rest of the expedition - which is what a
/// plain "remember the failure" set does, because the random value only rotates on a new run, a rollback or <c>-R</c> -
/// would silence every later command of the same run over one transient failure.
/// <para>
/// The rule here is bounded in both directions: after a refusal this peer is skipped for a growing, capped number of
/// commands and then tried again, at most <see cref="MaxAttemptsPerValue"/> times per random value, and its budget is
/// restored as soon as the peer publishes a new value of its own. Nothing is ever re-sent: a retry addresses the
/// <em>current</em> command's scan, so a peer that joins late never receives an old scan that has been superseded.
/// </para>
/// </summary>
public sealed class SessionMarkRetryTable
{
    /// <summary>Hard cap on send attempts per peer and random value. Bounded so a hostile or dead route cannot be hammered.</summary>
    public const int MaxAttemptsPerValue = HawCore.HawPeerRetryTable.MaxAttemptsPerValue;

    private readonly HawCore.HawPeerRetryTable _table = new();

    /// <summary>Peers whose last attempt was refused and whose budget is therefore in use right now.</summary>
    public int Count => _table.Count;

    /// <summary>Forgets every peer (a new random value is the next targeted attempt).</summary>
    public void Clear() => _table.Clear();

    /// <summary>Counts one command, so the backoff is measured in commands and not in wall-clock time.</summary>
    public void BeginCommand() => _table.BeginCommand();

    /// <summary>
    /// Notes the value this peer currently publishes. A peer that republished (it rotated, rejoined or rolled back) gets its
    /// budget back: its route may well be open by then, and its own new value is what the next attempt echoes.
    /// </summary>
    public void ObservePeer(ulong peerId, ulong peerNonce) => _table.ObservePeer(peerId, peerNonce);

    /// <summary>Whether this peer may be addressed by the current command.</summary>
    public bool ShouldAttempt(ulong peerId) => _table.ShouldAttempt(peerId);

    /// <summary>Records a refused attempt against the value the peer published at the time: one try is spent, the next backs off.</summary>
    public void NoteRefused(ulong peerId, ulong peerNonce) => _table.NoteRefused(peerId, peerNonce);

    /// <summary>Records an accepted datagram: the route works, so this peer is never throttled again under this value.</summary>
    public void NoteAccepted(ulong peerId) => _table.NoteAccepted(peerId);
}

/// <summary>
/// The cross-machine slot ordinal of an item inside a resource container. The game stores the container's slots itself:
/// <c>LG_ResourceContainer_Storage.m_storageSlots</c> is a serialized array, and each <c>StorageSlot</c> carries its own
/// align transform per content kind (resource pack, three commodity sizes, consumable, keycard, prop). Both the array order
/// and the kind are level/prefab data, so the same container answers the same ordinal on every machine - unlike the child
/// order of <c>GetComponentsInChildren</c>, which follows the order in which this client happened to spawn the items. The
/// pair (slot index, content kind) is packed into one small positive <c>int</c>; anything this machine cannot establish
/// stays negative and the entry is then refused instead of being guessed at.
/// </summary>
public static class SessionMarkContainerSlot
{
    /// <summary>Number of named align transforms one <c>StorageSlot</c> carries (ResourcePack … Prop).</summary>
    public const int AlignKinds = 7;

    /// <summary>Largest slot index that still fits the wire format's signed 16-bit slot field.</summary>
    public const int MaxSlotIndex = (short.MaxValue - (AlignKinds - 1)) / AlignKinds;

    /// <summary>No ordinal this machine could establish; the entry is never put on the wire.</summary>
    public const int Unresolved = -1;

    /// <summary>Packs one serialized slot and one content kind, or <see cref="Unresolved"/> when either is out of range.</summary>
    public static int Encode(int slotIndex, int alignKind)
    {
        if (slotIndex < 0 || slotIndex > MaxSlotIndex)
            return Unresolved;

        if (alignKind < 0 || alignKind >= AlignKinds)
            return Unresolved;

        return slotIndex * AlignKinds + alignKind;
    }

    /// <summary>Reads an ordinal back; false for anything that is not an ordinal this class produced.</summary>
    public static bool TryDecode(int ordinal, out int slotIndex, out int alignKind)
    {
        slotIndex = Unresolved;
        alignKind = Unresolved;
        if (ordinal < 0 || ordinal > short.MaxValue)
            return false;

        slotIndex = ordinal / AlignKinds;
        alignKind = ordinal % AlignKinds;
        return slotIndex <= MaxSlotIndex;
    }

    /// <summary>Whether <paramref name="ordinal"/> is one this class can produce (and the wire can carry).</summary>
    public static bool IsStable(int ordinal) => ordinal >= 0 && ordinal <= short.MaxValue;
}

/// <summary>
/// The instances this machine has already found it cannot host a session marker for. A command adds this mod's marker
/// to every live instance it does not have one for, and one instance type refuses that outright - an item whose
/// inventory slot this mod does not mark, an item the player excluded in the configuration. Destroying the freshly added
/// component leaves the instance exactly as it was, so the next command would try the very same thing again: one
/// <c>AddComponent</c> plus one destroy per command for the rest of the run.
/// <para>
/// The set remembers those answers for one level instead. It is keyed by the instance id Unity assigns on this machine,
/// holds no reference to any object and is cleared when a level starts, so a reused id - or a scene load - can never
/// suppress a legitimate host. A bounded capacity keeps a pathological level from growing it without limit.
/// </para>
/// </summary>
public sealed class SessionMarkUnhostable
{
    /// <summary>Hard cap; reached only by a level with more refused instances than any shipped level has objects.</summary>
    public const int MaxEntries = 4096;

    private readonly HashSet<int> _instanceIds = new();

    public int Count => _instanceIds.Count;

    public bool Contains(int instanceId) => instanceId != 0 && _instanceIds.Contains(instanceId);

    /// <summary>Remembers that this instance refused a host marker; a full set simply forgets instead of growing.</summary>
    public void Note(int instanceId)
    {
        if (instanceId == 0 || _instanceIds.Count >= MaxEntries)
            return;

        _instanceIds.Add(instanceId);
    }

    /// <summary>Forgets every instance - a new level, so a reused instance id means a different object again.</summary>
    public void Clear() => _instanceIds.Clear();
}

/// <summary>
/// The marker type names of the seven device registries the reference terminal enumerated (Netmap.cs:105-188). They are
/// spelled here, next to the facility kinds, because the mapping from a marker type to a target kind is a decision - and a
/// decision that has to be assertable without a running game. <see cref="SessionMarkParity.TryFacilityKindFor"/> reads
/// them and answers "not a target" for every other marker type, which is what keeps this mod's own extra markers (the
/// disinfection station, the HSU activator) out of the terminal family instead of counting them as terminals.
/// </summary>
public static class SessionMarkFacilityTypes
{
    public const string ComputerTerminal = "LG_ComputerTerminal_Marker";
    public const string HydrostasisUnit = "LG_HSU_Marker";
    public const string BulkheadDoorController = "LG_BulkheadDoorController_Marker";
    public const string PowerGenerator = "LG_PowerGenerator_Marker";
    public const string SecurityDoorLocks = "LG_SecurityDoor_Locks_Marker";
    public const string SecurityDoor = "LG_SecurityDoor_Marker";
    public const string WeakDoor = "LG_WeakDoor_Marker";
    public const string ResourceContainer = "LG_ResourceContainer_Storage_Marker";
}

/// <summary>
/// Cached local zone and dimension for NB-only markers. The sample cadence does not expire a mark.
/// </summary>
public sealed class SessionMarkLocalView
{
    public const float SampleSeconds = 0.2f;
    private float _sampledAt = float.NegativeInfinity;

    public int ZoneId { get; private set; } = SessionMarkVisibility.UnknownZone;
    public int Dimension { get; private set; } = -1;
    public bool Valid => ZoneId != SessionMarkVisibility.UnknownZone && Dimension >= 0;

    public bool Due(float now) => !(now >= _sampledAt) || now - _sampledAt >= SampleSeconds;

    public void Sample(float now, int zoneId, int dimension)
    {
        _sampledAt = now;
        ZoneId = zoneId;
        Dimension = dimension;
    }

    public bool Contains(int zoneId, int dimension) => Valid && zoneId == ZoneId && dimension == Dimension;

    public void Forget() => Sample(float.NegativeInfinity, SessionMarkVisibility.UnknownZone, -1);
}

