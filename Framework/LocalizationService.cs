using System.Reflection;
using System.Text.Json;

namespace Hikaria.ItemMarker.Framework;

// Framework adaptation: replaces TheArchive's localization service for this module.
// The archived Localization/*.json ships inside the assembly (embedded resource) and is read directly:
// no third-party localization provider and no extra file on disk.
public sealed class LocalizationService : ILocalizationService
{
    private const string ResourceMarker = "Localization.";
    private const string FallbackLanguage = "Chinese";

    private readonly Dictionary<int, Dictionary<string, string>> _genericTexts = new();

    public LocalizationService()
    {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            if (!resource.Contains(ResourceMarker, StringComparison.Ordinal))
                continue;
            using var stream = assembly.GetManifestResourceStream(resource);
            if (stream != null)
                Load(stream);
        }
    }

    /// <summary>Current language key from the archived JSON ("English", "Chinese", ...).</summary>
    public string Language { get; set; } = FallbackLanguage;

    /// <summary>Number of generic texts the running assembly could read; 3 for the archived files.</summary>
    public int EntryCount => _genericTexts.Count;

    public string GetById(int id)
    {
        if (!_genericTexts.TryGetValue(id, out var texts))
            return string.Empty;
        return Pick(texts, Language)
            ?? Pick(texts, FallbackLanguage)
            ?? Pick(texts, "English")
            ?? Pick(texts, "Comment")
            ?? string.Empty;
    }

    private static string Pick(Dictionary<string, string> texts, string key)
        => key != null && texts.TryGetValue(key, out var text) && !string.IsNullOrEmpty(text) ? text : null;

    private void Load(Stream stream)
    {
        using var document = JsonDocument.Parse(stream);
        if (!document.RootElement.TryGetProperty("GenericTexts", out var generic) || generic.ValueKind != JsonValueKind.Object)
            return;

        foreach (var entry in generic.EnumerateObject())
        {
            if (!int.TryParse(entry.Name, out var id) || entry.Value.ValueKind != JsonValueKind.Object)
                continue;

            var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (entry.Value.TryGetProperty("Data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                foreach (var language in data.EnumerateObject())
                {
                    if (language.Value.ValueKind == JsonValueKind.String)
                        texts[language.Name] = language.Value.GetString();
                }
            }
            if (entry.Value.TryGetProperty("Comment", out var comment) && comment.ValueKind == JsonValueKind.String)
                texts["Comment"] = comment.GetString();

            _genericTexts[id] = texts;
        }
    }
}
