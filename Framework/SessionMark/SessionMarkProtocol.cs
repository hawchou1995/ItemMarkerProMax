using System.Security.Cryptography;
using HawCore;

namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// One peer of the current session, as the dispatching side sees it: its stable id, whether the game lists it in this
/// session, and the capability text that peer published about itself (null when it published nothing).
/// </summary>
public readonly struct SessionMarkPeer
{
    public SessionMarkPeer(ulong id, bool inSession, string capability)
    {
        Id = id;
        InSession = inSession;
        Capability = capability;
    }

    public ulong Id { get; }

    public bool InSession { get; }

    public string Capability { get; }
}

/// <summary>
/// What a machine publishes about itself so its teammates know it can both read and write this mod's session marks. The
/// value names this mod's own namespace and version, the publishing machine's id and the random value this machine wants
/// echoed back by anyone that sends it a mark. A peer that does not publish this exact namespace is never addressed, so a
/// machine without this mod sees no packet and no probe at all.
/// </summary>
public static class SessionMarkCapability
{
    /// <summary>Independent namespace of this mod's session marks; nothing else in the scene uses this string.</summary>
    public const string Namespace = "imnb1";

    /// <summary>The exact shape a peer has to publish: <c>imnb1:&lt;sender&gt;:&lt;nonce&gt;</c>, both in lower-case hex.</summary>
    public static string Format(ulong sender, ulong nonce) => HawCapability.Format(Namespace, sender, nonce);

    /// <summary>
    /// Reads a published capability. The id inside the value has to be the member that published it, so one member cannot
    /// stand in for another by copying its text; a malformed or foreign value is simply "no capability".
    /// </summary>
    public static bool TryParse(string text, ulong expectedSender, out ulong sender, out ulong nonce)
        => HawCapability.TryParse(Namespace, text, expectedSender, out sender, out nonce);
}

/// <summary>
/// The one gate every received mark passes before it can touch a marker of this machine:
/// <list type="bullet">
/// <item>the packet has to echo the random value <em>this</em> machine published at the moment the sender ran its command -
/// a fresh value per expedition, per checkpoint rollback and per rejoin, never a constant and never the session id;</item>
/// <item>a sender's sequence has to move forward, so a duplicated or reordered packet adds nothing;</item>
/// <item>rotating the value drops every sequence table with it, which is what makes a packet sent before a reset unable to
/// arrive after it.</item>
/// </list>
/// </summary>
public sealed class SessionMarkWireGate
{
    private readonly HawPeerWireGate _gate = new();

    /// <summary>The value this machine currently expects to be echoed; 0 means "not publishable yet, accept nothing".</summary>
    public ulong LocalNonce => _gate.LocalNonce;

    public int TrackedSenders => _gate.TrackedSenders;

    /// <summary>Takes a fresh random value and forgets every sequence seen under the previous one.</summary>
    public ulong Rotate() => _gate.Rotate();

    /// <summary>Rotates to an explicit value (used by the regression suite and to restore a known-good value).</summary>
    public void Rotate(ulong nonce) => _gate.Rotate(nonce);

    /// <summary>True when a datagram of this (sender, nonce, sequence) may still be read. Records nothing.</summary>
    public bool Allows(ulong sender, ulong nonce, uint sequence, ulong localId) => _gate.Allows(sender, nonce, sequence, localId);

    /// <summary>Records that this sender's scan was applied, so a duplicate or an older one is refused from now on.</summary>
    public void Commit(ulong sender, uint sequence) => _gate.Commit(sender, sequence);
}


/// <summary>One complete scan a teammate sent: every chunk of one sequence, assembled, still unvalidated per entry.</summary>
public sealed class SessionMarkBatch
{
    public SessionMarkBatch(ulong sender, uint sequence, int entryCount)
    {
        Sender = sender;
        Sequence = sequence;
        Items = new List<SessionMarkItem>(entryCount);
    }

