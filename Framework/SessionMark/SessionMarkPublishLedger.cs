using HawCore;

namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// ItemMarker's view of the publish ledger now owned by HawCore (<see cref="HawPublishLedger"/>): what this machine
/// last put into a lobby as (lobby, account, random value), so the publish path compares three numbers instead of
/// building the capability string on every frame it runs; invalidated before a value is taken back.
/// </summary>
public sealed class SessionMarkPublishLedger
{
    private readonly HawPublishLedger _ledger = new(SessionMarkCapability.Namespace);

    /// <summary>True while a value this machine wrote is still the one it stands behind.</summary>
    public bool HasValue => _ledger.HasValue;

    /// <summary>The lobby the remembered value was written into; 0 when there is none.</summary>
    public ulong Lobby => _ledger.Lobby;

    /// <summary>Whether (lobby, account, random value) is exactly what was last written. Three comparisons, no allocation.</summary>
    public bool IsCurrent(ulong lobby, ulong self, ulong nonce) => _ledger.IsCurrent(lobby, self, nonce);

    /// <summary>The value to write, built by the core capability format. Null when the triple is not publishable.</summary>
    public string Describe(ulong lobby, ulong self, ulong nonce) => _ledger.Describe(lobby, self, nonce);

    /// <summary>Records that the value was accepted by the lobby.</summary>
    public void Commit(ulong lobby, ulong self, ulong nonce) => _ledger.Commit(lobby, self, nonce);

    /// <summary>Forgets the value and hands back the lobby it named, so a withdrawal can still address that lobby.</summary>
    public ulong Invalidate() => _ledger.Invalidate();
}
