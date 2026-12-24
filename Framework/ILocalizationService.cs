namespace Hikaria.ItemMarker.Framework;

// Framework adaptation: replaces TheArchive.Core.Localization.ILocalizationService.
// Upstream asked the service for a generic text by id (GetById).
public interface ILocalizationService
{
    string GetById(int id);
}
