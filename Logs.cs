using BepInEx.Logging;

namespace Hikaria.ItemMarker;

// Framework adaptation: replaces TheArchive's IArchiveLogger with the plugin's BepInEx log source.
// The call surface upstream used (Debug/Info/Warning/Error/Exception + the TheArchive-only
// Msg/Notice/Success levels) is unchanged.
internal static class Logs
{
    private static ManualLogSource _logger;

    public static void Setup(ManualLogSource logger)
    {
        _logger = logger;
    }

    public static void LogDebug(object data) => _logger?.LogDebug(data?.ToString() ?? string.Empty);

    public static void LogInfo(object data) => _logger?.LogInfo(data?.ToString() ?? string.Empty);

    public static void LogWarning(object data) => _logger?.LogWarning(data?.ToString() ?? string.Empty);

    public static void LogError(object data) => _logger?.LogError(data?.ToString() ?? string.Empty);

    public static void LogMessage(object data) => _logger?.LogInfo(data?.ToString() ?? string.Empty);

    public static void LogNotice(object data) => _logger?.LogInfo(data?.ToString() ?? string.Empty);

    public static void LogSuccess(object data) => _logger?.LogInfo(data?.ToString() ?? string.Empty);

    public static void LogException(Exception ex) => _logger?.LogError(ex);
}
