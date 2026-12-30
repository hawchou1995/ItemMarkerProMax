namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// Which observable fact of an instance was used as its cross-machine discriminator. Both ends of a session compute the
/// same kind from the same instance, and a received entry only ever matches a candidate of the <em>same</em> kind: an
/// entry that cannot be pinned to one live instance is dropped on its own, never applied to a lookalike.
/// </summary>
public enum SessionMarkIdentityKind : byte
{
    /// <summary>No stable discriminator exists; such an instance is never put on the wire.</summary>
    None = 0,

    /// <summary>The game's own replicator key of that instance (<c>Item.ReplicationWrapper.Replicator.Key</c>).</summary>
    Replicator = 1,

    /// <summary>Identity of the container plus the fixed slot ordinal of the item inside it.</summary>
    ContainerSlot = 2,

    /// <summary>Item block id plus the quantised position of a loose item that the level placed.</summary>
    PlacedBlock = 3,

    /// <summary>
    /// This machine's own key of one instance inside a container whose serialized slot it cannot prove. The value comes
    /// from a per-run instance map (<see cref="SessionMarkInstanceMap"/>), so it is meaningful on this machine only and
    /// never travels: <see cref="SessionMarkItem.IsIdentified"/> is false for it and the wire decoder refuses the value.
    /// It exists so that several instances that share one position stay several entries - and so that a checkpoint can
    /// restore the very instance the command lit instead of dropping it or lighting a lookalike.
    /// </summary>
    LocalInstance = 4,

    /// <summary>Item data block ID plus the pickup state replicator's type and key (not the spawn wrapper's key).</summary>
    PickupReplicator = 5,

}

/// <summary>
/// One session marker as data, with no reference to a game object. The composite <see cref="Id"/> is what makes two
/// instances that share a name distinguishable: the same key found four times in one container is four entries because
/// each has its own slot, and the same key on two nodes differs by the node. Nothing an entry carries has anything to
/// do with how this client enumerated a hash set, so two machines agree on the identity of every entry they exchange -
/// the one exception is <see cref="SessionMarkIdentityKind.LocalInstance"/>, which is a purely local key and is refused
/// on the wire by construction.
/// </summary>
public readonly struct SessionMarkItem
{
    public SessionMarkItem(
        int zoneNumber,
        int zoneId,
        int nodeId,
        int dimensionIndex,
        ulong keyHash,
        int slot,
        ulong instance,
        SessionMarkIdentityKind kind)
    {
        ZoneNumber = zoneNumber;
        ZoneId = zoneId;
        NodeId = nodeId;
        DimensionIndex = dimensionIndex;
        KeyHash = keyHash;
        Slot = slot;
        Instance = instance;
        Kind = kind;
        Id = SessionMarkKeys.Combine(zoneId, nodeId, dimensionIndex, keyHash, slot, (ulong)kind, instance);
    }

    /// <summary>Display number of the zone the item lives in; informational, the packet's match uses <see cref="ZoneId"/>.</summary>
    public int ZoneNumber { get; }

    public int ZoneId { get; }

    /// <summary>Course-graph node id (<c>AIG_CourseNode.NodeID</c>), shared by every machine of the same level.</summary>
    public int NodeId { get; }

    public int DimensionIndex { get; }

    /// <summary>
    /// Stable hash of the instance's identifying text: the terminal item key when the item has one, otherwise its public
    /// name / archetype / block name. Zero is impossible for a shipped entry, so a zero here is a corruption and is
    /// refused entry by entry instead of taking the whole packet down.
    /// </summary>
    public ulong KeyHash { get; }

    /// <summary>
    /// Slot ordinal inside the container the item sits in, or -1 for a loose item. For a
    /// <see cref="SessionMarkIdentityKind.LocalInstance"/> entry it is this machine's own ordinal inside that container,
    /// which is what keeps several instances that share one position several entries.
    /// </summary>
    public int Slot { get; }

    /// <summary>Kind-specific discriminator (see <see cref="Kind"/>); 0 when there is none.</summary>
    public ulong Instance { get; }

    public SessionMarkIdentityKind Kind { get; }

    /// <summary>Stable identity of this entry. It is a native handle only for a local-only entry, which never travels.</summary>
    public ulong Id { get; }

    public bool InContainer => Slot >= 0;

    /// <summary>
    /// Whether this entry carries enough to be matched on another machine at all. A local-only instance
    /// (<see cref="SessionMarkIdentityKind.LocalInstance"/>) never does: its discriminator comes from this machine's own
    /// instance map, so another machine could only match it by luck.
    /// </summary>
    public bool IsIdentified => Kind != SessionMarkIdentityKind.None
        && Kind != SessionMarkIdentityKind.LocalInstance
        && Instance != 0UL
        && KeyHash != 0UL;
}

