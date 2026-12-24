namespace Hikaria.ItemMarker.Framework;

/// <summary>Why the configured group could not be used verbatim.</summary>
public enum IconGroupFallbackReason
{
    /// <summary>The configured group was used as-is.</summary>
    None,
    /// <summary>Nothing configured (null, empty, whitespace or a bare quote pair); the icon root itself is used.</summary>
    MissingConfiguration,
    /// <summary>Configured value is not a plain folder name (separators, quotes, dots...).</summary>
    IllegalName,
    /// <summary>Plain folder name, but no matching folder exists under Assets/icons.</summary>
    UnknownGroup,
    /// <summary>The effective group directory does not exist on disk.</summary>
    DirectoryMissing,
    /// <summary>
    /// The configuration file carries no <c>[Icons] IconGroup</c> key at all (it was never written, it was deleted, or it
    /// only exists in another section). Nothing is configured: no group is loaded, no default is invented and nothing is
    /// written back. This is deliberately different from <see cref="MissingConfiguration"/>, which is the legal
    /// "icon root" mode an explicit empty value selects.
    /// </summary>
    MissingConfigurationEntry
}
/// <summary>Resolved icon directory (a folder name under Assets/icons) and any configuration diagnostic.</summary>
public readonly struct IconGroupResolution
{
    public IconGroupResolution(
        string groupName,
        string directoryPath,
        bool selectionValid,
        bool available,
        bool usedFallback,
        string diagnostic,
        IconGroupFallbackReason fallbackReason,
        string requestedGroup,
        bool isRootGroup)
    {
        GroupName = groupName;
        DirectoryPath = directoryPath;
        SelectionValid = selectionValid;
        Available = available;
        UsedFallback = usedFallback;
        Diagnostic = diagnostic;
        FallbackReason = fallbackReason;
        RequestedGroup = requestedGroup;
        IsRootGroup = isRootGroup;
    }

    /// <summary>Folder name actually used; always the real on-disk casing when a folder matched.</summary>
    public string GroupName { get; }
    public string DirectoryPath { get; }
    /// <summary>True when the configuration selected something usable: an existing group folder or the icon root.</summary>
    public bool SelectionValid { get; }
    /// <summary>True when <see cref="DirectoryPath"/> exists.</summary>
    public bool Available { get; }
    /// <summary>True when the configured value was replaced by another group. Never true any more: a value that cannot be used keeps the game icons (see <see cref="Available"/>).</summary>
    public bool UsedFallback { get; }
    public string Diagnostic { get; }
    public IconGroupFallbackReason FallbackReason { get; }
    /// <summary>The raw configuration value, for logging.</summary>
    public string RequestedGroup { get; }
    /// <summary>
    /// True when nothing was configured and the icon root itself is the group, so custom icons load straight from
    /// Assets/icons instead of a folder below it.
    /// </summary>
    public bool IsRootGroup { get; }
}

/// <summary>
/// Any folder under Assets/icons is a selectable icon group: the configuration value is just the folder name.
/// Names are normalised (trim, surrounding quotes, no separators, no ".."), matched case-insensitively against the
/// folders that really exist, and the real folder name is used to build the path. The built path is always
/// verified to stay inside the icon root, so a hand-edited configuration cannot read outside Assets/icons.
/// An empty configuration (null, empty, whitespace or a bare quote pair) selects the icon root itself, so custom
/// sprites can also be dropped directly into Assets/icons.
/// When the configured group cannot be used - an unknown or illegal name, or a group folder that is not on disk -
/// nothing is substituted: the resolution is reported unavailable and every marker keeps the icon the game itself
/// assigned. Another shipped group is never loaded in its place, because that would silently show a theme the user
/// did not select.
/// </summary>
public static class IconGroupSelection
{
    /// <summary>Group a fresh configuration selects: the newest shipped Helldivers 2 icon set.</summary>
    public const string DefaultGroup = "Helldivers2V2";
    /// <summary>
    /// The shipped groups, in the order this install carries them (newest first). Only used to describe an install
    /// and to keep the shipped theme names in one place; the selection never falls back through this list any more -
    /// a configured group that cannot be used leaves the markers on the game's own icons.
    /// </summary>
    public static readonly string[] BuiltInGroups = { DefaultGroup, "Helldivers2", "Minecraft" };
    /// <summary>Label reported for the icon root itself when nothing is configured (root mode, not a folder name).</summary>
    public const string RootGroupName = "icons";

