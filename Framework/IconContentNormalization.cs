namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// How <see cref="IconContentNormalization.ResolveContentScale"/> arrived at its factor. Only <see cref="Measured"/>
/// carries a real measurement; every other value means "keep the canvas-only normalisation".
/// </summary>
public enum IconContentScaleResolution
{
    /// <summary>The visible body was measured and describes the decoded canvas.</summary>
    Measured,

    /// <summary>The PNG is fully transparent: there is no visible body to fit.</summary>
    NoVisiblePixels,

    /// <summary>The PNG variant is not decoded here (16-bit, palette, tRNS colour key, interlacing).</summary>
    Unsupported,

    /// <summary>The payload is not a readable PNG (signature, chunk lengths, IDAT stream, filters).</summary>
    Damaged,

    /// <summary>The measured body does not describe the canvas the loader decoded.</summary>
    CanvasMismatch,

    /// <summary>The measurement itself threw; <see cref="IconContentScaleOutcome.FailureType"/> names the exception.</summary>
    MeasurementFailed
}

/// <summary>Factor plus the reason, so a caller can log one specific warning and still build the sprite.</summary>
public readonly struct IconContentScaleOutcome
{
    public IconContentScaleOutcome(float contentScale, IconContentScaleResolution resolution, string failureType, IconAlphaVisibleBounds bounds = default)
    {
        ContentScale = contentScale;
        Resolution = resolution;
        FailureType = failureType;
        Bounds = bounds;
    }

    /// <summary>Factor to use; always finite, positive and inside the clamp - 1 when nothing was measured.</summary>
    public float ContentScale { get; }

    public IconContentScaleResolution Resolution { get; }

    /// <summary>Full name of the exception that aborted the measurement, or <c>null</c>.</summary>
    public string FailureType { get; }

    /// <summary>
    /// The measured body the factor was derived from, i.e. the same box <c>IconManager</c> hands to
    /// <see cref="IconBottomAnchor"/> for the visible-bottom compensation. Empty unless the resolution is
    /// <see cref="IconContentScaleResolution.Measured"/>; the sprite is still created with the canvas normalisation
    /// whenever it is empty, and the compensation is then 0.
    /// </summary>
    public IconAlphaVisibleBounds Bounds { get; }
}

/// <summary>
/// Signature of the alpha measurement: the loader hands in <see cref="IconAlphaContentProbe.MeasureVisibleBounds"/>, and a
/// test can hand in an implementation that throws, to prove the fallback.
/// </summary>
public delegate IconAlphaContentStatus IconVisibleBoundsMeasurer(byte[] png, byte alphaThreshold, out IconAlphaVisibleBounds bounds);

/// <summary>
/// Turns the visible content box of one custom icon (<see cref="IconAlphaContentProbe"/>) into the uniform scale the
/// sprite has to be drawn with, so every icon shows the same visible body at the same distance.
/// </summary>
/// <remarks>
/// The measured problem: the loader normalises the <em>canvas</em> (<see cref="IconSpriteGeometry"/>), and the shipped
/// Minecraft item icons share one 256 px canvas while their visible content is 224x224 (tool pack), 224x208 (ammo pack)
/// and 224x176 (medical pack). At the same distance that makes the medical icon look about 21% smaller than the tool
/// icon even though both canvases are identical - the difference is transparent margin, not prefab geometry (runtime
/// probe: all three normalised footprints were 96.0 units, the visible heights 84.0 / 78.0 / 66.0).
/// <para>
/// The chosen rule is a contain-fit into the box the user measured on screen at ~2 m, expressed relative to the 256 px
/// reference canvas so a 128 px or 512 px canvas gets the same treatment:
/// <c>scale = min((224/256) / (bboxWidth/maxCanvas), (176/256) / (bboxHeight/maxCanvas))</c>.
/// </para>
/// <para>
/// Consequences, all of them intentional and all of them testable:
/// </para>
/// <list type="bullet">
/// <item>the aspect ratio of the content is untouched - one isotropic factor is applied to the whole sprite, never a
/// stretch, so the PNG bytes, the texture rect and the pivot stay exactly as they are;</item>
/// <item>the three shipped item icons end up with visible heights of exactly 176/256 of the canvas
/// (tool 0.785714, ammo 0.846154, medical 1.0 - the factors the user derived from the picture);</item>
/// <item>the visible content never exceeds the reference box: at most 224/256 of the canvas in width and 176/256 in
/// height, so no icon grows past the footprint the user is already used to at 2 m;</item>
/// <item><see cref="MaximumContentScale"/> (224/176 = 1.2727) caps the enlargement of an icon whose transparent margin
/// is so large that the box would otherwise blow it up (a 32x32 blob on a 256 px canvas measures 5.5 unclamped);</item>
/// <item>an unusable input - no visible pixel, a broken PNG, an unsupported variant, a canvas that does not match the
/// box - keeps the canvas-only normalisation (<see cref="CanvasOnlyContentScale"/> = 1), i.e. today's behaviour, and
/// never produces 0, NaN or infinity;</item>
/// <item>the measurement itself is isolated in <see cref="ResolveContentScale"/>: if the decoder throws or is unavailable
/// at runtime, the factor degrades to 1 and the caller still builds the sprite, so the refinement can never cost an icon;
/// a PNG that fills its whole canvas (no transparent margin) is fitted down to the 176/256 height ratio, i.e. it becomes
/// 0.6875 times the canvas - that is the intended meaning of "fit into the reference box", not a bug;</item>
/// </list>
/// Deliberately free of UnityEngine types so the headless verification project can link and exercise it.
/// </remarks>
public static class IconContentNormalization
{
    /// <summary>Canvas edge the reference box was measured against (the shipped group icons are 256x256).</summary>
    public const float ReferenceCanvasEdge = 256f;

