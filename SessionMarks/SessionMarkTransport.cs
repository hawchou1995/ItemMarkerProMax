using System;
using System.Collections.Generic;
using HawCore;
using Hikaria.ItemMarker.Framework;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SNetwork;
using Steamworks;

namespace Hikaria.ItemMarker.SessionMarks;

/// <summary>
/// ItemMarker's adapter over the generic HawCore sharing layer. The lobby capability discovery, publish ledger,
/// session scope, per-teammate handshake / route acceptance and the dedicated Steam P2P channel all live in HawCore
/// (<see cref="HawLobbySharingSession"/>, <see cref="SteamHawLobbyBackend"/>, <see cref="SteamHawP2PChannel"/>); this
/// type only binds the session-mark namespace (<c>imnb1</c>), the itemmarker wire predicate / decoder, the dedicated
/// channel number and the runtime callbacks. The wire format (<see cref="SessionMarkWire"/>) and everything about
/// markers and icons stay in ItemMarkerProMax; the legacy protocol bytes are unchanged.
/// When <see cref="HawSharingModule.Active"/> is false this adapter does not construct the sharing session or the P2P
/// channel, and every sharing entry point is a safe no-op (nothing is published, sent, received or accepted). Local
/// markers never depend on this class. A stopped link can acquire a fresh session in this same expedition.
/// </summary>
internal sealed class SteamSessionMarkLink : ISessionMarkLink
{
    /// <summary>Dedicated channel. Independent of the game's channels and of any other mod's.</summary>
    private const int Channel = 0x494D4E42;

    /// <summary>Lobby-member-data key that carries this mod's capability; the game and other mods use their own keys.</summary>
    internal const string MemberKey = SessionMarkCapability.Namespace;

    internal static readonly SteamSessionMarkLink Instance = new();

    private readonly List<SessionMarkPeer> peersView = new();
    private HawLobbySharingSession? session;
    private SteamHawP2PChannel? channel;
    private bool transportFailureLogged;

    private static bool Enabled => HawSharingModule.Active && ItemMarkerProMax.Plugin.MarkersEnabled;

    private SteamSessionMarkLink() { }

    internal void SetActive(bool active)
    {
        if (!active || !Enabled)
        {
            if (session != null)
            {
                session.Reset(); // withdraw the published capability even after the gate has closed
                session.Dispose();
                session = null;
            }
            channel = null;
            peersView.Clear();
            transportFailureLogged = false;
            return;
        }
        if (session != null) return;

        session = new HawLobbySharingSession(
            new SteamHawLobbyBackend(),
            MemberKey,
            ReportTransportFailure,
            SessionMarkRuntime.AcceptsSessionRequests);
        channel = new SteamHawP2PChannel(
            Channel,
            SessionMarkWire.MaxPacketLength,
            SessionMarkWire.MagicLengthValue,
            SessionMarkWire.LooksLikeOurs,
            IsReadable,
            ReportTransportFailure);
    }

    private static bool IsReadable(byte[] buffer, int length) => SessionMarkWire.TryDecode(buffer, length, out _);

    /// <summary>Peers of the current session, with what each published. Empty when this machine is not in a Steam session.</summary>
    internal static IReadOnlyList<SessionMarkPeer> Peers => Enabled ? Instance.peersView : Array.Empty<SessionMarkPeer>();

    /// <summary>Whether the last probe found a live Steam session for this machine.</summary>
    internal static bool InSession => Enabled && Instance.session != null && Instance.session.InSession;

    /// <summary>Peers of the current roster that published this mod's capability.</summary>
    internal static int InstalledPeers => Enabled && Instance.session != null ? Instance.session.InstalledPeers : 0;

    /// <summary>Increments whenever the set of installed peers changes.</summary>
    internal static int RosterEpoch => Enabled && Instance.session != null ? Instance.session.RosterEpoch : 0;

    internal static int SentDatagrams => Enabled && Instance.channel != null ? Instance.channel.SentDatagrams : 0;

    internal static int ReceivedDatagrams => Enabled && Instance.channel != null ? Instance.channel.ReceivedDatagrams : 0;

    /// <summary>Whether the value this machine stands behind is not the one it wrote into the lobby it is in now.</summary>
    internal static bool NeedsPublish(ulong nonce)
        => Enabled && Instance.session != null && Instance.session.NeedsPublish(nonce);

    /// <summary>
    /// Reads the published capabilities of the session this machine is already known to be in. A peer counts only when
    /// the game lists it in this session <em>and</em> its published value names this mod's namespace with its own id.
    /// </summary>
    internal static int RefreshRoster()
    {
        SteamSessionMarkLink instance = Instance;
        if (!Enabled || instance.session == null)
        {
            instance.SyncPeers();
            return 0;
        }

        int count = instance.session.RefreshRoster();
        instance.SyncPeers();
        return count;
    }

    /// <summary>Publishes this machine's capability and the random value it currently expects to be echoed.</summary>
    internal static bool Publish(ulong nonce)
        => Enabled && Instance.session != null && Instance.session.Publish(nonce);

    /// <summary>Takes this machine's capability back when the session ends, so a stale value is never left behind.</summary>
    internal static void Withdraw()
    {
        if (Enabled && Instance.session != null)
            Instance.session.Withdraw();
    }

    /// <summary>Forgets everything about the previous session (roster, published value, buffer, cached lobby).</summary>
    internal static void Reset()
    {
        if (Enabled && Instance.session != null)
            Instance.session.Reset();
        Instance.SyncPeers();
    }

    /// <summary>Drops the peer snapshot without reading anything.</summary>
    internal static void ForgetRoster()
    {
        if (Enabled && Instance.session != null)
            Instance.session.ForgetRoster();
        Instance.SyncPeers();
    }

    /// <summary>The transport's only native session read, delegated to the HawCore sharing session.</summary>
    internal static bool ProbeScope()
        => Enabled && Instance.session != null && Instance.session.ProbeScope();

    /// <summary>Accepts a Steam P2P session request only from a listed member with a valid capability.</summary>
    internal static void AcceptCompatibleRequest(ulong sender)
    {
        if (Enabled && Instance.session != null)
            Instance.session.AcceptCompatibleRequest(sender);
    }

    public bool Send(ulong peerId, byte[] payload)
        => Enabled && channel != null && channel.Send(peerId, payload);

    public bool TryReceive(out ulong senderId, out byte[] payload)
    {
        if (!Enabled || channel == null)
        {
            senderId = 0UL;
            payload = Array.Empty<byte>();
            return false;
        }

        return channel.TryReceive(out senderId, out payload);
    }

    private void SyncPeers()
    {
        peersView.Clear();
        if (session == null)
            return;

        IReadOnlyList<HawLobbyPeer> peers = session.Peers;
        for (int index = 0; index < peers.Count; index++)
        {
            HawLobbyPeer peer = peers[index];
            peersView.Add(new SessionMarkPeer(peer.Id, peer.InSession, peer.Capability));
        }
    }

    private void ReportTransportFailure(Exception exception)
    {
        if (transportFailureLogged)
            return;

        transportFailureLogged = true;
        Logs.LogWarning("The dedicated session-mark channel is unavailable; the marks on this machine are unaffected and "
            + "sharing is simply off. This line is written once per session: " + exception.Message);
    }
}