/// <summary>Stable hashing of the identity fields. FNV-1a, chosen because it is order-independent of culture and stable.</summary>
public static class SessionMarkKeys
{
    private const ulong Offset = 14695981039346656037UL;
    private const ulong Prime = 1099511628211UL;

    /// <summary>Case-insensitive hash of an identifying text; empty input hashes to 0, which no shipped entry carries.</summary>
    public static ulong Hash(string key)
    {
        if (string.IsNullOrEmpty(key))
            return 0UL;

        ulong hash = Offset;
        for (int index = 0; index < key.Length; index++)
        {
            char character = char.ToUpperInvariant(key[index]);
            hash ^= character;
            hash *= Prime;
        }

        return hash;
    }

    /// <summary>Hash of a text that is known not to be empty, or 0 when every candidate was empty.</summary>
    public static ulong HashFirst(string first, string second, string third)
    {
        ulong hash = Hash(first);
        if (hash != 0UL)
            return hash;

        hash = Hash(second);
        return hash != 0UL ? hash : Hash(third);
    }

    public static ulong Combine(int zoneId, int nodeId, int dimensionIndex, ulong keyHash, int slot, ulong kind, ulong instance)
    {
        ulong hash = Offset;
        hash = Mix(hash, unchecked((uint)zoneId));
        hash = Mix(hash, unchecked((uint)nodeId));
        hash = Mix(hash, unchecked((uint)dimensionIndex));
        hash = Mix(hash, keyHash);
        hash = Mix(hash, unchecked((uint)(slot + 1)));
        hash = Mix(hash, kind);
        hash = Mix(hash, instance);
        return hash;
    }

    /// <summary>
    /// Quantises one world coordinate to a tenth of a unit and returns it as a signed 32-bit cell. Level-placed items sit
    /// at the same coordinates on every machine of the session, so this is a stable number there - and the caller only
    /// ever uses it for an item the level placed, never for one a player dropped.
    /// </summary>
    public static int Quantise(float value)
    {
        if (float.IsNaN(value) || float.IsInfinity(value))
            return 0;

        double scaled = Math.Round(value * 10.0, MidpointRounding.AwayFromZero);
        if (scaled > int.MaxValue)
            return int.MaxValue;
        if (scaled < int.MinValue)
            return int.MinValue;

        return (int)scaled;
    }

    /// <summary>Discriminator of a level-placed item from its quantised position.</summary>
    public static ulong CombinePosition(float x, float y, float z)
    {
        ulong hash = Offset;
        hash = Mix(hash, unchecked((uint)Quantise(x)));
        hash = Mix(hash, unchecked((uint)Quantise(y)));
        hash = Mix(hash, unchecked((uint)Quantise(z)));
        return hash;
    }

    /// <summary>
    /// Key of one pair of machine-local handles (<c>IntPtr</c> values). Only the per-run instance map uses it: a handle
    /// says nothing to another machine, which is exactly why the entry it produces never travels.
    /// </summary>
    public static ulong CombineHandles(ulong first, ulong second)
    {
        ulong hash = Offset;
        hash = Mix(hash, first);
        hash = Mix(hash, second);
        return hash;
    }

    private static ulong Mix(ulong hash, ulong value)
    {
        for (int shift = 0; shift < 64; shift += 8)
        {
            hash ^= (byte)(value >> shift);
            hash *= Prime;
        }

        return hash;
    }
}

/// <summary>
/// The identity of one live instance, decided once for the scan, for the received entry and for the checkpoint entry -
/// so "the same instance" can never mean three different things.
/// <para>
/// The order is the safety order: what both machines can compute themselves first (the container's serialized slot, the
/// game's replicated instance key, the level-placed position), and only then this machine's own key
/// (<see cref="SessionMarkIdentityKind.LocalInstance"/>), which keeps several instances that share one position apart
/// locally but is never shared. Nothing is guessed: a container item whose slot cannot be proven and which the instance
/// map has not answered for either stays <see cref="SessionMarkIdentityKind.None"/> - shown locally, never travelled and
/// never matched to a lookalike.
/// </para>
/// </summary>
public static class SessionMarkInstanceIdentity
{
    public static bool TryPickupReplicator(uint itemDataId, int replicatorType, ushort replicatorKey, out ulong keyHash, out ulong instance)
    {
        // SNet_ReplicatorType: 0 is Unspecified; 1–3 are Manager, SelfManaged and Dynamic.
        keyHash = 0UL;
        instance = 0UL;
        if (itemDataId == 0 || replicatorType is < 1 or > 3 || replicatorKey is 0 or ushort.MaxValue)
            return false;

        keyHash = itemDataId;
        instance = ((ulong)replicatorType << 16) | replicatorKey;
        return true;
    }