    /// <summary>Visible width the reference icon occupies at ~2 m, in 256 px canvas pixels.</summary>
    public const float ReferenceVisibleWidth = 224f;

    /// <summary>Visible height the reference icon occupies at ~2 m, in 256 px canvas pixels.</summary>
    public const float ReferenceVisibleHeight = 176f;

    /// <summary>Visible width as a fraction of the canvas: 224 / 256 = 0.875 (3.5 of the 4 world units).</summary>
    public const float ReferenceWidthFraction = ReferenceVisibleWidth / ReferenceCanvasEdge;

    /// <summary>Visible height as a fraction of the canvas: 176 / 256 = 0.6875 (2.75 of the 4 world units).</summary>
    public const float ReferenceHeightFraction = ReferenceVisibleHeight / ReferenceCanvasEdge;

    /// <summary>
    /// Upper bound of the factor: 224 / 176 = 1.2727. It is the largest difference inside the reference box, so no icon
    /// can be blown up more than the widest content of the reference box demands.
    /// </summary>
    public const float MaximumContentScale = ReferenceVisibleWidth / ReferenceVisibleHeight;

    /// <summary>
    /// Lower bound of the factor. A content box that fills its canvas already maps to exactly this value (the reference
    /// height fraction), so the clamp only guards against a degenerate measurement.
    /// </summary>
    public const float MinimumContentScale = ReferenceHeightFraction;

    /// <summary>Factor that keeps the canvas-only normalisation, i.e. the behaviour before content normalisation.</summary>
    public const float CanvasOnlyContentScale = 1f;

    /// <summary>Alpha threshold used for the measurement (see <see cref="IconAlphaContentProbe.DefaultAlphaThreshold"/>).</summary>
    public const byte AlphaThreshold = IconAlphaContentProbe.DefaultAlphaThreshold;

    /// <summary>
    /// Uniform scale for one icon whose visible content is <paramref name="bounds"/> on a
    /// <paramref name="canvasWidth"/> x <paramref name="canvasHeight"/> canvas. Returns <c>false</c> when the box cannot
    /// describe that canvas (empty, mismatched or not measurable), so the caller keeps the canvas normalisation instead
    /// of drawing a wrong size.
    /// </summary>
    public static bool TryGetContentScale(int canvasWidth, int canvasHeight, IconAlphaVisibleBounds bounds, out float contentScale)
    {
        contentScale = CanvasOnlyContentScale;
        if (!IconSpriteGeometry.IsUsableCanvas(canvasWidth, canvasHeight))
            return false;

        if (bounds.IsEmpty || bounds.CanvasWidth != canvasWidth || bounds.CanvasHeight != canvasHeight)
            return false;

        // Both fractions are taken against the longest canvas edge, so a square and a rectangular canvas are compared
        // in the same unit and the same PNG dropped into a 128 px or 512 px canvas gets the same factor.
        float longestEdge = Math.Max(canvasWidth, canvasHeight);
        float widthFraction = bounds.Width / longestEdge;
        float heightFraction = bounds.Height / longestEdge;
        if (!float.IsFinite(widthFraction) || !float.IsFinite(heightFraction) || widthFraction <= 0f || heightFraction <= 0f)
            return false;

        float scale = Math.Min(ReferenceWidthFraction / widthFraction, ReferenceHeightFraction / heightFraction);
        if (!float.IsFinite(scale) || scale <= 0f)
            return false;

        contentScale = Math.Clamp(scale, MinimumContentScale, MaximumContentScale);
        return true;
    }

