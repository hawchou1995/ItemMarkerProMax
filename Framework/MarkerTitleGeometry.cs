namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// Keeps the marker title where the prefab / upstream marker put it while the icon holder is scaled.
/// </summary>
/// <remarks>
/// Unpacked prefab facts (UnityPy, <c>unity-navmarker-sprite-geometry.md</c>): in <c>NavMarkerGeneric</c> the title
/// (<c>m_titleSubObj</c>, local position y = 176.1, local scale 1) is a child of <c>m_iconHolder</c>, and
/// <c>NavMarker.SetIconScale</c> writes <c>m_iconHolder.localScale</c> directly; <c>Pin</c> / <c>PinSelected</c> are
/// children of the marker root instead. Scaling the holder for a configured icon multiplier therefore also scales the
/// title text and its distance from the holder origin.
/// The title is compensated back to the world size / offset it had under that marker's own historical holder scale, so
/// this is per marker: ordinary markers keep the 0.4 baseline they always used, while the security-door marker declares
/// its own 0.275 (old code set <c>m_markerIconScale = 0.275f</c> before <c>base.SetupNavMarker</c>). The icon itself keeps
/// using the shared 0.4 baseline - only the title compensation carries the historical value.
/// Only captured baselines are inputs; the current (already compensated) transform is never read back, so repeated
/// applications - setup, live config change, the same value twice - cannot compound.
/// Deliberately free of UnityEngine types so the headless verification project can link and exercise it.
/// </remarks>
public static class MarkerTitleGeometry
{
    /// <summary>
    /// Holder scale the title of an ordinary marker is held stable against: 0.4, the icon baseline upstream used for the
    /// seven generic marker types (and the value the shared icon policy exposes).
    /// </summary>
    public const float DefaultHolderBaseline = MarkerVisualPolicy.UnifiedIconScaleBaseline;

    /// <summary>
    /// Holder scale the security-door marker used for its title upstream: <c>LG_SecurityDoor_Locks_Marker</c> set
    /// <c>m_markerIconScale = 0.275f</c> before calling <c>base.SetupNavMarker</c> and afterwards the title local scale to
    /// 1.75, i.e. the title was <c>0.275 * 1.75 = 0.48125</c> world units with an offset of <c>0.275 *</c> the captured
    /// prefab offset (176.1 in the <c>NavMarkerGeneric</c> sample - other prefabs use whatever they were captured with).
    /// Restoring exactly that is part of "do not change unrelated behaviour", so the door declares this baseline while
    /// its icon still uses the shared 0.4.
    /// </summary>
    public const float SecurityDoorHolderBaseline = 0.275f;

    /// <summary>
    /// Factor applied to the captured title scale / position: <paramref name="holderBaseline"/> divided by the holder
    /// scale the marker is actually given. A non-positive or non-finite input yields 1, i.e. the captured baseline is used
    /// unchanged instead of producing an infinite factor.
    /// </summary>
    public static float CompensationFactor(float holderScale, float holderBaseline)
        => float.IsFinite(holderScale) && holderScale > 0f && float.IsFinite(holderBaseline) && holderBaseline > 0f
            ? holderBaseline / holderScale
            : 1f;

    /// <summary>Compensated title local scale component for a captured prefab value.</summary>
    public static float CompensatedScale(float baseLocalScale, float factor) => baseLocalScale * factor;

    /// <summary>Compensated title local position component for a captured prefab value.</summary>
    public static float CompensatedPosition(float baseLocalPosition, float factor) => baseLocalPosition * factor;

    /// <summary>
    /// World scale the title ends up with: holder scale times its compensated local scale. Constant per captured base and
    /// per holder baseline, independent of the icon multiplier (that is the invariant the title must keep).
    /// </summary>
    public static float WorldScale(float baseLocalScale, float holderScale, float holderBaseline)
        => holderScale * CompensatedScale(baseLocalScale, CompensationFactor(holderScale, holderBaseline));

    /// <summary>World offset the title keeps above the holder origin (constant per captured base and holder baseline).</summary>
    public static float WorldOffset(float baseLocalPosition, float holderScale, float holderBaseline)
        => holderScale * CompensatedPosition(baseLocalPosition, CompensationFactor(holderScale, holderBaseline));
}