    /// <summary>
    /// The identity of one instance from the facts this machine could read. <paramref name="containerSlot"/> is the
    /// packed serialized slot of a container item (-1 when unresolved), <paramref name="containerIdentity"/> the
    /// container's own position identity, <paramref name="replicatorKey"/> the game's replicated instance key,
    /// <paramref name="position"/> the quantised position of a loose item and <paramref name="localOrdinal"/> this
    /// machine's own ordinal of the instance inside that container (-1 when the map has none).
    /// </summary>
    public static SessionMarkIdentityKind Decide(
        bool containerItem,
        int containerSlot,
        ulong containerIdentity,
        ulong replicatorKey,
        ulong position,
        int localOrdinal,
        out int slot,
        out ulong instance)
    {
        slot = -1;
        instance = 0UL;

        if (containerItem)
        {
            // Both machines can prove this pair: the container's position and the level's own slot inside it.
            if (containerSlot >= 0 && containerIdentity != 0UL)
            {
                slot = containerSlot;
                instance = containerIdentity;
                return SessionMarkIdentityKind.ContainerSlot;
            }

            if (replicatorKey != 0UL)
            {
                instance = replicatorKey;
                return SessionMarkIdentityKind.Replicator;
            }

            // A container item is never identified by its position alone: four copies inside one box can sit at the same
            // spot, and a position would merge them. Its own ordinal in this machine's instance map keeps them apart.
            if (localOrdinal >= 0 && (containerIdentity != 0UL || position != 0UL))
            {
                slot = localOrdinal;
                instance = containerIdentity != 0UL ? containerIdentity : position;
                return SessionMarkIdentityKind.LocalInstance;
            }

            return SessionMarkIdentityKind.None;
        }

        if (replicatorKey != 0UL)
        {
            instance = replicatorKey;
            return SessionMarkIdentityKind.Replicator;
        }

        if (position != 0UL)
        {
            instance = position;
            return SessionMarkIdentityKind.PlacedBlock;
        }

        return SessionMarkIdentityKind.None;
    }
}

/// <summary>
/// This machine's own ordinal for every instance it has seen inside one container, kept for one expedition. It exists
/// for exactly one reason: a container item the level's serialized slots cannot place still has to stay one entry of its
/// own, so four copies inside one box are four marks - not one, and not four entries invented from an enumeration order
/// that another client would answer differently.
/// <para>
/// The keys are native handles, so they are meaningful here only; the entries built from them never travel
/// (<see cref="SessionMarkItem.IsIdentified"/> is false) and a checkpoint restores them through the same map. Nothing
/// keeps a game object alive and nothing is remembered across a run: the map is a bounded dictionary of integers, and the
/// caller clears it when the expedition starts.
/// </para>
/// </summary>
public sealed class SessionMarkInstanceMap
{
    /// <summary>Hard cap, so a level this machine keeps re-discovering can never grow the map without bound.</summary>
    public const int MaxEntries = 8192;

    private readonly Dictionary<ulong, int> _ordinals = new();
    private readonly Dictionary<ulong, int> _next = new();

    public int Count => _ordinals.Count;

    /// <summary>
    /// This machine's ordinal of one instance inside one container, assigned on first sight and stable afterwards, or -1
    /// when the instance has no handle or the map is full.
    /// </summary>
    public int OrdinalFor(ulong containerHandle, ulong instanceHandle)
    {
        if (instanceHandle == 0UL)
            return -1;

        ulong key = SessionMarkKeys.CombineHandles(containerHandle, instanceHandle);
        if (_ordinals.TryGetValue(key, out int ordinal))
            return ordinal;

        if (_ordinals.Count >= MaxEntries)
            return -1;

        _next.TryGetValue(containerHandle, out int next);
        _next[containerHandle] = next + 1;
        _ordinals[key] = next;
        return next;
    }

    public void Clear()
    {
        _ordinals.Clear();
        _next.Clear();
    }
}

