using System.Globalization;
using System.Text;
using UnityEngine;

namespace Hikaria.ItemMarker.Framework;

/// <summary>Everything one <c>[DIAG] marker placement:</c> line reports, gathered on the Unity main thread.</summary>
internal readonly struct MarkerPlacementSample
{
    public MarkerPlacementSample(
        int markerId,
        string markerType,
        string markerName,
        bool hasTracking,
        bool hasCamera,
        float distance,
        float holderLocalScale,
        float nearFieldFactor,
        float contentScale,
        int drawMode,
        IconAnchorKind anchorKind,
        float anchorLocalY,
        float anchorWorldY,
        Vector3 iconWorld,
        Vector3 titleOffset)
    {
        MarkerId = markerId;
        MarkerType = markerType;
        MarkerName = markerName;
        HasTracking = hasTracking;
        HasCamera = hasCamera;
        Distance = distance;
        HolderLocalScale = holderLocalScale;
        NearFieldFactor = nearFieldFactor;
        ContentScale = contentScale;
        DrawMode = drawMode;
        AnchorKind = anchorKind;
        AnchorLocalY = anchorLocalY;
        AnchorWorldY = anchorWorldY;
        IconWorld = iconWorld;
        TitleOffset = titleOffset;
    }

    public int MarkerId { get; }
    public string MarkerType { get; }
    public string MarkerName { get; }

    /// <summary>False when <c>NavMarker.TrackingTrans</c> is null, i.e. the marker has nothing to track.</summary>
    public bool HasTracking { get; }

    /// <summary>False when neither the nav layer's camera nor <c>Camera.main</c> could be resolved.</summary>
    public bool HasCamera { get; }

    public float Distance { get; }

    /// <summary>The holder scale the marker really carries (<c>m_iconHolder</c> localScale.x), not the requested one.</summary>
    public float HolderLocalScale { get; }

    /// <summary>Near-field cap ratio at <see cref="Distance"/> (see the near-field size cap in the marker base).</summary>
    public float NearFieldFactor { get; }

    /// <summary>
    /// Content factor of the sprite on the active icon renderer, or <c>NaN</c> when that renderer shows a game-owned
    /// sprite, which this mod never measured.
    /// </summary>
    public float ContentScale { get; }

    /// <summary>Raw <c>SpriteDrawMode</c> of the active icon renderer; -1 when none could be read.</summary>
    public int DrawMode { get; }

    /// <summary>What the marker did with the visible-bottom anchor: simple, sliced-unsupported or none.</summary>
    public IconAnchorKind AnchorKind { get; }

    /// <summary>Offset written to the icon node's <c>localPosition.y</c>, in the node's own units (0 when refused).</summary>
    public float AnchorLocalY { get; }

    /// <summary>The same offset in world units, i.e. the downward move the player actually sees (0 when refused).</summary>
    public float AnchorWorldY { get; }

    public Vector3 IconWorld { get; }

    /// <summary>Title world position minus the icon holder's, i.e. the world offset the title is drawn at.</summary>
    public Vector3 TitleOffset { get; }
}

/// <summary>
/// Optional per-marker placement diagnostic behind <c>[Diagnostics] MarkerPlacement</c> (default off).
/// </summary>
/// <remarks>
/// One line per marker at most, and only while the switch is on: the budget in <see cref="MarkerPlacementLogBudget"/> caps
/// the whole run at 200 lines and lets a marker repeat only after it moved more than 0.5 units or its holder scale changed
/// by more than 0.01. With the switch off <see cref="Enabled"/> is false, so the call site does not even gather a sample
/// and a normal run writes exactly zero of these lines - the switch is deliberately independent of every other log or
/// verbose setting and gated by its own config key alone.
/// <para>
/// It is read-only: nothing gathered here is written back to a marker, a sprite or a transform. The anchor itself is
/// applied when the sprite is bound (<c>ItemInLevel_Marker.ApplyIconSprite</c>, see <see cref="IconAnchorPolicy"/>); this
/// line reports the decision and the applied offset, so one in-game log says whether a marker runs Simple or Sliced, how
/// much was compensated and whether anything was refused.
/// </para>
/// </remarks>
internal static class MarkerPlacementDiagnostics
{
    /// <summary>Fixed prefix so the verification protocol and the user can grep the block.</summary>
    internal const string Prefix = "[DIAG] marker placement:";

    private static readonly MarkerPlacementLogBudget s_budget = new();
    private static volatile bool s_enabled;

    /// <summary>The configured switch; false unless <c>[Diagnostics] MarkerPlacement</c> was set to true.</summary>
    internal static bool Enabled => s_enabled;

    /// <summary>Lines written so far, i.e. 0 for the whole session unless the switch was enabled.</summary>
    internal static int LinesWritten => s_budget.LinesWritten;

    /// <summary>Applies the configured switch; turning it on starts a fresh budget, turning it off stops all output.</summary>
    internal static void Configure(bool enabled)
    {
        s_budget.Reset();
        s_enabled = enabled;
    }

    /// <summary>Writes the marker line if the switch is on and the budget allows one more line for this marker.</summary>
    internal static void Report(in MarkerPlacementSample sample)
    {
        if (!s_enabled)
            return;

        try
        {
            if (!s_budget.ShouldLog(true, sample.MarkerId, sample.IconWorld.x, sample.IconWorld.y, sample.IconWorld.z, sample.HolderLocalScale))
                return;

            Logs.LogInfo(Format(sample));
        }
        catch (Exception)
        {
            // A diagnostic may never disturb the marker it describes.
        }
    }

    private static string Format(in MarkerPlacementSample sample)
    {
        var builder = new StringBuilder(Prefix.Length + 224);
        builder.Append(Prefix)
            .Append(" id=").Append(sample.MarkerId)
            .Append(" type=").Append(string.IsNullOrEmpty(sample.MarkerType) ? "unknown" : sample.MarkerType)
            .Append(" name=").Append(string.IsNullOrEmpty(sample.MarkerName) ? "<none>" : sample.MarkerName)
            .Append(" tracking=").Append(sample.HasTracking ? "ok" : "null")
            .Append(" camera=").Append(sample.HasCamera ? "ok" : "none")
            .Append(" distance=").Append(Number(sample.Distance))
            .Append(" holderLocalScale=").Append(Number(sample.HolderLocalScale))
            .Append(" nearField=").Append(Number(sample.NearFieldFactor))
            .Append(" content=").Append(float.IsFinite(sample.ContentScale) ? Number(sample.ContentScale) : "native")
            .Append(" drawMode=").Append(sample.DrawMode < 0 ? "none" : IconAnchorPolicy.DescribeDrawMode(sample.DrawMode))
            .Append(" anchor=").Append(IconAnchorPolicy.DescribeAnchor(sample.AnchorKind))
            .Append(" anchorLocalY=").Append(Number(sample.AnchorLocalY))
            .Append(" anchorWorldY=").Append(Number(sample.AnchorWorldY))
            .Append(" iconWorld=(").Append(Number(sample.IconWorld.x)).Append(',').Append(Number(sample.IconWorld.y)).Append(',').Append(Number(sample.IconWorld.z)).Append(')')
            .Append(" titleOffset=(").Append(Number(sample.TitleOffset.x)).Append(',').Append(Number(sample.TitleOffset.y)).Append(',').Append(Number(sample.TitleOffset.z)).Append(')');
        return builder.ToString();
    }

    private static string Number(float value) => float.IsFinite(value)
        ? value.ToString("0.####", CultureInfo.InvariantCulture)
        : "n/a";
}
