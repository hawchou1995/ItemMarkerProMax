namespace Hikaria.ItemMarker.Framework;

/// <summary>What the marker decided to do with the visible-bottom anchor of one icon renderer.</summary>
public enum IconAnchorKind
{
    /// <summary>No offset: no renderer, no custom sprite, an unmeasured icon or a renderer that is not drawn by its bounds.</summary>
    None,

    /// <summary>Simple draw mode: the renderer follows the sprite's bounds, so the anchor offset is applied.</summary>
    Simple,

    /// <summary>
    /// Sliced / Tiled / unknown draw mode: the renderer is driven by <c>renderer.size</c> and ignores the sprite's
    /// pixels-per-unit, so the anchor offset is refused (it would move the picture by a fraction of a 120-unit box).
    /// </summary>
    SlicedUnsupported
}

/// <summary>
/// Placement rule for the visible-bottom anchor: decides whether a renderer may be corrected at all and converts the
/// anchor of one sprite into the local offset of the node that is written.
/// </summary>
/// <remarks>
/// The anchor (<see cref="IconBottomAnchor"/>) is expressed in the icon node's own units - the units the sprite is drawn
/// in - because that is the only space in which the error and the correction are the same number. The conversion below
/// therefore only has to account for the node it writes to:
/// <code>
/// localYOffset = -DownwardShift * localScaleY        (the node's own local scale)
/// worldYOffset = -DownwardShift * lossyScaleY        (what the player sees under the current holder scale)
/// </code>
/// With the usual <c>localScale = 1</c> the two are equal and the world result is <c>-DownwardShift</c> times the icon's
/// world scale - the same scale that produced the error, hence stable at every <c>IconScaleMultiplier</c> and at every
/// distance inside the 2 m near-field cap. Nothing here is accumulated: both outputs are pure functions of the anchor and
/// the two live scale values, so writing them twice gives the same position.
/// <para>
/// Deliberately free of UnityEngine types so the headless verification project can link and exercise it.
/// </para>
/// </remarks>
public static class IconAnchorPolicy
{
    /// <summary><c>SpriteDrawMode.Simple</c>: the renderer draws the sprite's own bounds.</summary>
    public const int SimpleDrawMode = 0;

    /// <summary><c>SpriteDrawMode.Sliced</c>: the renderer draws <c>renderer.size</c> and ignores the sprite ppu.</summary>
    public const int SlicedDrawMode = 1;

    /// <summary><c>SpriteDrawMode.Tiled</c>: same as Sliced, only the fill changes.</summary>
    public const int TiledDrawMode = 2;

    /// <summary>
    /// Whether the anchor may be applied to a renderer: only a renderer that exists, carries a sprite this mod created and
    /// whose body was really measured, and that draws that sprite by its bounds (Simple). Every other combination is
    /// <see cref="IconAnchorKind.None"/> or <see cref="IconAnchorKind.SlicedUnsupported"/>, i.e. no offset at all.
    /// </summary>
    public static IconAnchorKind Classify(bool hasRenderer, bool hasCustomSprite, bool hasMeasuredAnchor, int drawMode)
    {
        if (!hasRenderer || !hasCustomSprite || !hasMeasuredAnchor)
            return IconAnchorKind.None;

        return drawMode == SimpleDrawMode ? IconAnchorKind.Simple : IconAnchorKind.SlicedUnsupported;
    }

    /// <summary>
    /// Offsets for the node that is written: <paramref name="localScaleY"/> is that node's own local scale and
    /// <paramref name="lossyScaleY"/> its world scale (the product of every ancestor scale and its own). <c>false</c> for a
    /// node without a usable scale or an anchor that did not move; both outputs are then 0, i.e. "do not touch it".
    /// </summary>
    public static bool TryGetOffsets(in IconBottomAnchorResult anchor, float localScaleY, float lossyScaleY, out float localYOffset, out float worldYOffset)
    {
        localYOffset = 0f;
        worldYOffset = 0f;
        if (!anchor.NeedsOffset)
            return false;

        if (!float.IsFinite(localScaleY) || localScaleY <= 0f)
            return false;

        if (!float.IsFinite(lossyScaleY) || lossyScaleY <= 0f)
            return false;

        float local = -anchor.DownwardShift * localScaleY;
        float world = -anchor.DownwardShift * lossyScaleY;
        if (!float.IsFinite(local) || !float.IsFinite(world))
            return false;

        localYOffset = local;
        worldYOffset = world;
        return true;
    }

    /// <summary>
    /// The single decision the marker makes for one renderer: write <paramref name="localYOffset"/> /
    /// <paramref name="worldYOffset"/> onto the icon node, or leave it completely untouched. <c>true</c> only for a measured
    /// custom sprite on a Simple renderer whose anchor really moved and whose node has a usable scale - every other case
    /// (Sliced / Tiled / unknown draw mode, game-owned sprite, unmeasured icon, zero offset, degenerate scale) reports
    /// <c>false</c> with 0 offsets, so the caller performs no write and reads no position into state.
    /// <paramref name="kind"/> always names the decision, so a caller can report a refusal.
    /// </summary>
    public static bool TryGetAnchorWrite(
        in IconBottomAnchorResult anchor,
        bool hasCustomSprite,
        bool hasMeasuredAnchor,
        int drawMode,
        float localScaleY,
        float lossyScaleY,
        out IconAnchorKind kind,
        out float localYOffset,
        out float worldYOffset)
    {
        kind = Classify(true, hasCustomSprite, hasMeasuredAnchor, drawMode);
        localYOffset = 0f;
        worldYOffset = 0f;
        if (kind != IconAnchorKind.Simple)
            return false;

        return TryGetOffsets(anchor, localScaleY, lossyScaleY, out localYOffset, out worldYOffset);
    }

    /// <summary>Name of a draw mode as the placement diagnostic prints it; never throws for an unknown value.</summary>
    public static string DescribeDrawMode(int drawMode) => drawMode switch
    {
        SimpleDrawMode => "Simple",
        SlicedDrawMode => "Sliced",
        TiledDrawMode => "Tiled",
        _ => "Unknown(" + drawMode.ToString() + ")"
    };

    /// <summary>Name of a decision as the placement diagnostic prints it.</summary>
    public static string DescribeAnchor(IconAnchorKind kind) => kind switch
    {
        IconAnchorKind.Simple => "simple",
        IconAnchorKind.SlicedUnsupported => "sliced-unsupported",
        _ => "none"
    };
}
