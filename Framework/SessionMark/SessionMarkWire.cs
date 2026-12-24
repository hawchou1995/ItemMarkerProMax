using System.Buffers.Binary;

namespace Hikaria.ItemMarker.Framework;

/// <summary>One decoded datagram: who sent it, which random value of ours it echoes, its sequence and one chunk of entries.</summary>
public sealed class SessionMarkPacket
{
    public SessionMarkPacket(
        ulong sender,
        ulong recipientNonce,
        uint sequence,
        int chunkIndex,
        int chunkCount,
        SessionMarkItem[] items)
    {
        Sender = sender;
        RecipientNonce = recipientNonce;
        Sequence = sequence;
        ChunkIndex = chunkIndex;
        ChunkCount = chunkCount;
        Items = items;
    }

    /// <summary>The sending machine's stable id, repeated inside the packet so the transport sender can be cross-checked.</summary>
    public ulong Sender { get; }

    /// <summary>The random value the sender read from <em>this</em> machine; a machine refuses any other value.</summary>
    public ulong RecipientNonce { get; }

    public uint Sequence { get; }

    public int ChunkIndex { get; }

    public int ChunkCount { get; }

    public SessionMarkItem[] Items { get; }
}

/// <summary>
/// The wire format of a shared scan. Fixed-size little-endian entries behind a magic, a version and a declared length, so
/// a datagram that is not this mod's is recognised from its first bytes and handed back untouched, and one that is this
/// mod's but malformed is dropped instead of being read past its own length. A scan that does not fit one datagram is
/// split into chunks that all travel - nothing is ever silently cut. No item name, no title, no chat text and no key text
/// travels: a receiver matches its own instances by node, dimension, key hash and the instance discriminator.
/// </summary>
public static class SessionMarkWire
{
    public const byte Version = 3;
    public const int MaxEntriesPerPacket = 96;
    public const int MaxChunksPerShare = 64;

    private const int MagicLength = 6;
    private const int HeaderLength = MagicLength + 1 + 1 + 8 + 8 + 4 + 2 + 2 + 2 + 2;
    private const int EntryLength = 32;
    private const int NonceOffset = MagicLength + 2 + 8;
    private const int KindScan = 1;

    /// <summary>Largest datagram this format can produce, used to size the transport's receive buffer.</summary>
    public static int MaxPacketLength => HeaderLength + (EntryLength * MaxEntriesPerPacket);

    // Six bytes no other datagram in this session starts with.
    private static readonly byte[] Magic = { (byte)'I', (byte)'M', (byte)'P', (byte)'S', (byte)'M', (byte)'B' };

    public static int MagicLengthValue => MagicLength;

    /// <summary>Bytes one datagram of <paramref name="count"/> entries occupies.</summary>
    public static int LengthFor(int count) => HeaderLength + (EntryLength * count);

    /// <summary>
    /// True when the first bytes are this mod's magic. The caller uses it to decide whether a datagram it cannot read is
    /// one of ours (then it is dropped rather than handed to anybody else), and it allocates nothing.
    /// </summary>
    public static bool LooksLikeOurs(byte[] buffer, int length)
    {
        if (buffer == null || length < MagicLength || length > buffer.Length)
            return false;

        for (int index = 0; index < MagicLength; index++)
        {
            if (buffer[index] != Magic[index])
                return false;
        }

        return true;
    }

    /// <summary>
    /// Encode a share as as many datagrams as it needs. Returns false only when the scan exceeds the whole format's bounded
    /// capacity, in which case the caller reports it instead of pretending everything travelled.
    /// </summary>
    public static bool TryEncodeChunks(
        ulong sender,
        ulong recipientNonce,
        uint sequence,
        IReadOnlyList<SessionMarkItem> items,
        List<byte[]> sink)
    {
        if (sink == null)
            return false;

        sink.Clear();
        int total = items?.Count ?? 0;
        if (total == 0)
            return true;

        int chunkCount = (total + MaxEntriesPerPacket - 1) / MaxEntriesPerPacket;
        if (chunkCount > MaxChunksPerShare)
            return false;

        for (int chunk = 0; chunk < chunkCount; chunk++)
        {
            int offset = chunk * MaxEntriesPerPacket;
            int count = Math.Min(MaxEntriesPerPacket, total - offset);
            sink.Add(EncodeChunk(sender, recipientNonce, sequence, chunk, chunkCount, items, offset, count));
        }

        return true;
    }

    /// <summary>Convenience for the one-chunk case and for a single chunk when the caller already sliced the entries.</summary>
    public static byte[] Encode(ulong sender, ulong recipientNonce, uint sequence, IReadOnlyList<SessionMarkItem> items)
    {
        int total = items?.Count ?? 0;
        int count = Math.Min(total, MaxEntriesPerPacket);
        return EncodeChunk(sender, recipientNonce, sequence, 0, 1, items, 0, count);
    }