    public ulong Sender { get; }

    public uint Sequence { get; }

    public List<SessionMarkItem> Items { get; }
}

/// <summary>The one transport operation the dispatch needs. Implemented by the Steam link and by the test double.</summary>
public interface ISessionMarkLink : IHawPeerLink
{
}

/// <summary>The outcome of one share, in the numbers the diagnostics may report.</summary>
public readonly struct SessionMarkShareResult
{
    public SessionMarkShareResult(int peersConsidered, int peersAddressed, int datagramsSent, bool truncated)
    {
        PeersConsidered = peersConsidered;
        PeersAddressed = peersAddressed;
        DatagramsSent = datagramsSent;
        Truncated = truncated;
    }

    /// <summary>Peers the game lists in this session, before the capability test.</summary>
    public int PeersConsidered { get; }

    /// <summary>Peers that published this mod's capability and were therefore addressed.</summary>
    public int PeersAddressed { get; }

    /// <summary>
    /// Datagrams the transport actually accepted. Zero when every peer is unmodded - which is the property the "no probe
    /// to an unmodded peer" rule is checked against.
    /// </summary>
    public int DatagramsSent { get; }

    /// <summary>True when an implausibly large scan had to be cut; never silently.</summary>
    public bool Truncated { get; }
}

/// <summary>
/// The whole exchange, free of any game or Steam type so it can be driven by the regression suite with a recording link:
/// it picks the recipients from the published capabilities, chunks a scan that does not fit one datagram, echoes the
/// recipient's own random value, numbers its packets, drops everything that fails the gate and assembles multi-chunk scans
/// again. Nothing here writes to a marker; the caller applies the assembled batches on the main thread.
/// </summary>
public sealed class SessionMarkDispatch
{
    private const int MaxInFlightBatches = 8;

    private readonly SessionMarkWireGate _gate = new();
    private readonly Dictionary<(ulong Sender, ulong Nonce, uint Sequence), SessionMarkBatch[]> _pending = new();
    private readonly List<(ulong Sender, ulong Nonce, uint Sequence)> _pendingOrder = new();

    // The bounded retry of a directed send: a dedicated channel only becomes routable once the other side routes it, so a
    // refusal means "not yet". The peer is skipped for a growing, capped number of commands and then tried again, at most a
    // fixed number of times per random value, and its budget is restored when it publishes a new value of its own. Nothing is
    // ever re-sent: a retry always addresses the current command's scan, so a machine that joins late never receives an older
    // scan that a newer one has already superseded. A machine without this mod is never in here: it never publishes the
    // capability and is therefore never addressed.
    private readonly SessionMarkRetryTable _retry = new();
    private readonly struct Recipient
    {
        internal Recipient(ulong peerId, ulong nonce)
        {
            PeerId = peerId;
            Nonce = nonce;
        }

        internal ulong PeerId { get; }

        internal ulong Nonce { get; }
    }

    // Reused per share so a lobby with no installed receiver allocates nothing for the item filter or the packet.
    private readonly List<Recipient> _recipients = new(4);
    private uint _sequence;

    /// <summary>Id of this machine as the transport sees it; 0 until the transport resolved it.</summary>
    public ulong LocalId { get; set; }

    public ulong LocalNonce => _gate.LocalNonce;

    public int PendingBatches => _pending.Count;

    /// <summary>Peers whose last send was refused and whose retry budget is therefore in use (see <see cref="SessionMarkRetryTable"/>).</summary>
    public int ThrottledPeers => _retry.Count;

    /// <summary>
    /// Takes a fresh random value; every packet sent before this call is refused from now on. The retry budgets are dropped
    /// here as well, so the new value is one fresh targeted attempt per installed peer.
    /// </summary>
    public ulong Rotate()
    {
        ulong nonce = _gate.Rotate();
        _retry.Clear();
        return nonce;
    }

    public void Rotate(ulong nonce)
    {
        _gate.Rotate(nonce);
        _retry.Clear();
    }

