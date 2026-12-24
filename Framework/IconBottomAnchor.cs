namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// How far the visible (opaque) body of one custom icon sits from the height 1.1.1 drew it at, expressed in the icon
/// node's own units (pixels / pixels-per-unit, i.e. the units a <c>SpriteRenderer</c> below <c>NavMarker.m_iconHolder</c>
/// draws in). Positive y is up, positive <see cref="DownwardShift"/> means "the content has to move down".
/// </summary>
/// <remarks>
/// The sprite itself is created with the centred pivot (<see cref="IconBottomAnchor.CentredPivot"/>) exactly as 1.1.1
/// did, so every number here describes the geometry of that sprite; the correction is applied on the marker side
/// (<c>ItemInLevel_Marker.ApplyIconSprite</c>) and only for renderers that really draw the sprite by its bounds.
/// </remarks>
public readonly struct IconBottomAnchorResult
{
    public IconBottomAnchorResult(
        float contentScale,
        float canvasWorldWidth,
        float canvasWorldHeight,
        float legacyCanvasWorldHeight,
        float visibleBottom,
        float legacyVisibleBottom,
        float visibleTop,
        float downwardShift,
        float horizontalCentreOffset)
    {
        ContentScale = contentScale;
        CanvasWorldWidth = canvasWorldWidth;
        CanvasWorldHeight = canvasWorldHeight;
        LegacyCanvasWorldHeight = legacyCanvasWorldHeight;
        VisibleBottom = visibleBottom;
        LegacyVisibleBottom = legacyVisibleBottom;
        VisibleTop = visibleTop;
        DownwardShift = downwardShift;
        HorizontalCentreOffset = horizontalCentreOffset;
    }

    /// <summary>Content factor the sprite is built with (<see cref="IconContentNormalization"/>).</summary>
    public float ContentScale { get; }

    /// <summary>World width of the whole canvas at <see cref="ContentScale"/> (the sprite's own extent, not the body).</summary>
    public float CanvasWorldWidth { get; }

    /// <summary>World height of the whole canvas at <see cref="ContentScale"/>: S1 = 4 * contentScale * canvasHeight / longestEdge.</summary>
    public float CanvasWorldHeight { get; }

    /// <summary>World height of the whole canvas in 1.1.1, i.e. at content factor 1 (S0 = 4 for every shipped canvas).</summary>
    public float LegacyCanvasWorldHeight { get; }

    /// <summary>Lower edge of the visible body with the centred pivot and the current factor, y(S1).</summary>
    public float VisibleBottom { get; }

    /// <summary>Lower edge of the visible body the way 1.1.1 drew it: content factor 1, same centred pivot, y(S0).</summary>
    public float LegacyVisibleBottom { get; }

    /// <summary>Upper edge of the visible body with the centred pivot and the current factor.</summary>
    public float VisibleTop { get; }

    /// <summary>
    /// y(S1) - y(S0): how far the visible bottom edge moved up (positive) because the body was fitted down. That is
    /// exactly the distance the drawn content has to move along its local -Y to return to the 1.1.1 height.
    /// </summary>
    public float DownwardShift { get; }

    /// <summary>
    /// Value to add to the icon node's <c>localPosition.y</c> so the content moves down by
    /// <see cref="DownwardShift"/>: the negated shift, in the icon node's own units.
    /// </summary>
    public float LocalYOffset => -DownwardShift;

    /// <summary>Reported only: horizontal distance from the sprite centre to the centre of the visible body.</summary>
    public float HorizontalCentreOffset { get; }

    /// <summary>True when the visible bottom edge really moved, i.e. an offset has to be applied.</summary>
    public bool NeedsOffset => MathF.Abs(DownwardShift) > IconBottomAnchor.OffsetEpsilon;
}