/// <summary>
/// One live candidate, reduced to the facts "is this the entry that was scanned?" needs. The scanner fills it from the
/// live marker; <see cref="SessionMarkMatch.Accepts"/> is the single rule that compares it with a stored entry, so a
/// received packet and a checkpoint entry are matched exactly the way the scan identified them.
/// </summary>
public readonly struct SessionMarkMatchFacts
{
    public SessionMarkMatchFacts(
        bool eligible,
        bool nodeKnown,
        int nodeId,
        bool zoneKnown,
        int zoneId,
        int dimensionIndex,
        ulong keyHash,
        SessionMarkIdentityKind kind,
        int slot,
        ulong instance,
        bool zoneProven)
    {
        Eligible = eligible;
        NodeKnown = nodeKnown;
        NodeId = nodeId;
        ZoneKnown = zoneKnown;
        ZoneId = zoneId;
        DimensionIndex = dimensionIndex;
        KeyHash = keyHash;
        Kind = kind;
        Slot = slot;
        Instance = instance;
        ZoneProven = zoneProven;
    }

    /// <summary>Still placed in the level: a picked-up or otherwise gone instance is not a candidate at all.</summary>
    public bool Eligible { get; }

    /// <summary>This machine could read a course node for the instance.</summary>
    public bool NodeKnown { get; }

    public int NodeId { get; }

    /// <summary>That course node carries a zone this machine could read.</summary>
    public bool ZoneKnown { get; }

    public int ZoneId { get; }

    /// <summary>Dimension of that node, or -1 when there is no node to read it from.</summary>
    public int DimensionIndex { get; }

    public ulong KeyHash { get; }

    public SessionMarkIdentityKind Kind { get; }

    public int Slot { get; }

    public ulong Instance { get; }

    /// <summary>
    /// The instance's own <c>FloorItemLocation</c> text still names the zone of the entry. This is the same proof the
    /// scan used to accept an instance without a node, so a checkpoint can accept it by the same rule.
    /// </summary>
    public bool ZoneProven { get; }
}

/// <summary>
/// Whether one stored entry is this live candidate. Everything the entry says about the instance has to agree, and a
/// candidate that cannot be pinned down is refused rather than matched to a lookalike: a wrong mark is worse than a
/// missing one, and the caller keeps the damage inside that single entry.
/// </summary>
public static class SessionMarkMatch
{
    public static bool Accepts(in SessionMarkItem data, in SessionMarkMatchFacts candidate)
    {
        if (data.Id == 0UL || candidate.KeyHash == 0UL)
            return false;

        // A picked-up item, or an instance the game reports as no longer placed, is not that entry any more.
        if (!candidate.Eligible)
            return false;

        if (candidate.KeyHash != data.KeyHash)
            return false;

        if (candidate.Kind != data.Kind || candidate.Slot != data.Slot || candidate.Instance != data.Instance)
            return false;

        // An entry with nothing to tell two lookalikes apart is never resolved - not even locally.
        if (candidate.Kind == SessionMarkIdentityKind.None && candidate.Instance == 0UL)
            return false;

        if (data.NodeId != 0)
        {
            // The entry carries a node: the instance has to carry the same one, in the same zone and dimension.
            if (!candidate.NodeKnown || candidate.NodeId != data.NodeId)
                return false;

            if (!candidate.ZoneKnown || candidate.ZoneId != data.ZoneId)
                return false;

            return candidate.DimensionIndex == data.DimensionIndex;
        }

        // The entry carried no node, so the scan accepted it on its own floor text. That proof has to hold again now, and
        // an instance that gained a node in between is a different placement, not this entry.
        return !candidate.NodeKnown && candidate.ZoneProven;
    }

    /// <summary>The resolver's one rule about ambiguity: exactly one candidate, or nothing at all.</summary>
    public static bool ExactlyOne(int candidates) => candidates == 1;
}

/// <summary>
/// This expedition's session markers. Rules that live here and nowhere else:
/// <list type="bullet">
/// <item>append-only: re-running a scan of the same area adds nothing twice (the composite id is the key);</item>
/// <item>separate from normal discovery: clearing removes only these entries, so a marker the player found normally stays;</item>
/// <item>one expedition: starting a new one replaces the whole set, the run token and every captured checkpoint, so a
/// packet or a checkpoint of the previous run can never light anything up again;</item>
/// <item>checkpoints follow the store-time snapshot: a capture is only ever restored into the run it was taken in, and
/// <c>-R</c> (which is what <see cref="Clear"/> does) never touches a captured snapshot.</item>
/// </list>
/// </summary>
public sealed class SessionMarkStore
{
    private readonly Dictionary<ulong, SessionMarkItem> _items = new();
    private readonly Dictionary<int, SessionMarkItem[]> _buffers = new();
    private readonly HashSet<ulong> _received = new();
    private readonly Dictionary<int, HashSet<ulong>> _receivedAtCapture = new();