    public static IconGroupResolution Resolve(string iconsRoot, string configuredGroup)
    {
        string root = NormalizeRoot(iconsRoot);

        // No key in the configuration file (null) is not the same thing as a key left empty ("" - the icon-root mode).
        // Nothing is configured, so nothing is loaded and no default is substituted.
        if (configuredGroup == null)
            return ResolveMissingEntry(root);

        string normalized = NormalizeGroupName(configuredGroup, out IconGroupFallbackReason rejection);
        if (rejection == IconGroupFallbackReason.MissingConfiguration)
        {
            // Nothing configured (null, empty, whitespace or a bare quote pair): the icon root itself is the group, so the
            // custom PNGs dropped straight into Assets/icons are loaded instead of the sprites of a sub folder.
            return ResolveIconRoot(root, configuredGroup);
        }

        if (normalized != null)
        {
            string installed = FindInstalledGroup(root, normalized);
            if (installed != null)
            {
                string groupDirectory = Path.Combine(root, installed);
                if (IsInsideRoot(root, groupDirectory))
                {
                    bool present = Directory.Exists(groupDirectory);
                    string diagnostic = present
                        ? null
                        : $"Icon group directory '{groupDirectory}' is missing; no icon group is loaded and every marker keeps the game marker icon.";
                    return new IconGroupResolution(installed, groupDirectory, true, present, false, diagnostic,
                        present ? IconGroupFallbackReason.None : IconGroupFallbackReason.DirectoryMissing, configuredGroup, false);
                }

                rejection = IconGroupFallbackReason.IllegalName;
            }
            else
            {
                // A plain folder name this install does not ship. The folder that is really looked for is named in the
                // diagnostic; the missing default group keeps its own reason so a report can tell "the newest set was not
                // installed" from "this theme was never installed".
                rejection = string.Equals(normalized, DefaultGroup, StringComparison.OrdinalIgnoreCase)
                    ? IconGroupFallbackReason.DirectoryMissing
                    : IconGroupFallbackReason.UnknownGroup;
            }
        }

        // The configured group cannot be used (unknown, illegal or its folder is gone). Nothing is substituted: the
        // resolution is unavailable and every marker keeps the icon the game itself assigned (see IconManager).
        return ResolveUnavailable(root, configuredGroup, normalized, rejection);
    }

    /// <summary>
    /// The answer for a configuration that cannot be used: nothing is loaded, so the markers fall back to the game's own
    /// icon - never to another shipped group, never to a group that was loaded before, and never to a user folder. The
    /// returned path is the folder the configuration named (or the icon root itself when the value is not a plain folder
    /// name), and it stays inside the icon root in every case.
    /// </summary>
    private static IconGroupResolution ResolveUnavailable(
        string root,
        string configuredGroup,
        string normalized,
        IconGroupFallbackReason reason)
    {
        string label = normalized ?? string.Empty;
        string directory = normalized != null ? Path.Combine(root, normalized) : root;
        string installed = DescribeInstalled(root);
        string diagnostic = reason switch
        {
            IconGroupFallbackReason.IllegalName =>
                $"Unknown icon group '{configuredGroup}'; it is not a plain folder name (no path separators or '..'). "
                + $"No icon group is loaded and every marker keeps the game marker icon. Installed groups: {installed}.",
            IconGroupFallbackReason.DirectoryMissing =>
                $"Icon group directory '{directory}' is missing; no icon group is loaded and every marker keeps the game marker icon. "
                + $"Installed groups: {installed}.",
            _ =>
                $"Unknown icon group '{configuredGroup}'; no icon group is loaded and every marker keeps the game marker icon. "
                + $"Installed groups: {installed}.",
        };

        return new IconGroupResolution(
            label,
            directory,
            false,
            false,
            false,
            diagnostic,
            reason,
            configuredGroup,
            false);
    }