    /// <summary>
    /// Sends <paramref name="items"/> to every peer that is in this session and published this mod's capability, nothing
    /// to anybody else. Each addressed peer gets the scan chunked so every entry arrives; the sequence rises once per
    /// share so a receiver can drop a duplicate or a reordered copy.
    /// </summary>
    public SessionMarkShareResult Share(IReadOnlyList<SessionMarkItem> items, IReadOnlyList<SessionMarkPeer> peers, ISessionMarkLink link)
    {
        if (link == null)
            return new SessionMarkShareResult(0, 0, 0, false);

        int considered = peers?.Count ?? 0;
        if (items == null || items.Count == 0 || peers == null || peers.Count == 0)
            return new SessionMarkShareResult(considered, 0, 0, false);

        // The recipients are picked first, with the same published-capability rule the send loop always used. A lobby
        // with no installed receiver then needs no item filter, no chunk buffer and no serialization at all: nothing
        // can travel, so the scan's entries are never copied or encoded.
        _retry.BeginCommand();
        _recipients.Clear();
        for (int index = 0; index < peers.Count; index++)
        {
            SessionMarkPeer peer = peers[index];
            if (!peer.InSession || peer.Id == 0UL || peer.Id == LocalId)
                continue;

            if (!SessionMarkCapability.TryParse(peer.Capability, peer.Id, out _, out ulong peerNonce))
                continue;

            // The peer's own value as it stands right now: a republished one (it rotated, rejoined or rolled back) gives the
            // peer its retry budget back, because its route may well be open by then.
            _retry.ObservePeer(peer.Id, peerNonce);

            // A refused route is throttled, not dropped: a dedicated channel does not open by itself, but "not yet" must not
            // turn into "never for the rest of this run" over one transient failure. The peer is skipped for a bounded number
            // of commands and then tried again with the current scan - never with an older one, so a machine that joins late
            // is not handed a superseded scan. A machine without this mod never even gets here - it does not publish the
            // capability - and no other mod's channel is touched either.
            if (!_retry.ShouldAttempt(peer.Id))
                continue;

            _recipients.Add(new Recipient(peer.Id, peerNonce));
        }

        if (_recipients.Count == 0)
            return new SessionMarkShareResult(considered, 0, 0, false);

        // Only entries that carry a real cross-machine identity ever travel; the rest stay a local mark and are reported
        // by the scanner, never silently turned into a wrong entry for somebody else.
        var identified = new List<SessionMarkItem>(items.Count);
        for (int index = 0; index < items.Count; index++)
        {
            if (items[index].IsIdentified)
                identified.Add(items[index]);
        }

        if (identified.Count == 0)
            return new SessionMarkShareResult(considered, 0, 0, false);

        _sequence++;
        var chunks = new List<byte[]>(4);
        bool truncated = !SessionMarkWire.TryEncodeChunks(LocalId, 0UL, _sequence, identified, chunks);

        int addressed = 0;
        int sent = 0;
        for (int index = 0; index < _recipients.Count; index++)
        {
            Recipient recipient = _recipients[index];
            addressed++;
            int accepted = 0;
            for (int chunk = 0; chunk < chunks.Count; chunk++)
            {
                // The recipient's value is written per peer, so every addressed machine is asked with its own value.
                byte[] payload = SessionMarkWire.WithRecipientNonce(chunks[chunk], recipient.Nonce);
                if (!link.Send(recipient.PeerId, payload))
                    continue;

                sent++;
                accepted++;
            }

            // Nothing arrived for this peer: it spends one attempt and backs off instead of being abandoned.
            if (accepted == 0)
                _retry.NoteRefused(recipient.PeerId, recipient.Nonce);
            else
                _retry.NoteAccepted(recipient.PeerId);
        }

        return new SessionMarkShareResult(considered, addressed, sent, truncated);
    }

