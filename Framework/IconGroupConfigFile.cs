namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// What the configuration file on disk says about <c>[Icons] IconGroup</c>, read from its own text instead of from a
/// bound entry. The two answers are kept apart on purpose: an existing file that simply has no such line is not the
/// same thing as a line the user left empty.
/// </summary>
public enum IconGroupConfigState : byte
{
    /// <summary>
    /// No <c>[Icons] IconGroup</c> key in the file: the file is not there, the key was deleted, the line is commented
    /// out, or the key sits in another section. Nothing is configured, so the markers keep the game's own icon.
    /// </summary>
    MissingEntry = 0,

    /// <summary>
    /// The key is in <c>[Icons]</c>. <see cref="IconGroupConfigSource.TryRead"/> returns its text as BepInEx stores it
    /// (already trimmed; an empty value is the legal icon-root mode, not a missing key).
    /// </summary>
    Present = 1
}

/// <summary>What the icon layer has to do with one load of the configuration.</summary>
public enum IconGroupConfigDecision : byte
{
    /// <summary>No file existed before this start: the freshly written template selects Helldivers2V2.</summary>
    FreshInstallDefault = 0,

    /// <summary>The file has the key: its value is the configuration (an empty value is the icon root).</summary>
    UseConfiguredValue = 1,

    /// <summary>The file exists but has no such key: nothing is configured, the markers keep the game's own icon.</summary>
    Vanilla = 2
}

/// <summary>
/// Reads <c>[Icons] IconGroup</c> out of the exact text of a BepInEx config file, using the same line grammar BepInEx's
/// own <c>ConfigFile.Reload</c> uses (trim the line, skip <c>#</c> comments, <c>[section]</c> switches the section, split
/// on the first <c>=</c>, trim both sides). Deliberately free of BepInEx types so the headless verification project can
/// run it against real files.
/// <para>
/// Why the file text and not the bound entry: a <c>ConfigFile</c> keeps a bound entry's value when the key disappears
/// from the file, so asking the entry would keep a theme the user just deleted. The text is the only authority for
/// "present" and for the value, which is what makes a deleted key fall back to the game's own icon on the next reload.
/// </para>
/// </summary>
public static class IconGroupConfigSource
{
    /// <summary>Canonical section and key (all ItemMarkerProMax settings are Chinese; machine ids are the only exception).</summary>
    public const string Section = "图标";
    public const string Key = "图标组";

    /// <summary>Legacy English section/key kept readable so existing configs keep their value.</summary>
    public const string LegacySection = "Icons";
    public const string LegacyKey = "IconGroup";

    /// <summary>Reads one section/key value out of BepInEx config text; null when the key is absent.</summary>
    public static bool TryReadEntry(string fileText, string sectionName, string keyName, out string value)
    {
        value = null;
        if (fileText == null || string.IsNullOrEmpty(sectionName) || string.IsNullOrEmpty(keyName))
            return false;

        string section = string.Empty;
        string[] lines = fileText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index].Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;

            if (line[0] == '[' && line[line.Length - 1] == ']')
            {
                section = line.Substring(1, line.Length - 2).Trim();
                continue;
            }

            int separator = line.IndexOf('=');
            if (separator <= 0)
                continue;

            string key = line.Substring(0, separator).Trim();
            if (!string.Equals(key, keyName, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!string.Equals(section, sectionName, StringComparison.OrdinalIgnoreCase))
                continue;

            value = line.Substring(separator + 1).Trim();
            return true;
        }

        return false;
    }

    /// <summary>
    /// The state of one config file text. <paramref name="fileText"/> is <c>null</c> when the file does not exist (or could
    /// not be read): that is reported as a missing entry, never as a fresh install - only the caller knows whether the file
    /// was there before it touched the configuration system. The canonical Chinese key is preferred; the legacy English
    /// <c>[Icons] IconGroup</c> key is still read so an existing user value keeps working.
    /// </summary>
    public static IconGroupConfigState TryRead(string fileText, out string value)
    {
        if (TryReadEntry(fileText, Section, Key, out value))
            return IconGroupConfigState.Present;

        if (TryReadEntry(fileText, LegacySection, LegacyKey, out value))
            return IconGroupConfigState.Present;

        value = null;
        return IconGroupConfigState.MissingEntry;
    }

    /// <summary>
    /// The one branch this build takes: a file that was not there before is a fresh install and its written template is
    /// the default group; a file that was there and carries the key uses that value; a file that was there without the
    /// key stays vanilla. Nothing is ever written for the two existing-file answers.
    /// </summary>
    public static IconGroupConfigDecision Decide(bool fileExistedBeforeLoad, IconGroupConfigState state)
    {
        if (!fileExistedBeforeLoad)
            return IconGroupConfigDecision.FreshInstallDefault;

        return state == IconGroupConfigState.Present
            ? IconGroupConfigDecision.UseConfiguredValue
            : IconGroupConfigDecision.Vanilla;
    }

    /// <summary>
    /// The value the icon layer has to honour for one decision: the file's own text, the fresh-install default group, or
    /// <c>null</c> for "nothing configured" (vanilla icons). <c>null</c> is never a configuration value here - an explicit
    /// empty value is the icon-root mode and stays an empty string.
    /// </summary>
    public static string ValueFor(IconGroupConfigDecision decision, string configuredValue, string freshInstallDefault)
    {
        switch (decision)
        {
            case IconGroupConfigDecision.FreshInstallDefault:
                return freshInstallDefault;
            case IconGroupConfigDecision.UseConfiguredValue:
                return configuredValue ?? string.Empty;
            default:
                return null;
        }
    }
}