    /// <summary>Identity of the run these markers belong to; 0 means "no session yet".</summary>
    public ulong SessionToken { get; private set; }

    public int Count => _items.Count;

    /// <summary>How many checkpoints this run has captured; used to prove a rollback finds its snapshot.</summary>
    public int CapturedCount => _buffers.Count;

    /// <summary>Adds one marker. False means it was already there, so a repeated scan cannot duplicate it.</summary>
    public bool Add(in SessionMarkItem item)
    {
        if (item.Id == 0UL)
            return false;

        _received.Remove(item.Id); // A subsequent local scan owns the mark, even if it was already lit.
        if (_items.ContainsKey(item.Id))
            return false;

        _items.Add(item.Id, item);
        return true;
    }

    /// <summary>
    /// Adds a marker that arrived from a teammate. Refused when the packet belongs to another run; otherwise identical to
    /// a local add, which is what makes a duplicated or reordered packet harmless.
    /// </summary>
    public bool AddRemote(ulong sessionToken, in SessionMarkItem item)
    {
        if (sessionToken == 0UL || sessionToken != SessionToken)
            return false;

        return AddReceived(item);
    }

    internal bool AddReceived(in SessionMarkItem item)
    {
        if (item.Id == 0 || !_items.TryAdd(item.Id, item)) return false;
        _received.Add(item.Id);
        return true;
    }

    public bool Remove(ulong id)
    {
        _received.Remove(id);
        return _items.Remove(id);
    }

    internal bool IsReceived(ulong id) => id != 0 && _received.Contains(id);

    internal bool ReceivedAtCapture(int buffer, ulong id)
        => _receivedAtCapture.TryGetValue(buffer, out var ids) && ids.Contains(id);

    public SessionMarkItem[] RemoveReceived()
    {
        foreach (var pair in _receivedAtCapture)
            _buffers[pair.Key] = _buffers[pair.Key].Where(item => !pair.Value.Contains(item.Id)).ToArray();
        _receivedAtCapture.Clear();
        var removed = new List<SessionMarkItem>(_received.Count);
        foreach (var id in _received)
            if (_items.Remove(id, out var item)) removed.Add(item);
        _received.Clear();
        return removed.ToArray();
    }

    /// <summary>
    /// Clears every session marker of this expedition and answers how many were removed. This is what <c>-R</c> does and
    /// it is deliberately limited to the current markers: a checkpoint captured earlier keeps what it captured, because
    /// the game's own rollback restores the state that existed when the checkpoint was stored.
    /// </summary>
    public int Clear()
    {
        int removed = _items.Count;
        _items.Clear();
        _received.Clear();
        return removed;
    }

    /// <summary>Starts a new run: every mark and every captured checkpoint of the previous one is dropped.</summary>
    public void BeginSession(ulong sessionToken)
    {
        SessionToken = sessionToken;
        Clear();
        _buffers.Clear();
        _receivedAtCapture.Clear();
    }

    /// <summary>Captures the entries that are still valid now, for the game's own state capture (checkpoint).</summary>
    public void Capture(int buffer, Func<SessionMarkItem, bool> stillValid)
    {
        var kept = new List<SessionMarkItem>(_items.Count);
        foreach (SessionMarkItem item in _items.Values)
        {
            if (stillValid == null || stillValid(item))
                kept.Add(item);
        }

        _buffers[buffer] = kept.ToArray();
        _receivedAtCapture[buffer] = new HashSet<ulong>(_received);
    }

    /// <summary>
    /// Entries captured with <paramref name="buffer"/>, or null when this run captured nothing for that buffer. Null is a
    /// distinct answer from an empty array: it means "the rollback has no snapshot of ours", and the caller then clears
    /// the current marks instead of leaving marks behind from a state the game just rewound.
    /// </summary>
    public SessionMarkItem[] Recall(int buffer)
        => _buffers.TryGetValue(buffer, out SessionMarkItem[] items) ? items : null;

    public bool HasCapture(int buffer) => _buffers.ContainsKey(buffer);

    /// <summary>Snapshot for the outbound packet; ordered so two runs of the same scan produce the same bytes.</summary>
    public SessionMarkItem[] Snapshot()
    {
        var copy = new List<SessionMarkItem>(_items.Count);
        foreach (KeyValuePair<ulong, SessionMarkItem> pair in _items)
            copy.Add(pair.Value);

        copy.Sort(static (left, right) => left.Id.CompareTo(right.Id));
        return copy.ToArray();
    }

    public bool Contains(ulong id) => _items.ContainsKey(id);
}
