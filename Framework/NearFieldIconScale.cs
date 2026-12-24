namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// Keeps a marker icon at the size it has at <see cref="CapDistance"/> while the player closes in, instead of letting the
/// game's own distance curve blow it up further.
/// </summary>
/// <remarks>
/// The native curve is disassembled (<c>NavMarkerLayer.AfterCameraUpdate</c>): the layer writes
/// <c>markerRoot.localScale = prefab init scale * max(1 - min(distance / m_markerDisMax, 1), m_markerScaleMin)</c>, so this
/// and nothing else - in particular it never writes the icon holder that <c>NavMarker.SetIconScale</c> owns. The two scales multiply,
/// so this mod can compress the holder by the same amount the root still grows below the cap distance, and the visible
/// size stays the size of the cap distance:
/// <code>
/// s(x)  = clamp(max(1 - min(max(x, 0) / curveMaxDistance, 1), minimumScale), 0.05, 1)
/// ratio = distance &lt; cap ? min(1, s(cap) / s(distance)) : 1
/// </code>
/// Everything else - the sprite extent, the style chain, the GUI pixel scale, the field of view - cancels in the ratio,
/// so no screen-space conversion is needed and a change of field of view (aiming) keeps working. From
/// <see cref="CapDistance"/> outwards the ratio is exactly 1, i.e. the previous behaviour is untouched.
/// <para>
/// Limits, stated instead of glossed over: with the shipped curve (<c>m_markerDisMax</c> 30, <c>m_markerScaleMin</c>
/// 0.4) s(2 m) = 0.933333 and s(0 m) = 1, so the native root still grows by 1 / 0.933333 = 7.1% between 2 m and 0 m, and
/// this helper removes exactly that growth: the holder scale drops from 0.34 at 2 m to 0.34 x 0.933333 = 0.317333 at
/// 0 m, i.e. 6.7% smaller. Two different saturation points matter and must not be conflated: s(d) already bottoms out at
/// <c>m_markerScaleMin</c> = 0.4 at d = 18 m (1 - 18/30 = 0.4), while d = 30 m = <c>m_markerDisMax</c> is only where the
/// distance term saturates at 1 (and therefore where the curve has long been constant). Because the whole effect is
/// bounded by that 7.1%, a perceived near-field growth that is clearly larger comes from a different mechanism (state or
/// pin animation), which is not covered here.
/// </para>
/// The layer parameters are read-only inputs: the mod never writes <c>m_markerDisMax</c> / <c>m_markerScaleMin</c>,
/// because they are shared with every other marker, including the game's own and other mods'.
/// Deliberately free of UnityEngine types so the headless verification project can link and exercise it.
/// </remarks>
public static class NearFieldIconScale
{
    /// <summary>Distance from which the icon keeps its size. Fixed by the request at 2 m, not configurable.</summary>
    public const float CapDistance = 2f;

    /// <summary>Lower bound of the curve value, so a pathological layer parameter cannot divide by zero.</summary>
    public const float MinimumCurveScale = 0.05f;

    /// <summary>Upper bound of the curve value; the native curve is 1 at and below zero distance.</summary>
    public const float MaximumCurveScale = 1f;

    /// <summary>
    /// True when the two layer parameters can drive the curve: the maximum distance must be finite and positive, the
    /// minimum scale finite and positive. <paramref name="clampedMinimumScale"/> is the value the curve uses.
    /// </summary>
    public static bool TryGetUsableCurve(float curveMaxDistance, float minimumScale, out float clampedMinimumScale)
    {
        clampedMinimumScale = 0f;
        if (!float.IsFinite(curveMaxDistance) || curveMaxDistance <= 0f)
            return false;

        if (!float.IsFinite(minimumScale) || minimumScale <= 0f)
            return false;

        clampedMinimumScale = Math.Clamp(minimumScale, MinimumCurveScale, MaximumCurveScale);
        return true;
    }

    /// <summary>
    /// The native curve value at <paramref name="distance"/>; a negative distance counts as 0, a non-finite one yields
    /// <see cref="MaximumCurveScale"/> (the closest value) so a caller that ignores the guards still cannot divide by it.
    /// </summary>
    public static float Curve(float distance, float curveMaxDistance, float minimumScale)
    {
        if (!TryGetUsableCurve(curveMaxDistance, minimumScale, out float clampedMinimumScale))
            return MaximumCurveScale;

        if (!float.IsFinite(distance))
            return MaximumCurveScale;

        float covered = Math.Min(Math.Max(distance, 0f) / curveMaxDistance, 1f);
        return Math.Clamp(Math.Max(1f - covered, clampedMinimumScale), MinimumCurveScale, MaximumCurveScale);
    }

    /// <summary>Size ratio at <paramref name="distance"/> with the fixed <see cref="CapDistance"/> of 2 m.</summary>
    public static float Factor(float distance, float curveMaxDistance, float minimumScale)
        => Factor(distance, curveMaxDistance, minimumScale, CapDistance);

    /// <summary>
    /// Size ratio the icon holder has to be multiplied with at <paramref name="distance"/>: 1 at and beyond
    /// <paramref name="capDistance"/> (the previous behaviour), otherwise the ratio between the curve at the cap and the
    /// curve at the current distance, which is always in <c>0..1</c> and can therefore only shrink, never grow.
    /// A missing, non-finite or unusable input yields 1, so the caller keeps today's size.
    /// </summary>
    public static float Factor(float distance, float curveMaxDistance, float minimumScale, float capDistance)
    {
        if (!TryGetUsableCurve(curveMaxDistance, minimumScale, out float clampedMinimumScale))
            return 1f;

        if (!float.IsFinite(capDistance) || capDistance < 0f || !float.IsFinite(distance))
            return 1f;

        if (distance >= capDistance)
            return 1f;

        float atCap = Curve(capDistance, curveMaxDistance, clampedMinimumScale);
        float atDistance = Curve(distance, curveMaxDistance, clampedMinimumScale);
        if (!(atDistance > 0f) || !float.IsFinite(atDistance))
            return 1f;

        float ratio = atCap / atDistance;
        return float.IsFinite(ratio) ? Math.Clamp(ratio, 0f, 1f) : 1f;
    }
}
