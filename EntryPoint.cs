using Hikaria.ItemMarker.Framework;

namespace Hikaria.ItemMarker;

// Framework adaptation: upstream was an IArchiveModule whose Init() stored the services TheArchive
// injected (IArchiveLogger, ILocalizationService). TheArchive is gone, so the plugin performs the same
// wiring at load: the logger comes from BepInEx, the localization texts from the archived JSON that
// ships inside the assembly.
public static class EntryPoint
{
    public static void Init()
    {
        var localization = new LocalizationService();
        Features.ItemMarker.Localization = localization;
        Logs.LogInfo($"Localization: {localization.EntryCount} generic texts read from the archived JSON");
    }
}
