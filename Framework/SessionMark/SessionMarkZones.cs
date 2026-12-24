namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// The facts one zone of the current level contributes to an explicit zone lookup. Filled by the interop layer from the
/// live <c>LG_Zone</c> (display number from <c>NavInfo.Number</c>, alias from <c>Alias</c>/<c>AliasName</c>, plus the zone id,
/// the dimension and the layer, so two zones that share a display number stay distinguishable).
/// </summary>
public readonly struct SessionMarkZoneInfo
{
    public SessionMarkZoneInfo(int displayNumber, int alias, string aliasName, int zoneId, int dimensionIndex, int layerIndex)
    {
        DisplayNumber = displayNumber;
        Alias = alias;
        AliasName = aliasName ?? string.Empty;
        ZoneId = zoneId;
        DimensionIndex = dimensionIndex;
        LayerIndex = layerIndex;
    }

    /// <summary>The number the level actually shows for this zone (<c>LG_Zone.NavInfo.Number</c>).</summary>
    public int DisplayNumber { get; }

    /// <summary>The security-door alias of the zone (<c>LG_Zone.Alias</c>); 0 when the level assigned none.</summary>
    public int Alias { get; }

    /// <summary>The alias name the level assigned (<c>LG_Zone.AliasName</c>); often empty.</summary>
    public string AliasName { get; }

    /// <summary>The zone's own identity (<c>LG_Zone.ID</c>), which is what candidate matching compares.</summary>
    public int ZoneId { get; }

    public int DimensionIndex { get; }

    public int LayerIndex { get; }
}

public enum SessionMarkZoneStatus
{
    /// <summary>Exactly one zone answered to the number.</summary>
    Resolved = 0,

    /// <summary>No zone of this level carries that display number or alias.</summary>
    Unknown = 1,

    /// <summary>Several zones answer to it and the origin dimension does not single one out.</summary>
    Ambiguous = 2,
}

/// <summary>
/// Turns an explicit <c>ZONE_n</c> into exactly one live zone, or refuses. Numbers are compared as numbers - never as a
/// substring of a zone name - so <c>ZONE_1</c> cannot hit <c>ZONE_10</c>, and no offset is applied to turn a display number
/// into a local index. A level that reuses one display number in several dimensions is resolved only when the dimension the
/// command came from singles one candidate out; otherwise the command is refused instead of marking the wrong zone.
/// </summary>
public static class SessionMarkZones
{
    /// <summary>
    /// Resolves <paramref name="displayNumber"/> against the level's zones. <paramref name="originDimensionIndex"/> is the
    /// dimension the command was issued in, used only to break a tie - never to pick a "close enough" zone.
    /// </summary>
    public static SessionMarkZoneStatus Resolve(
        int displayNumber,
        IReadOnlyList<SessionMarkZoneInfo> zones,
        int originDimensionIndex,
        out SessionMarkZoneInfo zone,
        out int candidateCount)
    {
        zone = default;
        candidateCount = 0;
        if (displayNumber <= 0 || zones == null)
            return SessionMarkZoneStatus.Unknown;

        var matches = new List<SessionMarkZoneInfo>(2);
        for (int index = 0; index < zones.Count; index++)
        {
            SessionMarkZoneInfo candidate = zones[index];
            if (candidate.DisplayNumber == displayNumber || (candidate.Alias != 0 && candidate.Alias == displayNumber))
                matches.Add(candidate);
        }

        candidateCount = matches.Count;
        if (matches.Count == 0)
            return SessionMarkZoneStatus.Unknown;

        if (matches.Count == 1)
        {
            zone = matches[0];
            return SessionMarkZoneStatus.Resolved;
        }

        SessionMarkZoneInfo only = default;
        int sameDimension = 0;
        for (int index = 0; index < matches.Count; index++)
        {
            if (matches[index].DimensionIndex != originDimensionIndex)
                continue;

            sameDimension++;
            only = matches[index];
        }

        if (sameDimension == 1)
        {
            zone = only;
            return SessionMarkZoneStatus.Resolved;
        }

        return SessionMarkZoneStatus.Ambiguous;
    }

    /// <summary>
    /// Whether a candidate that lives in <paramref name="zoneId"/> / <paramref name="dimensionIndex"/> is inside the zone the
    /// plan scans. Compared by the zone's own id and its dimension, which is what keeps same-numbered zones in another
    /// dimension (or a re-used number in the same level) from being scanned by mistake.
    /// </summary>
    public static bool IsInZone(in SessionMarkZoneInfo zone, int zoneId, int dimensionIndex)
        => zone.ZoneId == zoneId && zone.DimensionIndex == dimensionIndex;
}