    /// <summary>
    /// The answer for a configuration file without an <c>[Icons] IconGroup</c> key: nothing is configured, so nothing is
    /// loaded and every marker keeps the icon the game itself assigned. Neither the default group nor the group of a
    /// previous load stands in, and nothing is written back to the file - filling the key in is the user's (or a fresh
    /// install's) decision, not a side effect of starting the plugin.
    /// </summary>
    private static IconGroupResolution ResolveMissingEntry(string root)
    {
        string diagnostic =
            "No [Icons] IconGroup is configured in this config file (the key is absent or commented out); no icon group is "
            + "loaded and every marker keeps the game marker icon. Add e.g. 'IconGroup = " + DefaultGroup + "' to select a shipped group.";
        return new IconGroupResolution(
            string.Empty,
            root,
            false,
            false,
            false,
            diagnostic,
            IconGroupFallbackReason.MissingConfigurationEntry,
            null,
            false);
    }

    /// <summary>
    /// Root mode: nothing was configured, so the icon root itself is the group. The PNG files directly inside
    /// Assets/icons become the custom sprite set, and the same files keep serving as the default fallback pool.
    /// </summary>
    private static IconGroupResolution ResolveIconRoot(string root, string requestedGroup)
    {
        bool present = root.Length > 0 && Directory.Exists(root);
        string diagnostic = present ? null : $"Icon root directory '{root}' is missing; no icon can be loaded from it.";
        return new IconGroupResolution(
            RootGroupName,
            root,
            true,
            present,
            false,
            diagnostic,
            present ? IconGroupFallbackReason.None : IconGroupFallbackReason.DirectoryMissing,
            requestedGroup,
            true);
    }

    /// <summary>
    /// Trim, drop surrounding quotes and reject anything that is not a plain folder name.
    /// Returns null and sets <paramref name="rejection"/> when the value cannot be used.
    /// </summary>
    public static string NormalizeGroupName(string configuredGroup, out IconGroupFallbackReason rejection)
    {
        rejection = IconGroupFallbackReason.None;
        string value = configuredGroup?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            rejection = IconGroupFallbackReason.MissingConfiguration;
            return null;
        }

        value = value.Trim('"', '\'').Trim();
        if (value.Length == 0)
        {
            rejection = IconGroupFallbackReason.MissingConfiguration;
            return null;
        }

        if (value == "." || value == ".."
            || value.Contains("..", StringComparison.Ordinal)
            || value.Contains('/') || value.Contains('\\')
            || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || value.EndsWith(".", StringComparison.Ordinal)
            || Path.IsPathRooted(value))
        {
            rejection = IconGroupFallbackReason.IllegalName;
            return null;
        }

        return value;
    }

    /// <summary>Folder names that really exist under the icon root, ordered ordinally.</summary>
    public static string[] GetInstalledGroups(string iconsRoot)
    {
        string root = NormalizeRoot(iconsRoot);
        if (root.Length == 0)
            return Array.Empty<string>();

        try
        {
            if (!Directory.Exists(root))
                return Array.Empty<string>();

            string[] directories = Directory.GetDirectories(root);
            string[] names = new string[directories.Length];
            for (int index = 0; index < directories.Length; index++)
                names[index] = Path.GetFileName(directories[index]);
            Array.Sort(names, StringComparer.OrdinalIgnoreCase);
            return names;
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>True when <paramref name="candidatePath"/> resolves to a child of the icon root (traversal guard).</summary>
    public static bool IsInsideRoot(string iconsRoot, string candidatePath)
    {
        if (string.IsNullOrWhiteSpace(iconsRoot) || string.IsNullOrWhiteSpace(candidatePath))
            return false;

        try
        {
            string root = Path.GetFullPath(iconsRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string candidate = Path.GetFullPath(candidatePath);
            if (candidate.Length <= root.Length)
                return false;

            if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return false;

            char boundary = candidate[root.Length];
            return boundary == Path.DirectorySeparatorChar || boundary == Path.AltDirectorySeparatorChar;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string FindInstalledGroup(string root, string normalizedName)
    {
        foreach (string installed in GetInstalledGroups(root))
        {
            if (string.Equals(installed, normalizedName, StringComparison.OrdinalIgnoreCase))
                return installed;
        }
        return null;
    }

    private static string NormalizeRoot(string iconsRoot)
    {
        if (string.IsNullOrWhiteSpace(iconsRoot))
            return string.Empty;

        try
        {
            return Path.GetFullPath(iconsRoot);
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static string DescribeInstalled(string root)
    {
        string installed = root.Length == 0 ? string.Empty : string.Join(", ", GetInstalledGroups(root));
        return installed.Length == 0 ? "<none>" : installed;
    }

}