/// <summary>
/// Keeps the visible bottom edge of a custom icon where 1.1.1 drew it, now that 1.2.0 fits the visible body into the
/// reference box (and therefore changes the sprite's world extent per icon).
/// </summary>
/// <remarks>
/// The mechanism, with numbers. <c>IconManager</c> creates every sprite with the centred pivot (0.5, 0.5) and the
/// pixels-per-unit <c>max(width, height) / (4 * contentScale)</c>, so a canvas of <c>h</c> pixels on a longest edge of
/// <c>L</c> is <c>S(contentScale) = 4 * contentScale * h / L</c> units tall and its centre sits on the icon node's
/// origin. The visible body's lower edge (pixel row <c>MaxY</c>, i.e. the continuous edge at <c>MaxY + 1</c> from the
/// top) therefore lies at
/// <code>
/// bottom(contentScale) = S * (0.5 - (MaxY + 1) / h)
/// </code>
/// above that origin. 1.1.1 always used <c>contentScale = 1</c> (S0 = 4), so the same icon is drawn shorter now and its
/// bottom edge moves up by
/// <code>
/// d = bottom(S1) - bottom(S0) = (S1 - S0) * (0.5 - b),   b = (MaxY + 1) / h
/// </code>
/// - the amount that made the markers float above their items, and per icon a different one (0.375 units for
/// 117_CONSUMABLE_FogRepeller, 0.25 for 101_AmmoPackWeapon, 0.375 for 149_Pickup_GLP-1 on the shipped 256 px canvases).
/// The correction is a plain local translation of the icon node by <c>-d</c> on its y axis: the icon node's local units
/// are the sprite's own units, so the world result is <c>-d * (icon node world scale)</c> - the very scale that also
/// produced the error. That is why no holder scale, style chain scale (45 / 50 / 54 / 60) or per-frame marker-root scale
/// enters here: they multiply the error and the correction alike, so the visible bottom edge stays put at every
/// <c>IconScaleMultiplier</c> and at every distance inside the 2 m near-field cap.
/// <para>
/// Only the Simple draw mode may be corrected: a Sliced or Tiled <c>SpriteRenderer</c> is driven by <c>renderer.size</c>
/// and ignores the sprite's pixels-per-unit (the runtime probe measured 43.2 units for two different sprites), so the
/// same local offset would move the picture by a fraction of that 120-unit box while the content fit never moved it at
/// all. <see cref="IconAnchorPolicy"/> therefore refuses every non-Simple renderer, and the marker reports the decision.
/// </para>
/// <para>
/// Horizontal: the shipped PNGs are hand-drawn, so the body is not perfectly centred on the canvas. Measured over all 52
/// shipped icons the centre of the body deviates by at most 4 px (0.0625 of the 4-unit canvas, ~1.3 px on average), an
/// order of magnitude below the vertical error, and the reported symptom is vertical only.
/// <see cref="IconBottomAnchorResult.HorizontalCentreOffset"/> only reports the deviation; the offset is vertical only.
/// </para>
/// <para>
/// Degenerate inputs never invent an offset: a canvas that cannot be decoded (<see cref="IconSpriteGeometry.IsUsableCanvas"/>),
/// an empty/absent body, a body measured on a different canvas, a non-finite or non-positive factor and the canvas-only
/// fallback <c>contentScale = 1</c> all yield 0, i.e. exactly the geometry of 1.1.1/1.2.0 unchanged.
/// </para>
/// <para>
/// Deliberately free of UnityEngine types so the headless verification project can link and exercise it.
/// </para>
/// </remarks>
public static class IconBottomAnchor
{
    /// <summary>Content factor 1.1.1 shipped with, i.e. the canvas-only normalisation the reference bottom edge is taken from.</summary>
    public const float LegacyContentScale = 1f;

    /// <summary>Pivot every custom sprite is created with: the centre of the canvas, as in 1.1.1 and 1.2.0.</summary>
    public const float CentredPivot = 0.5f;

    /// <summary>Offset smaller than this counts as "nothing moved" (1/10000 of a 256 px canvas edge).</summary>
    public const float OffsetEpsilon = 1e-4f;

