namespace Hikaria.ItemMarker.Framework;

// Framework adaptation: replaces TheArchive.Core.FeaturesAPI.Feature.
// Same lifecycle surface the upstream module relied on (Init / OnGameStateChanged / OnGameDataInitialized),
// driven by BepInEx through FeatureDriver instead of TheArchive's module host.
public abstract class Feature
{
    public abstract string Name { get; }

    public static ILocalizationService Localization { get; set; }

    public virtual void Init() { }

    public virtual void OnGameStateChanged(int state) { }

    public virtual void OnGameDataInitialized() { }
}