    /// <summary>
    /// Clamps a factor into <see cref="MinimumContentScale"/>..<see cref="MaximumContentScale"/>; a non-finite or
    /// non-positive value becomes <see cref="CanvasOnlyContentScale"/> so nothing degenerate reaches a sprite.
    /// </summary>
    public static float SanitizeContentScale(float contentScale)
        => float.IsFinite(contentScale) && contentScale > 0f
            ? Math.Clamp(contentScale, MinimumContentScale, MaximumContentScale)
            : CanvasOnlyContentScale;

    /// <summary>
    /// World size of the visible content of a <paramref name="canvasWidth"/> x <paramref name="canvasHeight"/> canvas
    /// icon (alpha box <paramref name="bounds"/>) once <see cref="IconSpriteGeometry"/> applied
    /// <paramref name="contentScale"/>. Used by the verification project to prove that every icon lands inside the
    /// reference box and that its content ratio is preserved.
    /// </summary>
    public static bool TryGetVisibleWorldSize(int canvasWidth, int canvasHeight, IconAlphaVisibleBounds bounds, float contentScale, out float visibleWidth, out float visibleHeight)
    {
        visibleWidth = 0f;
        visibleHeight = 0f;
        if (bounds.IsEmpty || canvasWidth <= 0 || canvasHeight <= 0)
            return false;

        if (!IconSpriteGeometry.TryGetWorldSize(canvasWidth, canvasHeight, contentScale, out float worldWidth, out float worldHeight))
            return false;

        visibleWidth = worldWidth * bounds.Width / canvasWidth;
        visibleHeight = worldHeight * bounds.Height / canvasHeight;
        return float.IsFinite(visibleWidth) && float.IsFinite(visibleHeight) && visibleWidth > 0f && visibleHeight > 0f;
    }

    /// <summary>
    /// Resolves the content factor for one icon and never throws. The measurement runs inside its own try/catch, so a
    /// decoder that is unavailable at runtime (for example <c>System.IO.Compression</c> missing or failing on a trimmed /
    /// IL2CPP runtime), a corrupt stream or any other exception only degrades the factor to
    /// <see cref="CanvasOnlyContentScale"/>: the caller still creates the sprite with the canvas normalisation, so losing
    /// the refinement can never cost the icon (which would silently fall back to the game's own sprite).
    /// </summary>
    public static IconContentScaleOutcome ResolveContentScale(int canvasWidth, int canvasHeight, byte[] png, IconVisibleBoundsMeasurer measure)
    {
        if (measure == null)
            return new IconContentScaleOutcome(CanvasOnlyContentScale, IconContentScaleResolution.MeasurementFailed, "no measurer");

        IconAlphaVisibleBounds bounds = default;
        IconAlphaContentStatus status;
        try
        {
            status = measure(png, AlphaThreshold, out bounds);
        }
        catch (Exception ex)
        {
            // Deliberately swallowed: the visible-body fit is an optional refinement, never a precondition for the sprite.
            return new IconContentScaleOutcome(CanvasOnlyContentScale, IconContentScaleResolution.MeasurementFailed, ex.GetType().FullName ?? ex.GetType().Name);
        }

        switch (status)
        {
            case IconAlphaContentStatus.Measured:
                if (TryGetContentScale(canvasWidth, canvasHeight, bounds, out float contentScale))
                    return new IconContentScaleOutcome(contentScale, IconContentScaleResolution.Measured, null, bounds);

                return new IconContentScaleOutcome(CanvasOnlyContentScale, IconContentScaleResolution.CanvasMismatch, null);
            case IconAlphaContentStatus.NoVisiblePixels:
                return new IconContentScaleOutcome(CanvasOnlyContentScale, IconContentScaleResolution.NoVisiblePixels, null);
            case IconAlphaContentStatus.Unsupported:
                return new IconContentScaleOutcome(CanvasOnlyContentScale, IconContentScaleResolution.Unsupported, null);
            default:
                return new IconContentScaleOutcome(CanvasOnlyContentScale, IconContentScaleResolution.Damaged, null);
        }
    }
}