    /// <summary>
    /// Drains up to <paramref name="maxReads"/> datagrams, keeps the ones that belong to this mod, pass the gate and are
    /// complete, and calls <paramref name="sink"/> for each complete batch. A packet that starts like this mod's but is
    /// malformed is consumed and dropped (it is ours); a packet that is not ours is dropped without being copied.
    /// </summary>
    public int Poll(ISessionMarkLink link, IReadOnlyList<SessionMarkPeer> roster, Action<SessionMarkBatch> sink, int maxReads)
    {
        if (link == null || maxReads <= 0)
            return 0;

        int completed = 0;
        for (int read = 0; read < maxReads; read++)
        {
            if (!link.TryReceive(out ulong senderId, out byte[] payload))
                break;

            if (payload == null || payload.Length == 0)
                continue;

            if (!SessionMarkWire.LooksLikeOurs(payload, payload.Length))
                continue;

            if (!SessionMarkWire.TryDecode(payload, payload.Length, out SessionMarkPacket packet))
                continue;

            // The transport's real sender and the identity the packet claims have to agree, and that machine has to still
            // be a member of this session right now. A reconnecting or kicked peer is refused here.
            if (senderId == 0UL || packet.Sender != senderId || !InRoster(roster, senderId))
                continue;

            if (!_gate.Allows(packet.Sender, packet.RecipientNonce, packet.Sequence, LocalId))
                continue;

            SessionMarkBatch batch = Assemble(packet);
            if (batch == null)
                continue;

            // The scan is only now complete, so this is the point at which its sequence becomes "already applied".
            _gate.Commit(packet.Sender, packet.Sequence);
            completed++;
            sink?.Invoke(batch);
        }

        return completed;
    }

    /// <summary>Forgets every partially received scan (rollback, new expedition, rejoin).</summary>
    public void DropPending()
    {
        _pending.Clear();
        _pendingOrder.Clear();
    }

    private static bool InRoster(IReadOnlyList<SessionMarkPeer> roster, ulong sender)
    {
        if (roster == null)
            return false;

        for (int index = 0; index < roster.Count; index++)
        {
            if (roster[index].Id == sender)
                return roster[index].InSession;
        }

        return false;
    }

    private SessionMarkBatch Assemble(SessionMarkPacket packet)
    {
        if (packet.ChunkCount <= 1)
        {
            if (packet.ChunkIndex != 0)
                return null;

            var single = new SessionMarkBatch(packet.Sender, packet.Sequence, packet.Items.Length);
            single.Items.AddRange(packet.Items);
            return single;
        }

        if (packet.ChunkCount > SessionMarkWire.MaxChunksPerShare || packet.ChunkIndex >= packet.ChunkCount)
            return null;

        var key = (packet.Sender, packet.RecipientNonce, packet.Sequence);
        if (!_pending.TryGetValue(key, out SessionMarkBatch[] slots))
        {
            if (_pending.Count >= MaxInFlightBatches)
            {
                var oldest = _pendingOrder[0];
                _pendingOrder.RemoveAt(0);
                _pending.Remove(oldest);
            }

            slots = new SessionMarkBatch[packet.ChunkCount];
            _pending[key] = slots;
            _pendingOrder.Add(key);
        }

        if (slots.Length != packet.ChunkCount)
            return null;

        if (slots[packet.ChunkIndex] != null)
            return null;

        var chunk = new SessionMarkBatch(packet.Sender, packet.Sequence, packet.Items.Length);
        chunk.Items.AddRange(packet.Items);
        slots[packet.ChunkIndex] = chunk;

        for (int index = 0; index < slots.Length; index++)
        {
            if (slots[index] == null)
                return null;
        }

        _pending.Remove(key);
        _pendingOrder.Remove(key);

        var complete = new SessionMarkBatch(packet.Sender, packet.Sequence, 0);
        for (int index = 0; index < slots.Length; index++)
            complete.Items.AddRange(slots[index].Items);

        return complete;
    }
}
