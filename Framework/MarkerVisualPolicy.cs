namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// Appearance policy for the nav markers this plugin owns. Two configured multipliers are layered on top of the
/// values the markers already carry:
/// <list type="bullet">
/// <item>opacity: applied per marker to its own normal / aim (ADS) alpha, so the two baselines keep their upstream
/// difference (<c>m_markerAlpha</c> 0.9, <c>m_markerAlphaADS</c> 0.4);</item>
/// <item>icon size: applied to one shared baseline (<see cref="UnifiedIconScaleBaseline"/>) that every marker type
/// uses, so all eight managed types are handed the same scale input. The custom sprites are made comparable as well:
/// <see cref="IconSpriteGeometry"/> gives every icon this mod loads the same 4-unit longest side (256 px -> 64 ppu,
/// 128 px -> 32 ppu, non-square by its longest edge), so a canvas difference can no longer split their sizes. What is
/// still unmeasured is the other half: the seven facility types keep game-owned sprites, whose style children carry
/// their own local scale chains (45 / 50 / 54 / 60) on top of sprites that already differ in pixels-per-unit
/// (2.0 / 1.28 / 1.0 units), and six of those styles are Sliced (<c>drawMode 1</c>, size 120, zero border) so their
/// rendered extent can only be read from the live renderer. The game's distance scaling also lives in IL2CPP code that
/// is not inspectable here. Cross-style equality is therefore not implemented and not proven; the title compensation in
/// <see cref="MarkerTitleGeometry"/> keeps the title out of the picture.
/// </list>
/// The baselines are read-only inputs and are never written back, so re-applying a multiplier can never compound.
/// Deliberately free of UnityEngine types so the headless verification project can link and exercise it.
/// </summary>
public static class MarkerVisualPolicy
{
    /// <summary><c>[Markers] OpacityMultiplier</c> default: markers start slightly more transparent than the baseline.</summary>
    public const float DefaultOpacityMultiplier = 0.80f;
    public const float MinimumOpacityMultiplier = 0.00f;
    public const float MaximumOpacityMultiplier = 1.00f;

    /// <summary><c>[Markers] IconScaleMultiplier</c> default: markers start slightly smaller than the baseline.</summary>
    public const float DefaultIconScaleMultiplier = 0.85f;
    public const float MinimumIconScaleMultiplier = 0.25f;
    public const float MaximumIconScaleMultiplier = 2.00f;

    // Only used to keep a non-finite baseline out of the renderer; the alpha bound mirrors the field default of
    // ItemMarkerBase (m_markerAlpha = 0.9f) and never replaces a baseline that is valid.
    public const float BaselineNormalAlpha = 0.9f;

    /// <summary>
    /// The icon size every marker type starts from before the multiplier. It is deliberately shared: the eight marker
    /// classes (items, terminal, power generator, bulkhead door controller, HSU, HSU activator, security door,
    /// disinfection station) were drawn at two different sizes upstream (0.4, and 0.275 for the security door); one
    /// shared value removes that per-type split. It is the old Minecraft icon size (256 px at 64 ppu = 4 world units),
    /// so 1.0 restores that size for every type and the shipped 0.85 draws every type at 0.85x of it. Together with
    /// <see cref="IconSpriteGeometry"/> (every custom sprite is 4 units on its longest side) this makes the mod's own
    /// icons equal; see the class summary for what stays unmeasured (the game-owned facility sprites).
    /// </summary>
    public const float UnifiedIconScaleBaseline = 0.4f;

    /// <summary>Current opacity multiplier, already sanitised. Written by the main-thread drain only.</summary>
    public static float OpacityMultiplier => _opacityMultiplier;

    /// <summary>Current icon-size multiplier, already sanitised. Written by the main-thread drain only.</summary>
    public static float IconScaleMultiplier => _iconScaleMultiplier;

    /// <summary>Stores both multipliers in their safe form; the stored values drive every later marker setup/refresh.</summary>
    public static void Configure(float opacityMultiplier, float iconScaleMultiplier)
    {
        _opacityMultiplier = SanitizeOpacityMultiplier(opacityMultiplier);
        _iconScaleMultiplier = SanitizeIconScaleMultiplier(iconScaleMultiplier);
    }

    /// <summary>Back to the shipped defaults; equivalent to <c>1.0</c> only when explicitly configured.</summary>
    public static void ResetToDefaults() => Configure(DefaultOpacityMultiplier, DefaultIconScaleMultiplier);

    /// <summary>Clamps the opacity multiplier to <c>[0, 1]</c>; NaN and infinities fall back to the default.</summary>
    public static float SanitizeOpacityMultiplier(float value)
        => float.IsFinite(value) ? Math.Clamp(value, MinimumOpacityMultiplier, MaximumOpacityMultiplier) : DefaultOpacityMultiplier;

    /// <summary>Clamps the icon-size multiplier to <c>[0.25, 2]</c>; NaN and infinities fall back to the default.</summary>
    public static float SanitizeIconScaleMultiplier(float value)
        => float.IsFinite(value) ? Math.Clamp(value, MinimumIconScaleMultiplier, MaximumIconScaleMultiplier) : DefaultIconScaleMultiplier;

    /// <summary>
    /// One marker alpha (normal or ADS) scaled by <paramref name="multiplier"/>; <c>1.0</c> returns the baseline itself,
    /// so the normal / aim difference is preserved instead of being flattened.
    /// </summary>
    public static float ApplyOpacity(float baselineAlpha, float multiplier)
    {
        float baseline = float.IsFinite(baselineAlpha) ? Math.Clamp(baselineAlpha, 0f, 1f) : BaselineNormalAlpha;
        return Math.Clamp(baseline * SanitizeOpacityMultiplier(multiplier), 0f, 1f);
    }

    /// <summary>
    /// The icon size of <em>every</em> marker type for <paramref name="multiplier"/>: the shared baseline times the
    /// sanitised multiplier. There is intentionally no per-marker baseline argument - a marker cannot ask for a
    /// different size, so no type can end up at a size of its own. <c>1.0</c> yields
    /// <see cref="UnifiedIconScaleBaseline"/> exactly, and the product may fall outside the multiplier range
    /// (0.4 * 0.25 = 0.1) because the range only bounds the input.
    /// </summary>
    public static float ApplyIconScale(float multiplier)
        => UnifiedIconScaleBaseline * SanitizeIconScaleMultiplier(multiplier);

    /// <summary>Convenience for the runtime path: applies the multiplier that is currently configured.</summary>
    public static float CurrentOpacity(float baselineAlpha) => ApplyOpacity(baselineAlpha, _opacityMultiplier);

    /// <summary>Convenience for the runtime path: the shared icon size for the multiplier that is currently configured.</summary>
    public static float CurrentIconScale() => ApplyIconScale(_iconScaleMultiplier);

    // float reads/writes are atomic; the config thread writes the pending values, the host drains them on the main
    // thread, so a volatile field is enough to make the handoff visible without a lock.
    private static volatile float _opacityMultiplier = DefaultOpacityMultiplier;
    private static volatile float _iconScaleMultiplier = DefaultIconScaleMultiplier;
}