    /// <summary>
    /// Writes the recipient's value into an already encoded datagram. Every addressed machine is asked with its own value,
    /// so one encoded share is patched per peer instead of being re-encoded per peer.
    /// </summary>
    public static byte[] WithRecipientNonce(byte[] encoded, ulong recipientNonce)
    {
        if (encoded == null || encoded.Length < HeaderLength)
            return encoded;

        var copy = new byte[encoded.Length];
        Buffer.BlockCopy(encoded, 0, copy, 0, encoded.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(copy.AsSpan(NonceOffset), recipientNonce);
        return copy;
    }

    private static byte[] EncodeChunk(
        ulong sender,
        ulong recipientNonce,
        uint sequence,
        int chunkIndex,
        int chunkCount,
        IReadOnlyList<SessionMarkItem> items,
        int offset,
        int count)
    {
        var buffer = new byte[LengthFor(count)];
        var span = buffer.AsSpan();

        Magic.CopyTo(span);
        span[MagicLength] = Version;
        span[MagicLength + 1] = KindScan;
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(MagicLength + 2), sender);
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(MagicLength + 10), recipientNonce);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(MagicLength + 18), sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(MagicLength + 22), (ushort)chunkIndex);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(MagicLength + 24), (ushort)chunkCount);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(MagicLength + 26), (ushort)count);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(MagicLength + 28), 0);

        int cursor = HeaderLength;
        for (int index = 0; index < count; index++)
        {
            SessionMarkItem item = items[offset + index];
            span[cursor] = (byte)item.Kind;
            span[cursor + 1] = 0;
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(cursor + 2), (short)item.ZoneNumber);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(cursor + 4), item.ZoneId);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(cursor + 8), item.NodeId);
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(cursor + 12), (short)item.DimensionIndex);
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(cursor + 14), (short)item.Slot);
            BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(cursor + 16), item.KeyHash);
            BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(cursor + 24), item.Instance);
            cursor += EntryLength;
        }

        return buffer;
    }

    /// <summary>
    /// Decodes one datagram. <paramref name="length"/> is what the transport actually received; the backing array may be
    /// longer (a shared receive buffer), so every bound comes from <paramref name="length"/>. False means "not this mod's
    /// datagram, or not one this build can read at all". An entry that is internally inconsistent is dropped on its own -
    /// an unknown item must never take the rest of the scan down with it.
    /// </summary>
    public static bool TryDecode(byte[] buffer, int length, out SessionMarkPacket packet)
    {
        packet = null;
        if (buffer == null || length <= 0 || length > buffer.Length)
            return false;

        if (length < HeaderLength)
            return false;

        var span = new ReadOnlySpan<byte>(buffer, 0, length);
        for (int index = 0; index < MagicLength; index++)
        {
            if (span[index] != Magic[index])
                return false;
        }

        if (span[MagicLength] != Version)
            return false;

        if (span[MagicLength + 1] != KindScan)
            return false;

        ulong sender = BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(MagicLength + 2));
        ulong recipientNonce = BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(MagicLength + 10));
        uint sequence = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(MagicLength + 18));
        int chunkIndex = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(MagicLength + 22));
        int chunkCount = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(MagicLength + 24));
        int entryCount = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(MagicLength + 26));

        if (sender == 0UL || recipientNonce == 0UL || sequence == 0U)
            return false;

        if (chunkCount == 0 || chunkCount > MaxChunksPerShare || chunkIndex >= chunkCount)
            return false;

        if (entryCount > MaxEntriesPerPacket)
            return false;

        if (length < LengthFor(entryCount))
            return false;

        var items = new List<SessionMarkItem>(entryCount);
        int cursor = HeaderLength;
        for (int index = 0; index < entryCount; index++)
        {
            byte kindByte = span[cursor];
            short zoneNumber = BinaryPrimitives.ReadInt16LittleEndian(span.Slice(cursor + 2));
            int zoneId = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(cursor + 4));
            int nodeId = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(cursor + 8));
            short dimensionIndex = BinaryPrimitives.ReadInt16LittleEndian(span.Slice(cursor + 12));
            short slot = BinaryPrimitives.ReadInt16LittleEndian(span.Slice(cursor + 14));
            ulong keyHash = BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(cursor + 16));
            ulong instance = BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(cursor + 24));
            cursor += EntryLength;

            var kind = (SessionMarkIdentityKind)kindByte;
            if (kind is not (SessionMarkIdentityKind.Replicator or SessionMarkIdentityKind.ContainerSlot
                or SessionMarkIdentityKind.PlacedBlock or SessionMarkIdentityKind.PickupReplicator))
                continue;

            if (keyHash == 0UL || instance == 0UL)
                continue;

            if (kind == SessionMarkIdentityKind.PickupReplicator
                && (slot != -1 || nodeId == 0 || dimensionIndex < 0 || keyHash > uint.MaxValue
                    || (instance >> 16) is < 1UL or > 3UL || (ushort)instance is 0 or ushort.MaxValue))
                continue;
            items.Add(new SessionMarkItem(
                zoneNumber,
                zoneId,
                nodeId,
                dimensionIndex,
                keyHash,
                slot,
                instance,
                kind));
        }

        packet = new SessionMarkPacket(sender, recipientNonce, sequence, chunkIndex, chunkCount, items.ToArray());
        return true;
    }

    /// <summary>Debug view of the envelope only - never the entries, so no key or name can leak into a log line.</summary>
    public static string Describe(in SessionMarkPacket packet)
        => packet == null
            ? "none"
            : "v" + Version + " seq=" + packet.Sequence + " chunk=" + (packet.ChunkIndex + 1) + "/" + packet.ChunkCount
              + " entries=" + packet.Items.Length;
}
