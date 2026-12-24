namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// Case-insensitive index over the PNG files of one folder. A file is reachable both as "Name.png" and as "Name",
/// so a setting written without the extension (or with a different casing) still resolves instead of silently
/// falling back. Requests that carry a path are reduced to their file name before lookup, and every resolved path is
/// verified to stay inside the indexed folder.
/// </summary>
public sealed class IconSourceIndex
{
    public const string Extension = ".png";

    private readonly Dictionary<string, string> _paths = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _files = new();

    private IconSourceIndex(string directory)
    {
        Directory = directory;
    }

    /// <summary>Absolute folder the index was built from (empty when the folder does not exist).</summary>
    public string Directory { get; }

    public int Count => _files.Count;

    public IReadOnlyList<string> Files => _files;

    public static IconSourceIndex Empty { get; } = new IconSourceIndex(string.Empty);

    public static IconSourceIndex ForDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !System.IO.Directory.Exists(directory))
            return Empty;

        string root;
        try
        {
            root = Path.GetFullPath(directory);
        }
        catch (Exception)
        {
            return Empty;
        }

        var index = new IconSourceIndex(root);
        string[] files;
        try
        {
            files = System.IO.Directory.GetFiles(root, "*" + Extension, SearchOption.TopDirectoryOnly);
        }
        catch (Exception)
        {
            return Empty;
        }

        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        foreach (string file in files)
        {
            string full = Path.GetFullPath(file);
            if (!IsInsideDirectory(root, full))
                continue;

            string key = NormalizeKey(Path.GetFileName(file));
            if (key == null)
                continue;

            index.Add(key, full);
            index.Add(key + Extension, full);
            index._files.Add(Path.GetFileName(file));
        }
        return index;
    }

    /// <summary>Trims, drops a surrounding quote pair, reduces to the file name, drops the ".png" extension.</summary>
    public static string NormalizeKey(string requestedName)
    {
        string value = requestedName?.Trim();
        if (string.IsNullOrEmpty(value))
            return null;

        value = value.Trim('"', '\'').Trim();
        if (value.Length == 0)
            return null;

        value = Path.GetFileName(value.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar));
        if (string.IsNullOrEmpty(value) || value == ".")
            return null;

        if (value.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            value = value.Substring(0, value.Length - Extension.Length);

        value = value.Trim();
        return value.Length == 0 ? null : value;
    }

    public bool TryResolve(string requestedName, out string path)
    {
        path = null;
        string key = NormalizeKey(requestedName);
        if (key == null || !_paths.TryGetValue(key, out string resolved))
            return false;

        if (!IsInsideDirectory(Directory, resolved))
            return false;

        path = resolved;
        return true;
    }

    public static bool IsInsideDirectory(string directory, string candidatePath)
    {
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(candidatePath))
            return false;

        try
        {
            string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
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

    private void Add(string key, string path)
    {
        if (key == null)
            return;

        if (!_paths.ContainsKey(key))
            _paths[key] = path;
    }
}
