namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// Canvas geometry for the icon sprites this plugin creates from the files in <c>Assets/icons</c>.
/// </summary>
/// <remarks>
/// The loader builds a sprite from the PNG it just decoded. The upstream loader used one fixed 64 pixels-per-unit for
/// every file, which only keeps the world size equal while every PNG has the same canvas: a 256 px icon became 4 world
/// units while a 128 px icon became 2. This helper derives the pixels-per-unit from the canvas instead, so the longest
/// side of every custom icon maps to <see cref="ReferenceWorldExtent"/> - one value shared by the shipped 256 px
/// Minecraft group and the 128 px root icons, and by any other canvas a user drops in (512 px -> 128 ppu, 64 px -> 16).
/// That is the canvas-only normalisation; the overloads that take a <c>contentScale</c> additionally fit the visible
/// (opaque) content of the PNG into the reference box measured on screen (<see cref="IconContentNormalization"/>), so a
/// transparent margin no longer makes one icon smaller than another. The pixels-per-unit is uniform on both axes and
/// the factor is a single scalar, so a non-square PNG keeps its rectangle and aspect ratio: nothing is stretched,
/// cropped, resampled or recoloured, the PNG bytes are read-only, and the texture rectangle stays the whole texture.
/// Only the scale the sprite reports changes; the marker scale (<c>NavMarker.SetIconScale</c>) is untouched and stays
/// shared by every managed type. Game-owned fallback sprites are not affected: a missing icon still leaves the native
/// sprite on the renderer, and that sprite is never re-measured or re-created by this helper.
/// Deliberately free of UnityEngine types so the headless verification project can link and exercise it.
/// </remarks>
public static class IconSpriteGeometry
{
    /// <summary>
    /// Longest side of one custom icon sprite in Unity world units. It is the size the shipped 256 px Minecraft icon
    /// had at the old 64 pixels-per-unit (256 / 64 = 4), so the default group keeps its previous geometry.
    /// </summary>
    public const float ReferenceWorldExtent = 4f;

    /// <summary>
    /// Largest canvas edge this loader accepts (Unity's own texture limit). A bigger edge cannot come from a decodable
    /// Texture2D; if one shows up it is treated as an unreadable icon, i.e. it follows the existing skip-with-warning
    /// path instead of producing a degenerate sprite.
    /// </summary>
    public const int MaximumCanvasEdge = 16384;

    /// <summary>
    /// Pixels-per-unit for a canvas of <paramref name="width"/> x <paramref name="height"/> pixels such that the longest
    /// side is exactly <see cref="ReferenceWorldExtent"/> world units - i.e. the canvas-only normalisation. Returns
    /// <c>false</c> for a zero, negative or oversized edge, and never returns a non-finite or non-positive value.
    /// </summary>
    public static bool TryGetPixelsPerUnit(int width, int height, out float pixelsPerUnit)
        => TryGetPixelsPerUnit(width, height, 1f, out pixelsPerUnit);

    /// <summary>
    /// Pixels-per-unit for a canvas of <paramref name="width"/> x <paramref name="height"/> pixels whose visible content
    /// has to be drawn <paramref name="contentScale"/> times the canvas-only size (see
    /// <see cref="IconContentNormalization"/>). The factor is isotropic, so the canvas rectangle, its aspect ratio and the
    /// whole texture rect are unchanged - only the world size the sprite reports changes: the longest side becomes
    /// <c>ReferenceWorldExtent * contentScale</c>, which makes the visible body of a transparent icon exactly as large as
    /// the reference box. An unusable factor falls back to the canvas-only normalisation instead of a degenerate sprite,
    /// and an unusable canvas still returns <c>false</c>.
    /// </summary>
    public static bool TryGetPixelsPerUnit(int width, int height, float contentScale, out float pixelsPerUnit)
    {
        pixelsPerUnit = 0f;
        if (!IsUsableCanvas(width, height))
            return false;

        float scale = float.IsFinite(contentScale) && contentScale > 0f ? contentScale : 1f;
        float candidate = Math.Max(width, height) / (ReferenceWorldExtent * scale);
        if (!float.IsFinite(candidate) || candidate <= 0f)
            return false;

        pixelsPerUnit = candidate;
        return true;
    }

    /// <summary>
    /// World size of a <paramref name="width"/> x <paramref name="height"/> canvas sprite: the longest side is
    /// <see cref="ReferenceWorldExtent"/> and the shorter side keeps its pixel ratio (no stretching).
    /// </summary>
    public static bool TryGetWorldSize(int width, int height, out float worldWidth, out float worldHeight)
        => TryGetWorldSize(width, height, 1f, out worldWidth, out worldHeight);

    /// <summary>
    /// World size of a <paramref name="width"/> x <paramref name="height"/> canvas sprite drawn with
    /// <paramref name="contentScale"/>: the longest side is <c>ReferenceWorldExtent * contentScale</c> and the shorter side
    /// keeps its pixel ratio, so the sprite stays a rectangle of the same proportions (no stretching, no cropping).
    /// </summary>
    public static bool TryGetWorldSize(int width, int height, float contentScale, out float worldWidth, out float worldHeight)
    {
        worldWidth = 0f;
        worldHeight = 0f;
        if (!TryGetPixelsPerUnit(width, height, contentScale, out float pixelsPerUnit))
            return false;

        worldWidth = width / pixelsPerUnit;
        worldHeight = height / pixelsPerUnit;
        return float.IsFinite(worldWidth) && float.IsFinite(worldHeight) && worldWidth > 0f && worldHeight > 0f;
    }

    /// <summary>A canvas can only be turned into a sprite when both edges are positive and within the texture limit.</summary>
    public static bool IsUsableCanvas(int width, int height)
        => width > 0 && height > 0 && width <= MaximumCanvasEdge && height <= MaximumCanvasEdge;
}