    /// <summary>
    /// Anchor of the visible body of one icon at <paramref name="contentScale"/>. <c>false</c> when the canvas or the body
    /// cannot describe this icon; the caller then applies no offset, which is what <see cref="LocalYOffset"/> returns.
    /// </summary>
    public static bool TryGetAnchor(int canvasWidth, int canvasHeight, IconAlphaVisibleBounds bounds, float contentScale, out IconBottomAnchorResult anchor)
    {
        anchor = default;
        if (!IconSpriteGeometry.IsUsableCanvas(canvasWidth, canvasHeight))
            return false;

        if (bounds.IsEmpty || bounds.CanvasWidth != canvasWidth || bounds.CanvasHeight != canvasHeight)
            return false;

        if (!float.IsFinite(contentScale) || contentScale <= 0f)
            return false;

        if (!IconSpriteGeometry.TryGetWorldSize(canvasWidth, canvasHeight, contentScale, out float canvasWorldWidth, out float canvasWorldHeight))
            return false;

        if (!IconSpriteGeometry.TryGetWorldSize(canvasWidth, canvasHeight, LegacyContentScale, out _, out float legacyCanvasWorldHeight))
            return false;

        // Both edges are taken as the continuous boundary of the drawn body: the top starts at row MinY and the bottom
        // ends after row MaxY, so a body of MaxY - MinY + 1 rows spans exactly (0.5 - top/h) .. (0.5 - (MaxY+1)/h).
        float topFraction = bounds.MinY / (float)canvasHeight;
        float bottomFraction = (bounds.MaxY + 1) / (float)canvasHeight;
        float visibleTop = canvasWorldHeight * (0.5f - topFraction);
        float visibleBottom = canvasWorldHeight * (0.5f - bottomFraction);
        float legacyBottom = legacyCanvasWorldHeight * (0.5f - bottomFraction);
        float bodyCentreFraction = ((bounds.MinX + bounds.MaxX + 1) * 0.5f) / canvasWidth;
        float horizontalCentre = canvasWorldWidth * (bodyCentreFraction - 0.5f);
        float downwardShift = visibleBottom - legacyBottom;

        if (!float.IsFinite(downwardShift) || !float.IsFinite(visibleTop) || !float.IsFinite(horizontalCentre))
            return false;

        anchor = new IconBottomAnchorResult(
            contentScale,
            canvasWorldWidth,
            canvasWorldHeight,
            legacyCanvasWorldHeight,
            visibleBottom,
            legacyBottom,
            visibleTop,
            downwardShift,
            horizontalCentre);
        return true;
    }

    /// <summary>
    /// Value to add to the icon node's <c>localPosition.y</c>; 0 for every input this class cannot prove (unusable canvas,
    /// empty body, canvas mismatch, non-finite factor, canvas-only factor 1) and for an icon the fit did not move.
    /// </summary>
    public static float LocalYOffset(int canvasWidth, int canvasHeight, IconAlphaVisibleBounds bounds, float contentScale)
        => TryGetAnchor(canvasWidth, canvasHeight, bounds, contentScale, out IconBottomAnchorResult anchor)
            ? anchor.LocalYOffset
            : 0f;

    /// <summary>
    /// Local y of the visible bottom edge with the centred pivot at <paramref name="contentScale"/>; used by the
    /// verification project to prove that adding <see cref="IconBottomAnchorResult.LocalYOffset"/> reproduces the 1.1.1
    /// edge and that repeating the write cannot accumulate.
    /// </summary>
    public static bool TryGetVisibleBottom(int canvasWidth, int canvasHeight, IconAlphaVisibleBounds bounds, float contentScale, out float visibleBottom)
    {
        visibleBottom = 0f;
        if (bounds.IsEmpty || bounds.CanvasWidth != canvasWidth || bounds.CanvasHeight != canvasHeight)
            return false;

        if (!IconSpriteGeometry.TryGetWorldSize(canvasWidth, canvasHeight, contentScale, out _, out float canvasWorldHeight))
            return false;

        float bottomFraction = (bounds.MaxY + 1) / (float)canvasHeight;
        visibleBottom = canvasWorldHeight * (0.5f - bottomFraction);
        return float.IsFinite(visibleBottom);
    }
}
