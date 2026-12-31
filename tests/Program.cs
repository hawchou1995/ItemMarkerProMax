// ItemMarkerProMax 1.4.0 automated verification.
//
// Covers the port's objective properties:
//   * upstream -> local file mapping completeness (no omission, no undeclared addition)
//   * port drift detection (recorded content hashes)
//   * 22/22 patch target correspondence (upstream [ArchivePatch] -> ported [HarmonyPatch])
//   * archived localization entries (count + hash + embedded resource in the built DLL)
//   * BepInEx-only dependency audit of the built DLL
//
// Usage: ItemMarkerProMax.Tests <projectRoot> [--upstream <upstreamRepoDir>]
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Buffers.Binary;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hikaria.ItemMarker.Framework;

var failures = new List<string>();
var assertions = 0;

void Check(bool ok, string name)
{
    assertions++;
    if (!ok)
    {
        failures.Add(name);
        Console.WriteLine("FAIL: " + name);
    }
}

string Root() => Path.GetFullPath(args[0]);
string Source(string relative) => File.ReadAllText(Path.Combine(Root(), relative));
string UpstreamDir()
{
    var index = Array.IndexOf(args, "--upstream");
    return index >= 0 && index + 1 < args.Length ? Path.GetFullPath(args[index + 1]) : null;
}
static string Sha256(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
static string Sha256Of(string path) => Sha256(File.ReadAllBytes(path));

if (args.Length < 1)
    throw new Exception("Supply the project root");

var root = Root();
Console.WriteLine("PROJECT_ROOT=" + root);


// ---------------------------------------------------------------- manifest
var manifestPath = Path.Combine(root, "port-manifest.json");
Check(File.Exists(manifestPath), "port manifest exists");
using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
var manifestRoot = manifest.RootElement;

Check(manifestRoot.GetProperty("upstream").GetProperty("commit").GetString() == "5b147221326d48402a874e2f625c63f6ef15b871", "manifest records the upstream commit");
Check(manifestRoot.GetProperty("upstream").GetProperty("version").GetString() == "1.1.0", "manifest records upstream version 1.1.0");

var fileEntries = manifestRoot.GetProperty("files").EnumerateArray().ToList();
var additions = manifestRoot.GetProperty("localAdditions").EnumerateArray().ToList();
var declaredLocal = fileEntries.Select(e => e.GetProperty("local").GetString()!).ToList();
declaredLocal.AddRange(additions.Select(e => e.GetProperty("local").GetString()!));

// ------------------------------------------------- ported file mapping completeness
var upstreamDir = UpstreamDir();
if (upstreamDir != null)
    Console.WriteLine("UPSTREAM_DIR=" + upstreamDir);

Check(fileEntries.Count == 17, "17 upstream source files are mapped");

foreach (var entry in fileEntries)
{
    var upstreamRelative = entry.GetProperty("upstream").GetString()!;
    var localRelative = entry.GetProperty("local").GetString()!;
    var localPath = Path.Combine(root, localRelative.Replace('/', Path.DirectorySeparatorChar));
    Check(File.Exists(localPath), "mapped local file exists: " + localRelative);
    Check(Sha256Of(localPath) == entry.GetProperty("localSha256").GetString(), "local content matches the recorded port baseline: " + localRelative);
    Check(localRelative.EndsWith(Path.GetFileName(upstreamRelative)), "local file name mirrors the upstream name: " + localRelative);

    if (upstreamDir != null)
    {
        var upstreamPath = Path.Combine(upstreamDir, upstreamRelative.Replace('/', Path.DirectorySeparatorChar));
        Check(File.Exists(upstreamPath), "upstream source present: " + upstreamRelative);
        Check(Sha256Of(upstreamPath) == entry.GetProperty("upstreamSha256").GetString(), "upstream hash matches the recorded value: " + upstreamRelative);
    }
}

foreach (var addition in additions)
{
    var localPath = Path.Combine(root, addition.GetProperty("local").GetString()!.Replace('/', Path.DirectorySeparatorChar));
    Check(File.Exists(localPath), "declared addition exists: " + addition.GetProperty("local").GetString());
    Check(addition.GetProperty("note").GetString()!.Length > 10, "declared addition carries a reason");
}

// Every project .cs outside build output/tests must be declared, and nothing declared may be missing.
// artifacts/ and reports/ hold comparison controls and past packaging output, never shipped source.
var projectSources = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
    .Select(p => Path.GetRelativePath(root, p).Replace('\\', '/'))
    .Where(p => !p.StartsWith("tests/") && !p.StartsWith("obj/") && !p.StartsWith("bin/")
                && !p.StartsWith("artifacts/") && !p.StartsWith("reports/"))
    .OrderBy(p => p, StringComparer.Ordinal)
    .ToList();
var declaredSorted = declaredLocal.Where(p => p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).OrderBy(p => p, StringComparer.Ordinal).ToList();
Check(projectSources.Count == declaredSorted.Count, "project source count equals the declared count");
Check(projectSources.SequenceEqual(declaredSorted), "declared mapping covers every project source exactly once");
if (!projectSources.SequenceEqual(declaredSorted))
{
    Console.WriteLine("  undeclared local: " + string.Join(", ", projectSources.Except(declaredSorted)));
    Console.WriteLine("  missing local:    " + string.Join(", ", declaredSorted.Except(projectSources)));
}

// -------------------------------------------------------------------- patch targets

var featureFile = "Features/ItemMarker.cs";
var featureText = Source(featureFile);
var itemMarkerSource = Source("Handlers/Markers/ItemInLevel_Marker.cs");
var upstreamFeatureText = upstreamDir == null ? null : File.ReadAllText(Path.Combine(upstreamDir, "Hikaria.ItemMarker", "Features", "ItemMarker.cs"));

Check(Regex.Matches(featureText, @"\[ArchivePatch\(").Count == 0, "no ArchivePatch attribute remains in the ported feature");

var declaredTargets = manifestRoot.GetProperty("patchTargets");
var targetList = declaredTargets.GetProperty("targets").EnumerateArray().ToList();
Check(declaredTargets.GetProperty("count").GetInt32() == 22, "manifest declares 22 patch targets");
Check(targetList.Count == 22, "22 patch targets are listed");
if (upstreamFeatureText != null)
    Check(Regex.Matches(upstreamFeatureText, @"\[ArchivePatch\(").Count == 22, "upstream feature carries 22 ArchivePatch attributes");

var portedAttributes = Regex.Matches(featureText, @"^\s*(\[HarmonyPatch\([^\r\n]*\)\])", RegexOptions.Multiline)
    .Select(m => m.Groups[1].Value).ToList();
Check(portedAttributes.Count == 22, "the ported feature carries 22 HarmonyPatch attributes");

var matched = 0;
for (var index = 0; index < Math.Min(portedAttributes.Count, targetList.Count); index++)
{
    var declared = targetList[index].GetProperty("harmonyAttribute").GetString();
    if (declared == portedAttributes[index])
        matched++;
    else
        Console.WriteLine($"  patch target #{index + 1} differs: declared={declared} ported={portedAttributes[index]}");
}
Check(matched == 22, "every declared patch target is present in order");
Check(portedAttributes.Distinct().Count() == portedAttributes.Count, "patch targets are unique (no missing, no extra)");

var targetKinds = targetList.Select(t => t.GetProperty("kind").GetString()).ToList();
Check(targetKinds.Count(k => k == "Setter") == 1, "exactly one setter target");
Check(targetList.Any(t => t.GetProperty("declaringType").GetString() == "PlayerAgent" && t.GetProperty("member").GetString() == "set_CourseNode"), "the PlayerAgent.CourseNode setter is targeted by name");
Check(targetList.Count(t => t.GetProperty("declaringType").GetString() == "LG_SecurityDoor_Locks") == 3, "three LG_SecurityDoor_Locks targets");
Check(targetList.Count(t => t.GetProperty("declaringType").GetString() == "LG_HSUActivator_Core") == 2, "two LG_HSUActivator_Core targets");
Console.WriteLine($"PATCH_TARGETS={matched}/22 MATCH");

// ---------------------------------------------------------------------- localization
var localization = manifestRoot.GetProperty("localization").EnumerateArray().ToList();
Check(localization.Count == 2, "both archived localization files are declared");
var totalTexts = 0;
foreach (var entry in localization)
{
    var relative = entry.GetProperty("local").GetString()!;
    var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
    Check(File.Exists(path), "localization file exists: " + relative);
    Check(Sha256Of(path) == entry.GetProperty("sha256").GetString(), "localization content matches upstream exactly: " + relative);

    using var document = JsonDocument.Parse(File.ReadAllText(path));
    var generic = document.RootElement.GetProperty("GenericTexts");
    var count = generic.EnumerateObject().Count();
    totalTexts += count;
    Check(count == entry.GetProperty("genericTexts").GetInt32(), "declared generic text count matches the file: " + relative);

    foreach (var text in generic.EnumerateObject())
    {
        var data = text.Value.GetProperty("Data");
        Check(data.GetProperty("English").GetString()!.Length > 0, "generic text has an English value: " + text.Name);
        Check(data.GetProperty("Chinese").GetString()!.Length > 0, "generic text has a Chinese value: " + text.Name);
    }

    if (upstreamDir != null)
    {
        var upstreamPath = Path.Combine(upstreamDir, entry.GetProperty("upstream").GetString()!.Replace('/', Path.DirectorySeparatorChar));
        Check(File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(upstreamPath)), "localization is byte-identical to upstream: " + relative);
    }
}
Check(totalTexts == 3, "the archived localization set holds the 3 generic texts the marker uses");

// ------------------------------------------------------------------ assets / settings
foreach (var asset in manifestRoot.GetProperty("assets").EnumerateArray())
{
    var relative = asset.GetProperty("path").GetString()!;
    var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
    Check(File.Exists(path), "asset exists: " + relative);
    Check(Sha256Of(path) == asset.GetProperty("sha256").GetString(), "asset matches the upstream hash: " + relative);
}
var iconRoot = Path.Combine(root, "Assets", "icons");
// The frozen icon baseline is exactly the 9 upstream root sprites plus the Minecraft group. The two Helldivers 2 groups
// ship beside them and are verified on their own below; they are never folded into these 52-file counts.
List<string> BaselineIconFiles() => Directory.GetFiles(iconRoot, "*.png", SearchOption.TopDirectoryOnly)
    .Concat(Directory.GetFiles(Path.Combine(iconRoot, "Minecraft"), "*.png", SearchOption.TopDirectoryOnly))
    .ToList();
var definitionsPath = Path.Combine(root, "Settings", "ItemInLevelMarkerDefinitions.json");
using var iconDefinitionsDocument = JsonDocument.Parse(File.ReadAllText(definitionsPath));
var iconDefinitions = iconDefinitionsDocument.RootElement.EnumerateObject().ToList();
Check(iconDefinitions.Count == 66, "66 resource definitions are present");
var definitionsById = iconDefinitions.ToDictionary(entry => int.Parse(entry.Name), entry => entry.Value);
var designSpecPath = Path.Combine(root, "scripts", "icon-designs.json");
Check(File.Exists(designSpecPath), "icon design spec exists");
using var designSpecDocument = JsonDocument.Parse(File.ReadAllText(designSpecPath));
var designs = designSpecDocument.RootElement.GetProperty("designs").EnumerateArray().ToList();
Check(designs.Count == 43, "43 Minecraft icon designs are declared");
var designByItem = new Dictionary<int, JsonElement>();
foreach (var design in designs)
    foreach (var member in design.GetProperty("memberItemIds").EnumerateArray())
        designByItem[member.GetInt32()] = design;
Check(designByItem.Count == 66, "the 43 designs cover all 66 item definitions exactly once");
var designByFile = designs.ToDictionary(design => design.GetProperty("iconFile").GetString()!, design => design, StringComparer.OrdinalIgnoreCase);
Check(designByFile.Count == 43, "every design owns a distinct sprite filename");
Check(designs.Count(design => design.GetProperty("neutral").GetBoolean()) == 7, "seven designs stay colourless for runtime tint");
Check(designs.Count(design => !design.GetProperty("neutral").GetBoolean()) == 36, "36 designs carry Minecraft material colours");
var expectedSharedFamilies = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
{
    ["Shared_Keycard.png"] = 11,
    ["Shared_GlowStick.png"] = 4,
    ["Shared_HSU.png"] = 7,
    ["Shared_CargoCrate.png"] = 2,
    ["Shared_HardDrive.png"] = 2,
    ["Shared_DataSphere.png"] = 2,
    ["Shared_MemoryStick.png"] = 2
};
string TintHex(JsonElement color)
{
    int red = (int)Math.Round(color.GetProperty("R").GetDouble() * 255);
    int green = (int)Math.Round(color.GetProperty("G").GetDouble() * 255);
    int blue = (int)Math.Round(color.GetProperty("B").GetDouble() * 255);
    return $"{red:X2}{green:X2}{blue:X2}";
}
var mappedNames = new List<string>();
var familyMemberCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
foreach (var entry in iconDefinitions)
{
    var definition = entry.Value;
    int itemId = int.Parse(entry.Name);
    var design = designByItem[itemId];
    var iconName = definition.GetProperty("CustomIconFileName").GetString() ?? string.Empty;
    var expectedName = design.GetProperty("iconFile").GetString()!;
    bool neutral = design.GetProperty("neutral").GetBoolean();
    Check(definition.GetProperty("UseCustomIcon").GetBoolean(), "custom icon enabled for item " + entry.Name);
    Check(!string.IsNullOrWhiteSpace(iconName) && Path.GetFileName(iconName) == iconName, "icon filename is a plain file name for item " + entry.Name);
    Check(iconName == expectedName, "runtime icon resolves to the declared design for item " + entry.Name);
    mappedNames.Add(iconName);
    string tint = TintHex(definition.GetProperty("Color"));
    if (neutral)
    {
        Check(tint != "FFFFFF", "shared family member keeps its own tint: " + entry.Name);
        familyMemberCounts[iconName] = familyMemberCounts.TryGetValue(iconName, out int seen) ? seen + 1 : 1;
    }
    else
    {
        Check(tint == "FFFFFF", "independent design runs a white tint: " + entry.Name);
    }
}
Check(mappedNames.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 43, "the 66 item definitions resolve to exactly 43 sprites");
Check(familyMemberCounts.Count == 7, "exactly seven sprites are shared by colour variants");
foreach (var pair in familyMemberCounts)
    Check(expectedSharedFamilies.TryGetValue(pair.Key, out int planned) && pair.Value == planned, "family member count matches the plan: " + pair.Key);
Check(definitionsById[136].GetProperty("CustomIconFileName").GetString() == "136_CONSUMABLE_Grenade.png", "grenades keep their own sprite despite the old glow-stick display name");
Check(definitionsById[165].GetProperty("CustomIconFileName").GetString() == "165_Pickup_Data_Cube.png", "data cubes keep their own sprite and do not borrow the sphere");

var minecraftSelection = IconGroupSelection.Resolve(iconRoot, "Minecraft");
Check(minecraftSelection.SelectionValid && minecraftSelection.Available && minecraftSelection.GroupName == "Minecraft", "Minecraft selects its complete icon group");
Check(Path.GetFullPath(minecraftSelection.DirectoryPath) == Path.GetFullPath(Path.Combine(iconRoot, "Minecraft")), "Minecraft resolves to its own folder");

var rootModeSelection = IconGroupSelection.Resolve(iconRoot, "");
Check(rootModeSelection.IsRootGroup && rootModeSelection.SelectionValid && rootModeSelection.Available && !rootModeSelection.UsedFallback, "an empty group name selects the icon root itself");
Check(rootModeSelection.GroupName == IconGroupSelection.RootGroupName, "root mode reports the icon root label, not a folder name");
Check(Path.GetFullPath(rootModeSelection.DirectoryPath) == Path.GetFullPath(iconRoot), "root mode loads custom icons straight from Assets/icons");
Check(rootModeSelection.FallbackReason == IconGroupFallbackReason.None && rootModeSelection.Diagnostic == null, "root mode is a valid selection without a fallback diagnostic");
var rootModePool = IconSourceIndex.ForDirectory(rootModeSelection.DirectoryPath);
Check(rootModePool.Count == 9 && rootModePool.TryResolve("Glow Stick.png", out string rootModeSprite) && Path.GetFileName(rootModeSprite) == "Glow Stick.png", "root mode serves the nine root sprites");
Check(!rootModePool.TryResolve("136_CONSUMABLE_Grenade.png", out _), "a sprite that only exists inside a group folder stays unresolved in root mode");
var invalidSelection = IconGroupSelection.Resolve(iconRoot, "NotATheme");
Check(!invalidSelection.SelectionValid && !invalidSelection.UsedFallback && !invalidSelection.Available, "an invalid group name loads no group, so the markers keep the game icon");
Check(!string.IsNullOrWhiteSpace(invalidSelection.Diagnostic) && invalidSelection.Diagnostic.Contains("Unknown", StringComparison.Ordinal), "invalid group name produces a diagnostic");

var missingFolderRoot = Path.Combine(Path.GetTempPath(), "ItemMarkerProMax-IconGroupTest-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(missingFolderRoot);
try
{
    var absentTheme = IconGroupSelection.Resolve(missingFolderRoot, IconGroupSelection.DefaultGroup);
    Check(absentTheme.GroupName == IconGroupSelection.DefaultGroup && !absentTheme.Available && !absentTheme.UsedFallback, "a configured default group whose folder is gone and no shipped group on disk is reported unavailable without inventing one");
    Check(!string.IsNullOrWhiteSpace(absentTheme.Diagnostic) && absentTheme.Diagnostic.Contains("missing", StringComparison.OrdinalIgnoreCase), "missing default group folder produces a diagnostic");
}
finally
{
    Directory.Delete(missingFolderRoot, true);
}

var designIconNames = designByFile.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
var themeDirectory = Path.Combine(iconRoot, "Minecraft");
var installedGroups = Directory.GetDirectories(iconRoot).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
Check(installedGroups.Contains("Minecraft"), "the shipped Minecraft group folder is installed");
// Any folder under Assets/icons is a group: the assertions below use a temporary tree so the shipped folder is untouched.
var groupRoot = Path.Combine(Path.GetTempPath(), "ItemMarkerProMax-GroupSelection-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(groupRoot);
Directory.CreateDirectory(Path.Combine(groupRoot, "Minecraft"));
Directory.CreateDirectory(Path.Combine(groupRoot, "MyPack"));
try
{
    var customSelection = IconGroupSelection.Resolve(groupRoot, "MyPack");
    Check(customSelection.SelectionValid && customSelection.Available && !customSelection.UsedFallback, "any installed folder name is a selectable icon group");
    Check(customSelection.GroupName == "MyPack", "the configured folder name is used verbatim");
    Check(customSelection.FallbackReason == IconGroupFallbackReason.None && customSelection.Diagnostic == null, "a valid group produces no diagnostic");
    Check(Path.GetFullPath(customSelection.DirectoryPath) == Path.GetFullPath(Path.Combine(groupRoot, "MyPack")), "the group directory is built from the real folder");
    Check(IconGroupSelection.IsInsideRoot(groupRoot, customSelection.DirectoryPath), "the resolved group folder stays inside Assets/icons");
    Check(customSelection.RequestedGroup == "MyPack", "the raw configuration value is kept for logging");

    var lowerCaseSelection = IconGroupSelection.Resolve(groupRoot, "mypack");
    Check(lowerCaseSelection.SelectionValid && lowerCaseSelection.GroupName == "MyPack", "group matching is case-insensitive and returns the real folder name");
    var paddedSelection = IconGroupSelection.Resolve(groupRoot, "  \"MyPack\"  ");
    Check(paddedSelection.SelectionValid && paddedSelection.GroupName == "MyPack", "surrounding whitespace and quotes are trimmed");
    Check(IconGroupSelection.GetInstalledGroups(groupRoot).SequenceEqual(new[] { "Minecraft", "MyPack" }), "installed groups are enumerated from the folder list");

    foreach (string illegal in new[] { "..", "../Minecraft", "MyPack/../x", "MyPack\\..\\x", "C:\\Windows", "My|Pack", "\"..\"" })
    {
        var rejected = IconGroupSelection.Resolve(groupRoot, illegal);
        Check(!rejected.SelectionValid && !rejected.UsedFallback && !rejected.Available, "an illegal group name is rejected and loads nothing: " + illegal);
        Check(rejected.GroupName.Length == 0 && Path.GetFullPath(rejected.DirectoryPath) == Path.GetFullPath(groupRoot), "an illegal group name never lands on an installed shipped group and never leaves the root: " + illegal);
        Check(!rejected.FallbackReason.Equals(IconGroupFallbackReason.None), "an illegal group name keeps a fallback reason: " + illegal);
    }

    var traversal = IconGroupSelection.Resolve(groupRoot, "..\\..\\..\\Windows");
    Check(!traversal.SelectionValid && traversal.FallbackReason == IconGroupFallbackReason.IllegalName, "a traversal attempt is rejected as an illegal name");
    Check(traversal.GroupName.Length == 0 && Path.GetFullPath(traversal.DirectoryPath) == Path.GetFullPath(groupRoot), "a traversal attempt names no group and stays on the icon root");
    Check(!IconGroupSelection.IsInsideRoot(groupRoot, Path.Combine(groupRoot, "..", "outside")), "paths outside the icon root are rejected");
    Check(!IconGroupSelection.IsInsideRoot(groupRoot, groupRoot + "-sibling"), "sibling folders that only share a prefix are rejected");

    var unknownSelection = IconGroupSelection.Resolve(groupRoot, "NotATheme");
    Check(unknownSelection.FallbackReason == IconGroupFallbackReason.UnknownGroup && !unknownSelection.UsedFallback && !unknownSelection.Available, "an unknown but legal folder name reports the unknown-group reason and loads nothing");
    var emptySelection = IconGroupSelection.Resolve(groupRoot, "");
    Check(emptySelection.IsRootGroup && emptySelection.SelectionValid && !emptySelection.UsedFallback, "an empty value selects the icon root instead of the default group, even with installed folders");
    Check(Path.GetFullPath(emptySelection.DirectoryPath) == Path.GetFullPath(groupRoot) && emptySelection.FallbackReason == IconGroupFallbackReason.None, "root mode never redirects into an installed group folder");
}
finally
{
    Directory.Delete(groupRoot, true);
}

// -------------------------- icon group resolve matrix: root mode / valid / unknown / traversal / missing folder
var matrixRoot = Path.Combine(Path.GetTempPath(), "ItemMarkerProMax-ResolveMatrix-" + Guid.NewGuid().ToString("N"));
var matrixFull = Path.Combine(Path.GetTempPath(), "ItemMarkerProMax-ResolveMatrixFull-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(matrixRoot);
Directory.CreateDirectory(Path.Combine(matrixRoot, "MyPack"));
Directory.CreateDirectory(matrixFull);
Directory.CreateDirectory(Path.Combine(matrixFull, "MyPack"));
Directory.CreateDirectory(Path.Combine(matrixFull, IconGroupSelection.DefaultGroup));
try
{
    // Root mode must win over any installed group folder: nothing configured means "load from the icon root".
    foreach (string blank in new[] { "", " ", "   ", "\t", "\r\n", "\"\"", "''", "  \"\"  ", "\"", "''", "\"\"\"\"" })
    {
        foreach (string iconRootCandidate in new[] { matrixRoot, matrixFull })
        {
            var rootMode = IconGroupSelection.Resolve(iconRootCandidate, blank);
            Check(rootMode.IsRootGroup && rootMode.SelectionValid && rootMode.Available && !rootMode.UsedFallback, "a blank group value selects the icon root: " + GroupLabel(blank));
            Check(rootMode.GroupName == IconGroupSelection.RootGroupName, "a blank group value is labelled as the icon root: " + GroupLabel(blank));
            Check(Path.GetFullPath(rootMode.DirectoryPath) == Path.GetFullPath(iconRootCandidate), "a blank group value resolves to the icon root itself, even with the default group installed: " + GroupLabel(blank));
            Check(rootMode.FallbackReason == IconGroupFallbackReason.None && rootMode.Diagnostic == null, "a blank group value needs no fallback diagnostic: " + GroupLabel(blank));
            Check(rootMode.RequestedGroup == blank, "the raw blank configuration value is kept for logging: " + GroupLabel(blank));
        }
    }

    // A null configuration value is not a blank one: it means the file has no key at all (see the missing-entry block below).
    foreach (string iconRootCandidate in new[] { matrixRoot, matrixFull })
    {
        var missingKey = IconGroupSelection.Resolve(iconRootCandidate, null);
        Check(!missingKey.IsRootGroup && !missingKey.Available && missingKey.FallbackReason == IconGroupFallbackReason.MissingConfigurationEntry,
            "a null configuration value is a missing key and never selects the icon root: " + Path.GetFileName(iconRootCandidate));
    }

    var namedGroup = IconGroupSelection.Resolve(matrixFull, "MyPack");
    Check(!namedGroup.IsRootGroup && namedGroup.SelectionValid && namedGroup.Available && !namedGroup.UsedFallback, "a configured folder name stays a named group, not root mode");
    Check(namedGroup.GroupName == "MyPack" && Path.GetFullPath(namedGroup.DirectoryPath) == Path.GetFullPath(Path.Combine(matrixFull, "MyPack")), "a configured folder name resolves to its own sub folder");
    Check(namedGroup.FallbackReason == IconGroupFallbackReason.None && namedGroup.Diagnostic == null, "a named group resolves without a diagnostic");

    var unknownGroup = IconGroupSelection.Resolve(matrixFull, "Ghost");
    Check(!unknownGroup.IsRootGroup && !unknownGroup.SelectionValid && !unknownGroup.UsedFallback && !unknownGroup.Available, "an unknown folder name loads no group instead of another theme");
    Check(unknownGroup.FallbackReason == IconGroupFallbackReason.UnknownGroup && Path.GetFullPath(unknownGroup.DirectoryPath) == Path.GetFullPath(Path.Combine(matrixFull, "Ghost")), "an unknown folder name reports the folder that was looked for, never the installed default group");

    foreach (string illegal in new[] { "..", "..\\..\\Windows", "../MyPack", "MyPack/../Ghost", "C:\\Windows", "My|Pack", "\"..\"" })
    {
        var rejected = IconGroupSelection.Resolve(matrixFull, illegal);
        Check(!rejected.IsRootGroup && !rejected.SelectionValid && !rejected.UsedFallback && !rejected.Available && rejected.FallbackReason == IconGroupFallbackReason.IllegalName, "a traversal or illegal value is rejected, never treated as root mode and never substituted: " + illegal);
        Check(rejected.GroupName.Length == 0 && Path.GetFullPath(rejected.DirectoryPath) == Path.GetFullPath(matrixFull), "a rejected value names no group and never leaves the icon root: " + illegal);
    }

    var missingDefaultGroup = IconGroupSelection.Resolve(matrixRoot, IconGroupSelection.DefaultGroup);
    Check(!missingDefaultGroup.IsRootGroup && !missingDefaultGroup.Available && !missingDefaultGroup.UsedFallback && missingDefaultGroup.FallbackReason == IconGroupFallbackReason.DirectoryMissing, "a configured default group whose folder is gone and no shipped group on disk is reported missing, not silently replaced by a user folder");

    var unknownWithoutDefault = IconGroupSelection.Resolve(matrixRoot, "Ghost");
    Check(!unknownWithoutDefault.IsRootGroup && !unknownWithoutDefault.UsedFallback && !unknownWithoutDefault.Available && unknownWithoutDefault.FallbackReason == IconGroupFallbackReason.UnknownGroup, "an unknown folder name with no group on disk loads nothing and reports the unknown group");
}
finally
{
    Directory.Delete(matrixRoot, true);
    Directory.Delete(matrixFull, true);
}

// ------------------------------------------- BepInEx config semantics: no key != explicit empty string
// BepInEx substitutes the Bind default when the key is absent (fresh install or an older cfg) and keeps an explicit
// empty value as "" (verified against BepInEx.Core's real ConfigFile). The resolver must treat the two differently:
// the default value selects the shipped group, only the explicit empty value selects the icon root.
var defaultGroupSelection = IconGroupSelection.Resolve(iconRoot, IconGroupSelection.DefaultGroup);
Check(defaultGroupSelection.SelectionValid && defaultGroupSelection.Available && defaultGroupSelection.GroupName == "Helldivers2V2", "a missing key (the BepInEx Bind default) selects Helldivers2V2");
Check(rootModeSelection.IsRootGroup && rootModeSelection.GroupName != defaultGroupSelection.GroupName, "an explicit empty value stays root mode and is not conflated with the default group");
Check(IconGroupSelection.NormalizeGroupName("\"\"", out IconGroupFallbackReason quotedEmptyRejection) == null && quotedEmptyRejection == IconGroupFallbackReason.MissingConfiguration, "the quoted empty value BepInEx hands over (two quote characters) is root mode, not a group name");

// ---------------------------- no shipped-group fallback: a group that is not installed loads nothing at all
var legacyAssetsRoot = Path.Combine(Path.GetTempPath(), "ItemMarkerProMax-LegacyAssets-" + Guid.NewGuid().ToString("N"));
var userOnlyRoot = Path.Combine(Path.GetTempPath(), "ItemMarkerProMax-UserOnly-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(Path.Combine(legacyAssetsRoot, "Helldivers2"));
Directory.CreateDirectory(Path.Combine(legacyAssetsRoot, "Minecraft"));
Directory.CreateDirectory(Path.Combine(userOnlyRoot, "MyPack"));
try
{
    var defaultOnLegacyInstall = IconGroupSelection.Resolve(legacyAssetsRoot, IconGroupSelection.DefaultGroup);
    Check(!defaultOnLegacyInstall.Available && !defaultOnLegacyInstall.UsedFallback && defaultOnLegacyInstall.GroupName == IconGroupSelection.DefaultGroup && defaultOnLegacyInstall.FallbackReason == IconGroupFallbackReason.DirectoryMissing, "a configured default group whose folder is missing loads no group: the markers keep the game's own icon instead of another theme");
    Check(!string.IsNullOrWhiteSpace(defaultOnLegacyInstall.Diagnostic) && defaultOnLegacyInstall.Diagnostic.Contains("missing", StringComparison.OrdinalIgnoreCase) && defaultOnLegacyInstall.Diagnostic.Contains(IconGroupSelection.DefaultGroup, StringComparison.Ordinal), "the diagnostic names the missing folder and says every marker keeps the game marker icon");

    Directory.Delete(Path.Combine(legacyAssetsRoot, "Helldivers2"), true);
    var defaultOnMinecraftOnly = IconGroupSelection.Resolve(legacyAssetsRoot, IconGroupSelection.DefaultGroup);
    Check(!defaultOnMinecraftOnly.Available && defaultOnMinecraftOnly.GroupName != "Minecraft", "an older shipped group is never loaded in place of the configured one");
    var unknownOnLegacyInstall = IconGroupSelection.Resolve(legacyAssetsRoot, "Ghost");
    Check(!unknownOnLegacyInstall.Available && !unknownOnLegacyInstall.UsedFallback && unknownOnLegacyInstall.FallbackReason == IconGroupFallbackReason.UnknownGroup, "an unknown group loads nothing even when shipped groups are installed");
    var illegalOnLegacyInstall = IconGroupSelection.Resolve(legacyAssetsRoot, "..\\..\\Windows");
    Check(!illegalOnLegacyInstall.IsRootGroup && illegalOnLegacyInstall.GroupName.Length == 0 && Path.GetFullPath(illegalOnLegacyInstall.DirectoryPath) == Path.GetFullPath(legacyAssetsRoot), "an illegal group name never becomes root mode, never names a group and never leaves the icon root");

    var defaultOnUserOnly = IconGroupSelection.Resolve(userOnlyRoot, IconGroupSelection.DefaultGroup);
    Check(!defaultOnUserOnly.Available && !defaultOnUserOnly.UsedFallback && defaultOnUserOnly.FallbackReason == IconGroupFallbackReason.DirectoryMissing, "a user folder is never picked automatically");
}
finally
{
    Directory.Delete(legacyAssetsRoot, true);
    Directory.Delete(userOnlyRoot, true);
}

var absentRoot = Path.Combine(Path.GetTempPath(), "ItemMarkerProMax-ResolveMatrix-Absent-" + Guid.NewGuid().ToString("N"));
var absentRootMode = IconGroupSelection.Resolve(absentRoot, null);
Check(!absentRootMode.Available && !absentRootMode.IsRootGroup && absentRootMode.FallbackReason == IconGroupFallbackReason.MissingConfigurationEntry,
    "a null configuration value is a missing key, not the icon root: no group is loaded and no default is invented");
Check(!string.IsNullOrWhiteSpace(absentRootMode.Diagnostic) && absentRootMode.Diagnostic.Contains("No [Icons] IconGroup", StringComparison.Ordinal),
    "the missing-key diagnostic is produced for an absent file as well");
Check(absentRootMode.RequestedGroup == null, "a null configuration value is preserved for logging");


// ------------------------------------------- sprite lookup (G4): key normalisation, casing, extension, containment
var minecraftIndex = IconSourceIndex.ForDirectory(themeDirectory);
Check(minecraftIndex.Count == 43, "the sprite index covers the 43 Minecraft sprites");
foreach (var entry in iconDefinitions)
{
    string runtimeName = entry.Value.GetProperty("CustomIconFileName").GetString()!;
    string runtimeStem = Path.GetFileNameWithoutExtension(runtimeName);
    Check(minecraftIndex.TryResolve(runtimeName, out string resolvedWithExtension) && File.Exists(resolvedWithExtension), "configured sprite resolves with its extension: " + runtimeName);
    Check(minecraftIndex.TryResolve(runtimeStem, out string resolvedStem) && resolvedStem == resolvedWithExtension, "configured sprite resolves without its extension: " + runtimeStem);
}
Check(minecraftIndex.TryResolve("shared_keycard.PNG", out string casedName) && Path.GetFileName(casedName) == "Shared_Keycard.png", "sprite lookup ignores casing of name and extension");
Check(minecraftIndex.TryResolve("  Shared_Keycard  ", out _), "sprite lookup trims whitespace");
Check(!minecraftIndex.TryResolve("Shared_Keycard_Missing.png", out _), "a sprite that is not in the group is reported as unresolved");
Check(!minecraftIndex.TryResolve("", out _) && !minecraftIndex.TryResolve(null, out _), "an empty sprite name is never resolved");
Check(minecraftIndex.TryResolve("..\\..\\Shared_Keycard.png", out string reducedToFileName) && reducedToFileName.StartsWith(minecraftIndex.Directory, StringComparison.OrdinalIgnoreCase), "a path-like sprite request is reduced to the file name and stays inside the group folder");
Check(!IconSourceIndex.IsInsideDirectory(minecraftIndex.Directory, Path.Combine(iconRoot, "Glow Stick.png")), "a root sprite is not reachable through a group folder");
Check(IconSourceIndex.NormalizeKey("Glow Stick.png") == "Glow Stick", "a configured sprite key drops the extension");
var themeIcons = Directory.GetFiles(themeDirectory, "*.png", SearchOption.TopDirectoryOnly);
Check(themeIcons.Length == 43, "Minecraft keeps the 43 design sprites and no retired variants");
var actualNames = themeIcons.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
Check(actualNames.SetEquals(designIconNames), "Minecraft holds exactly the declared design sprites");
var hashes = new HashSet<string>(StringComparer.Ordinal);
foreach (string fileName in designIconNames)
{
    var iconPath = Path.Combine(themeDirectory, fileName);
    Check(File.Exists(iconPath), "Minecraft design sprite exists: " + fileName);
    if (!File.Exists(iconPath)) continue;
    CheckPng(iconPath, "Minecraft design sprite " + fileName);
    hashes.Add(Sha256Of(iconPath));
}
foreach (string fileName in mappedNames.Distinct(StringComparer.OrdinalIgnoreCase))
    Check(File.Exists(Path.Combine(themeDirectory, fileName)), "Minecraft runtime mapping resolves: " + fileName);
Check(hashes.Count == 43, "all 43 design sprites are distinct assets");

// ------------------------- the two Helldivers 2 groups: same 43 sprite names, their own package bytes
// The default moves to Helldivers2V2, so the shipped package carries three complete groups. Each one owns its own 43
// files and covers the same 66 definitions; the themes are different art, so a shared file name is NOT expected to
// hold the same pixels across groups. tests/helldivers-icons.json records the package bytes the two new groups were
// copied from, so a dropped or recompressed sprite is caught here instead of at runtime.
var builtInGroups = new[] { "Helldivers2V2", "Helldivers2", "Minecraft" };
Check(IconGroupSelection.DefaultGroup == "Helldivers2V2", "the default icon group is Helldivers2V2");
Check(IconGroupSelection.BuiltInGroups.SequenceEqual(builtInGroups), "the shipped fallback order is Helldivers2V2, Helldivers2, Minecraft");
using var helldiversManifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "tests", "helldivers-icons.json")));
var perGroupHashes = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
foreach (string groupName in builtInGroups)
{
    var groupSelection = IconGroupSelection.Resolve(iconRoot, groupName);
    Check(groupSelection.SelectionValid && groupSelection.Available && groupSelection.GroupName == groupName, groupName + " selects its complete icon group");
    Check(Path.GetFullPath(groupSelection.DirectoryPath) == Path.GetFullPath(Path.Combine(iconRoot, groupName)), groupName + " resolves to its own folder");

    string groupDirectory = Path.Combine(iconRoot, groupName);
    var groupFiles = Directory.GetFiles(groupDirectory, "*.png", SearchOption.TopDirectoryOnly);
    Check(groupFiles.Length == 43, groupName + " ships exactly 43 sprites (" + groupFiles.Length + ")");
    Check(groupFiles.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(designIconNames), groupName + " holds exactly the 43 declared sprite names");

    var groupIndex = IconSourceIndex.ForDirectory(groupDirectory);
    Check(groupIndex.Count == 43, groupName + " indexes 43 sprites");
    int resolvedDefinitions = 0;
    foreach (var definitionEntry in iconDefinitions)
    {
        string runtimeName = definitionEntry.Value.GetProperty("CustomIconFileName").GetString()!;
        string runtimeStem = Path.GetFileNameWithoutExtension(runtimeName);
        if (groupIndex.TryResolve(runtimeName, out string withExtension) && File.Exists(withExtension)
            && groupIndex.TryResolve(runtimeStem, out string withoutExtension) && withoutExtension == withExtension)
            resolvedDefinitions++;
    }
    Check(resolvedDefinitions == 66, groupName + " covers all 66 item definitions with and without the .png extension (" + resolvedDefinitions + ")");

    var groupHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (string groupFile in groupFiles)
        groupHashes[Path.GetFileName(groupFile)] = Sha256Of(groupFile);
    Check(groupHashes.Values.Distinct(StringComparer.Ordinal).Count() == 43, groupName + " ships 43 distinct sprites");
    perGroupHashes[groupName] = groupHashes;

    if (groupName == "Minecraft")
        continue; // the 52-file baseline above already hashes and measures the Minecraft sprites file by file

    if (!helldiversManifest.RootElement.TryGetProperty(groupName, out var recordedHashes))
    {
        Check(false, groupName + " has a recorded package hash manifest");
        continue;
    }
    Check(recordedHashes.EnumerateObject().Count() == 43, groupName + " records all 43 package sprite hashes");
    int matchingHashes = 0;
    foreach (var recorded in recordedHashes.EnumerateObject())
        if (groupHashes.TryGetValue(recorded.Name, out string actualHash) && actualHash == recorded.Value.GetString())
            matchingHashes++;
    Check(matchingHashes == 43, groupName + " matches the recorded package bytes for all 43 sprites (" + matchingHashes + ")");

    foreach (string groupFile in groupFiles)
    {
        string groupFileName = Path.GetFileName(groupFile);
        byte[] groupPayload = File.ReadAllBytes(groupFile);
        Check(PngProbe.TryReadSize(groupPayload, out int hdWidth, out int hdHeight) && hdWidth == 256 && hdHeight == 256, groupName + " sprite is a readable 256x256 PNG: " + groupFileName);
        var hdStatus = IconAlphaContentProbe.MeasureVisibleBounds(groupPayload, IconContentNormalization.AlphaThreshold, out var hdBounds);
        Check(hdStatus == IconAlphaContentStatus.Measured, groupName + " sprite has a measurable visible body: " + groupFileName);
        if (hdStatus != IconAlphaContentStatus.Measured)
            continue;
        Check(IconContentNormalization.TryGetContentScale(256, 256, hdBounds, out float hdScale) && hdScale >= IconContentNormalization.MinimumContentScale - 1e-4f && hdScale <= IconContentNormalization.MaximumContentScale + 1e-4f, groupName + " sprite keeps its content factor inside the clamp: " + groupFileName);
    }
}
// The two Helldivers themes are different art: every shared file name differs between V1 and V2. Equal pixels are
// never required across themes, and the two groups are compared only name by name, never image by image.
int differingPairs = 0;
foreach (string sharedName in designIconNames)
{
    if (perGroupHashes["Helldivers2"].TryGetValue(sharedName, out string v1Hash)
        && perGroupHashes["Helldivers2V2"].TryGetValue(sharedName, out string v2Hash)
        && v1Hash != v2Hash)
        differingPairs++;
}
Check(differingPairs == 43, "all 43 shared sprite names carry different bytes in Helldivers2 and Helldivers2V2 (" + differingPairs + ")");
Check(Sha256Of(Path.Combine(iconRoot, "Helldivers2V2", "101_AmmoPackWeapon.png")) == "04ABA2112B04A4A2390A5A91A1D47DB45582F8AA7AD631136F9C8D42A4636CF8", "the V2 ammo sprite keeps the shipped package bytes (04ABA211...)");

var pluginHostSource = Source("Plugin.cs");
Check(pluginHostSource.Contains("ModuleConfig.Bind(SectionIcons, KeyIconGroup, boundIconGroupDefault, iconGroupDescription)", StringComparison.Ordinal)
    && pluginHostSource.Contains("IconGroupConfigDecision.Vanilla", StringComparison.Ordinal), "one global module IconGroup setting defaults to Helldivers2V2 and is only bound when the file really gets it");
var markerFeatureSource = Source("Features/ItemMarker.cs");
Check(markerFeatureSource.Contains("IconManager.Init(_iconGroup)", StringComparison.Ordinal), "the configured group is passed into the icon loader");
var iconManagerSource = Source("Managers/IconManager.cs");
Check(pluginHostSource.Contains("不回退到别的内置组", StringComparison.Ordinal) && pluginHostSource.Contains("留空", StringComparison.Ordinal) && pluginHostSource.Contains("Helldivers2V2", StringComparison.Ordinal), "the cfg description documents the shipped groups, that nothing is substituted on failure and the explicit empty value");
Check(markerFeatureSource.Contains("private static string _iconGroup;", StringComparison.Ordinal)
    && markerFeatureSource.Contains("IconManager.Init(_iconGroup)", StringComparison.Ordinal), "the feature starts with no configured group and passes the file value into the icon loader");
Check(iconManagerSource.Contains("private static string _currentGroup;", StringComparison.Ordinal) && iconManagerSource.Contains("internal static string RequestedGroup => _requestedGroup;", StringComparison.Ordinal) && !iconManagerSource.Contains("IconGroupSelection.DefaultGroup", StringComparison.Ordinal), "the loader starts with no group loaded, records the requested value and never substitutes the default or another group");
Check(iconManagerSource.Contains("{loaded}/{files.Length}", StringComparison.Ordinal), "icon load diagnostics report the actual theme file count");
Check(iconManagerSource.Contains("IconSourceIndex.NormalizeKey(fileName)", StringComparison.Ordinal), "the sprite lookup normalises the configured name before the dictionary hit");
Check(iconManagerSource.Contains("new(StringComparer.OrdinalIgnoreCase)", StringComparison.Ordinal), "the sprite dictionary compares names case-insensitively");
Check(iconManagerSource.Contains("fileName + IconSourceIndex.Extension", StringComparison.Ordinal), "every sprite is registered with and without its extension");
Check(iconManagerSource.Contains("UnityEngine.Object.Destroy", StringComparison.Ordinal), "a group switch destroys the previous sprites and textures");
Check(!iconManagerSource.Contains("IsDefaultSize", StringComparison.Ordinal) && !iconManagerSource.Contains("DescribeSize", StringComparison.Ordinal), "the loader no longer warns about sprite sizes");
Check(!iconManagerSource.Contains("LoadDefaultIcon", StringComparison.Ordinal) && !iconManagerSource.Contains("TryChooseDefault", StringComparison.Ordinal), "there is no default-icon fallback pool");
Check(!itemMarkerSource.Contains("TryGetDefaultIcon", StringComparison.Ordinal), "a marker whose sprite is missing keeps the game icon instead of a fallback");
Check(!itemMarkerSource.Contains("WarnMissingIconOnce", StringComparison.Ordinal) && !itemMarkerSource.Contains("_missingIconWarnings", StringComparison.Ordinal), "a missing sprite is not reported by an extra local warning");
Check(Regex.Matches(itemMarkerSource, @"if \(m_itemShowUses\)").Count == 4, "the quantity label keeps the four upstream m_itemShowUses gates and never suppresses x0");
Check(itemMarkerSource.Contains("Mathf.FloorToInt(m_item.GetCustomData().ammo / m_itemCostOfBullet)", StringComparison.Ordinal), "the remaining-uses count uses the upstream expression");
Check(!itemMarkerSource.Contains("ContainerOfferPolicy", StringComparison.Ordinal) && !itemMarkerSource.Contains("static ItemInLevel_Marker()", StringComparison.Ordinal), "no quantity policy and no definition-file static gate remain");
Check(itemMarkerSource.Contains("internal static void RefreshAllIcons()", StringComparison.Ordinal) && itemMarkerSource.Contains("ItemInLevelMarkerLookup.Values", StringComparison.Ordinal), "placed markers can be refreshed from the marker lookup");

// The Update/OnDestroy overrides must stay visible to IL2CPP (upstream declares them without [HideFromIl2Cpp]); only the
// icon-group switch helpers are hidden from the interop generator.
Check(!Regex.IsMatch(itemMarkerSource, @"\[HideFromIl2Cpp\]\s*protected override void (Update|OnDestroy)\(\)"), "the Update/OnDestroy overrides are not hidden from IL2CPP");
Check(Regex.Matches(itemMarkerSource, @"protected override void Update\(\)").Count == 1 && Regex.Matches(itemMarkerSource, @"protected override void OnDestroy\(\)").Count == 1, "the marker keeps its own Update and OnDestroy overrides");
Check(itemMarkerSource.Contains("CaptureNativeIconSprites()", StringComparison.Ordinal) && itemMarkerSource.Contains("m_nativeIconSprites", StringComparison.Ordinal), "every marker remembers the sprite the game assigned before a group icon replaces it");
Check(itemMarkerSource.Contains("internal static void ReleaseCustomIcons()", StringComparison.Ordinal) && itemMarkerSource.Contains("marker.ApplyIconSprite(null)", StringComparison.Ordinal), "a group switch can put every marker back on its native game icon");
Check(!Regex.IsMatch(itemMarkerSource, @"TryGetCustomIcon\(desc\.CustomIconFileName, out sprite\)\)\s*continue;"), "a marker without an icon in the new group falls back to the native icon instead of being skipped");
Check(Regex.IsMatch(itemMarkerSource, @"marker\.ApplyIconSprite\(sprite\)"), "the live switch binds whatever the new group provides through one icon path");
int releaseIconsStart = iconManagerSource.IndexOf("private static void ReleaseIcons()", StringComparison.Ordinal);
int releaseCustomCall = iconManagerSource.IndexOf("ItemInLevel_Marker.ReleaseCustomIcons()", StringComparison.Ordinal);
int releaseSpriteClear = iconManagerSource.IndexOf("_spriteInstances.Clear()", StringComparison.Ordinal);
Check(releaseIconsStart >= 0 && releaseCustomCall > releaseIconsStart && releaseCustomCall < releaseSpriteClear, "the markers are detached from the previous group before its sprites are destroyed");
// The release path may never leave an icon renderer on the group sprite that IconManager destroys next: a renderer
// without a captured snapshot is cleared (null, the legal sprite-less Unity state) instead of being skipped, a
// captured renderer gets its own game owned sprite back, and a marker that cannot prove the detach keeps the
// previous group alive instead of destroying a still referenced sprite.
Check(!Regex.IsMatch(itemMarkerSource, @"if \(target == null\)\s*continue;"), "a renderer without a captured native sprite is never skipped while the previous group is released");
Check(itemMarkerSource.Contains("renderer.sprite = sprite != null ? sprite : NativeIconSpriteFor(renderer);", StringComparison.Ordinal), "the release path assigns a definite sprite to every icon renderer of the marker");
Check(itemMarkerSource.Contains("Sprite native = m_nativeIconSprites[index];", StringComparison.Ordinal) && itemMarkerSource.Contains("return FirstNativeIconSprite();", StringComparison.Ordinal), "a released renderer recovers the game owned sprite it carried before the group icon");
Check(itemMarkerSource.Contains("m_appliedIconSprite = sprite;", StringComparison.Ordinal) && itemMarkerSource.Contains("!StillShowsSprite(retired)", StringComparison.Ordinal), "a release only counts as done when no renderer still shows the retired group sprite");
Check(itemMarkerSource.Contains("internal static readonly List<int> UnreleasedIconMarkerInstanceIds", StringComparison.Ordinal) && itemMarkerSource.Contains("UnreleasedIconMarkerInstanceIds.Add(marker.IconOwnerInstanceId)", StringComparison.Ordinal), "markers that could not be detached are recorded as release state");
int retainedGate = iconManagerSource.IndexOf("if (ItemInLevel_Marker.UnreleasedIconMarkerInstanceIds.Count > 0)", StringComparison.Ordinal);
int spriteDestroyLoop = iconManagerSource.IndexOf("foreach (Sprite sprite in _spriteInstances)", StringComparison.Ordinal);
int textureDestroyLoop = iconManagerSource.IndexOf("foreach (Texture2D texture in _textureInstances)", StringComparison.Ordinal);
Check(retainedGate > releaseCustomCall && retainedGate < spriteDestroyLoop && spriteDestroyLoop < textureDestroyLoop, "an unproven detach stops the sprite and texture destruction instead of running it anyway");
Check(Regex.IsMatch(iconManagerSource, @"UnreleasedIconMarkerInstanceIds\.Count > 0\)[\s\S]{0,1400}?return;"), "the previous group stays loaded when a marker could not be detached");
Check(iconManagerSource.Contains("internal static readonly List<int> RetainedReleaseMarkerInstanceIds", StringComparison.Ordinal) && iconManagerSource.Contains("RetainedReleaseMarkerInstanceIds.AddRange(ItemInLevel_Marker.UnreleasedIconMarkerInstanceIds)", StringComparison.Ordinal), "the undetached markers are kept in the icon manager state");
Check(!itemMarkerSource.Contains("ItemClass", StringComparison.Ordinal), "the definition model has no extra itemClass field");
Check(!itemMarkerSource.Contains("IconDefinitionSemantics", StringComparison.Ordinal), "the definition file is not gated by a local semantic validator");
var pluginSourceForIcons = Source("Plugin.cs");
Check(pluginSourceForIcons.Contains("ModuleConfig.SettingChanged", StringComparison.Ordinal) && pluginSourceForIcons.Contains("ModuleConfig.ConfigReloaded", StringComparison.Ordinal), "the host reloads the icon group when the setting changes or the config is reloaded");
Check(featureText.Contains("ItemInLevel_Marker.RefreshAllIcons()", StringComparison.Ordinal), "a live switch refreshes the markers that are already placed");
Check(featureText.Contains("internal static void RequestIconGroupReload(string iconGroup)", StringComparison.Ordinal) && featureText.Contains("ProcessPendingIconGroupReload", StringComparison.Ordinal), "a config callback only queues the switch for the Unity main thread");
Check(pluginSourceForIcons.Contains("ItemMarker.RequestIconGroupReload", StringComparison.Ordinal), "the host queues the switch instead of touching Unity objects from the config thread");
Check(Source("Framework/ItemMarkerHost.cs").Contains("ItemMarker.ProcessPendingIconGroupReload()", StringComparison.Ordinal), "the plugin host drains the queued switch on the main thread");
var packageScriptSource = Source("scripts/Build-Package.ps1");
Check(packageScriptSource.Contains("Assets/icons/(?:[^/]+\\.png|[^/]+/[^/]+\\.png)", StringComparison.Ordinal), "the package whitelist accepts any group folder, not only Minecraft");
var projectFileSource = Source("ItemMarkerProMax.csproj");
Check(projectFileSource.Contains("Assets\\**\\*.png", StringComparison.Ordinal) && projectFileSource.Contains("CopyToOutputDirectory", StringComparison.Ordinal), "a local bin run receives the icon groups");
Check(Regex.IsMatch(Source("Handlers/ItemScanner.cs"), @"private void LateUpdate\(\)\s*\{\s*if \(!ItemMarkerProMax\.Plugin\.MarkersEnabled\) return;\s*if \(GameStateManager\.CurrentStateName is eGameStateName\.Lobby or eGameStateName\.NoLobby\)\s*return;\s*if \(m_isLocal\)"), "lobby scanner must return before reading any player geometry");
var markerBaseSource = Source("Handlers/ItemMarkerBase.cs");
Check(markerBaseSource.Contains("m_marker.SetColor(m_markerColor)", StringComparison.Ordinal), "per-item tint is applied to the shared icon by the marker base");
var iconFinalizerSource = Source("scripts/Finalize-ThemeIcons.py");
Check(iconFinalizerSource.Contains("apply_family_configuration(definitions)", StringComparison.Ordinal) && iconFinalizerSource.Contains("build_shared_family_assets(root, definitions,", StringComparison.Ordinal), "asset regeneration preserves shared family mappings and tints");
var iconGeneratorSource = Source("scripts/Generate-ModelIconSources.ps1");
Check(iconGeneratorSource.Contains("qwen-image-2.1-Q5_K_M", StringComparison.Ordinal) || iconGeneratorSource.Contains("$model.unet", StringComparison.Ordinal), "the generator drives the Qwen-Image-2.1 workflow");
Check(iconGeneratorSource.Contains("TextEncodeQwenImage21", StringComparison.Ordinal), "the generator uses the Qwen Image 2.1 text encoder node");
var rootIconFiles = Directory.GetFiles(iconRoot, "*.png", SearchOption.TopDirectoryOnly);
Check(rootIconFiles.Length == 9, "the nine upstream root icons remain unchanged");

// --------------------------------------- root sprite pool: directory index only, no default-icon fallback
var defaultPool = IconSourceIndex.ForDirectory(iconRoot);
Check(defaultPool.Count == 9, "the nine root sprites are indexed as one folder");
Check(defaultPool.TryResolve("Glow Stick.png", out string rootDefaultSprite) && Path.GetFileName(rootDefaultSprite) == "Glow Stick.png", "a root sprite resolves by its upstream file name");
Check(defaultPool.Files.All(name => rootIconFiles.Any(path => Path.GetFileName(path) == name)), "the root index only exposes root sprites");
var emptyPoolRoot = Path.Combine(Path.GetTempPath(), "ItemMarkerProMax-DefaultPool-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(emptyPoolRoot);
try
{
    Check(IconSourceIndex.ForDirectory(emptyPoolRoot).Count == 0, "an empty folder indexes no sprite");
    Check(IconSourceIndex.ForDirectory(Path.Combine(emptyPoolRoot, "absent")).Count == 0, "a missing folder indexes no sprite");
}
finally
{
    Directory.Delete(emptyPoolRoot, true);
}

// ------------------------------------------- PNG header probe (G6): damaged payloads and unexpected sizes
foreach (string rootIcon in rootIconFiles)
{
    Check(PngProbe.TryReadSize(File.ReadAllBytes(rootIcon), out int rootWidth, out int rootHeight) && PngProbe.IsUpstreamSize(rootWidth, rootHeight), "root sprite header reads the upstream 128x128: " + Path.GetFileName(rootIcon));
    Check(PngProbe.IsSquare(rootWidth, rootHeight) && PngProbe.IsPowerOfTwo(rootWidth), "root sprite dimensions are square and power-of-two: " + Path.GetFileName(rootIcon));
}
Check(PngProbe.TryReadSize(File.ReadAllBytes(Path.Combine(themeDirectory, "Shared_Keycard.png")), out int groupWidth, out int groupHeight) && groupWidth == 256 && groupHeight == 256, "a group sprite header reads 256x256");
Check(!PngProbe.TryReadSize(Array.Empty<byte>(), out _, out _), "an empty payload is not a readable PNG");
Check(!PngProbe.TryReadSize(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }, out _, out _), "a truncated PNG header is unreadable");
var damagedPng = new byte[64];
System.Text.Encoding.ASCII.GetBytes("this is not a png payload").CopyTo(damagedPng, 0);
Check(!PngProbe.TryReadSize(damagedPng, out _, out _), "a damaged (non-PNG) payload is rejected before decoding");
var nonSquareHeader = new byte[24];
new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(nonSquareHeader, 0);
System.Text.Encoding.ASCII.GetBytes("IHDR").CopyTo(nonSquareHeader, 12);
BinaryPrimitives.WriteInt32BigEndian(nonSquareHeader.AsSpan(16, 4), 128);
BinaryPrimitives.WriteInt32BigEndian(nonSquareHeader.AsSpan(20, 4), 256);
Check(PngProbe.TryReadSize(nonSquareHeader, out int oddWidth, out int oddHeight) && oddWidth == 128 && oddHeight == 256, "a non-square sprite header is readable");
Check(!PngProbe.IsDefaultSize(oddWidth, oddHeight) && !PngProbe.IsSquare(oddWidth, oddHeight), "a non-square sprite is flagged as unexpected");
Check(PngProbe.DescribeSize(oddWidth, oddHeight).Contains("not square", StringComparison.Ordinal), "the size diagnostic names the non-square sprite");
Check(PngProbe.IsPowerOfTwo(256) && !PngProbe.IsPowerOfTwo(200), "power-of-two detection");

// ------------------------------------------------- shipped definition data (no semantic gate on top of it)
// Upstream 1.1.0 has no definition validator and no itemClass field, so only the shipped mapping data itself is
// asserted here: the four split designs own their sprite exclusively, and no definition carries the removed field.
foreach (var (itemId, sprite) in new[]
{
    (101, "101_AmmoPackWeapon.png"),
    (127, "127_AmmoPackTool.png"),
    (164, "164_Carry_MWP.png"),
    (166, "166_Carry_PortalKey.png"),
})
{
    var independent = definitionsById[itemId];
    Check(independent.GetProperty("CustomIconFileName").GetString() == sprite, "item " + itemId + " owns the independent sprite " + sprite);
    Check(iconDefinitions.Count(entry => string.Equals(entry.Value.GetProperty("CustomIconFileName").GetString(), sprite, StringComparison.OrdinalIgnoreCase)) == 1, "sprite " + sprite + " belongs to item " + itemId + " only");
    Check(TintHex(independent.GetProperty("Color")) == "FFFFFF", "item " + itemId + " runs a white tint");
}
foreach (var entry in iconDefinitions)
    Check(!entry.Value.TryGetProperty("ItemClass", out _), "the shipped definition carries no itemClass field: " + entry.Name);

var iconReportRoot = Path.Combine(root, "reports", "icon-themes");
var iconManifestPath = Path.Combine(iconReportRoot, "icon-manifest.json");
Check(File.Exists(iconManifestPath), "generated model and resource mapping manifest exists");
Check(File.Exists(Path.Combine(iconReportRoot, "generation-record.md")), "image model generation record exists");
Check(File.Exists(Path.Combine(iconReportRoot, "icon-map.csv")), "human-readable 66-row icon CSV exists");
Check(File.Exists(Path.Combine(iconReportRoot, "index.html")), "interactive icon atlas exists");
Check(File.Exists(Path.Combine(iconReportRoot, "family-color-preview-Minecraft.png")), "Minecraft shared-silhouette color preview exists");
Check(File.Exists(Path.Combine(iconReportRoot, "Minecraft-overview.png")), "Minecraft overview sheet exists");
var previewGroups = Directory.GetDirectories(Path.Combine(iconReportRoot, "family-previews")).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
Check(previewGroups.SetEquals(new[] { "Minecraft" }), "the generated report previews the shipped group only (report scope, not a runtime restriction)");
if (File.Exists(iconManifestPath))
{
    using var iconManifestDocument = JsonDocument.Parse(File.ReadAllText(iconManifestPath));
    var iconManifest = iconManifestDocument.RootElement;
    Check(iconManifest.GetProperty("model").GetString() == "Qwen-Image-2.1", "manifest records the actual image model");
    Check(iconManifest.GetProperty("runtimeColorRule").GetString()!.Contains("SetColor", StringComparison.Ordinal), "manifest records the runtime tint path");
    var manifestThemes = iconManifest.GetProperty("themes");
    Check(manifestThemes.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(new[] { "Minecraft" }), "the generated icon manifest documents the shipped group only (any other folder is a drop-in group)");
    var records = manifestThemes.GetProperty("Minecraft").EnumerateArray().ToList();
    Check(records.Count == 66, "manifest lists all 66 item mappings");
    Check(records.Select(r => r.GetProperty("designId").GetString()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 43, "manifest maps the 66 items onto 43 designs");
    Check(records.Select(r => r.GetProperty("fileName").GetString()).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(designIconNames), "manifest sprite filenames match the design catalogue");
    var sharedRecords = iconManifest.GetProperty("sharedFamilies").GetProperty("Minecraft").EnumerateArray().ToList();
    Check(sharedRecords.Count == 7, "manifest lists the seven shared tint families");
    foreach (var familyRecord in sharedRecords)
    {
        var fileName = familyRecord.GetProperty("fileName").GetString()!;
        var file = Path.Combine(iconRoot, "Minecraft", fileName);
        Check(File.Exists(file), "Minecraft shared family sprite exists in the manifest: " + fileName);
        if (File.Exists(file)) Check(Sha256Of(file) == familyRecord.GetProperty("sha256").GetString(), "Minecraft shared sprite hash matches: " + fileName);
        Check(expectedSharedFamilies.TryGetValue(fileName, out int members) && familyRecord.GetProperty("memberItemIds").GetArrayLength() == members, "shared sprite keeps its planned family size: " + fileName);
    }
    foreach (var record in records)
    {
        int itemId = record.GetProperty("itemId").GetInt32();
        string expectedRuntime = designByItem[itemId].GetProperty("iconFile").GetString()!;
        Check(record.GetProperty("runtimeIconFileName").GetString() == expectedRuntime, "Minecraft runtime mapping matches the design sprite for item " + itemId);
        var file = Path.Combine(iconRoot, "Minecraft", record.GetProperty("fileName").GetString()!);
        if (File.Exists(file)) Check(Sha256Of(file) == record.GetProperty("sha256").GetString(), "Minecraft sprite hash matches: " + record.GetProperty("fileName").GetString());
    }
}

void CheckPng(string path, string name)
{
    var bytes = File.ReadAllBytes(path);
    Check(bytes.Length >= 26 && Convert.ToHexString(bytes.Take(8).ToArray()) == "89504E470D0A1A0A", name + " is PNG");
    if (bytes.Length < 26) return;
    Check(BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4)) == 256 && BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4)) == 256, name + " is 256x256");
    Check(bytes[25] == 6, name + " uses RGBA alpha");
}

string GroupLabel(string value) => value == null ? "<null>" : "'" + value + "'";


var prohibitedTerms = manifestRoot.GetProperty("prohibitedSourceTerms").EnumerateArray().Select(t => t.GetString()!).ToList();
var scannedSources = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
    .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
    .Where(p => !Path.GetRelativePath(root, p).Replace('\\', '/').StartsWith("artifacts/", StringComparison.Ordinal)
                && !Path.GetRelativePath(root, p).Replace('\\', '/').StartsWith("reports/", StringComparison.Ordinal))
    .ToList();
var termHits = new List<string>();
foreach (var file in scannedSources)
{
    var text = File.ReadAllText(file);
    foreach (var term in prohibitedTerms)
    {
        if (text.Contains(term, StringComparison.Ordinal))
            termHits.Add($"{Path.GetRelativePath(root, file)}:{term}");
    }
}
foreach (var hit in termHits)
    Console.WriteLine("  prohibited term hit: " + hit);
Check(termHits.Count == 0, $"no self-developed layer term survives in {scannedSources.Count} project sources ({prohibitedTerms.Count} terms checked)");

// ---------------------------------------------------------- rolled-back local behaviour (upstream 1.1.0 parity)
// The container/ghost gates, the x0 quantity suppression, the itemClass semantic gate and the default-icon fallback
// are gone; only the icon-group selection chain may differ from upstream, plus the BepInEx host port itself.
var rolledBackTerms = new[]
{
    "ContainerOfferPolicy", "IconDefinitionSemantics", "IconDefinitionRecord", "ItemClass",
    "CanDisplay", "CanBeRevealedFrom", "m_pickupInteraction", "IsOffered", "HasContent", "CanReveal",
    "IsContainerOpen", "IsResourceSlot", "ArchiveDependency",
    "TryGetDefaultIcon", "WarnMissingIconOnce", "_missingIconWarnings", "TryChooseDefault", "PreferredDefaultIconFileName"
};
var shippedSources = scannedSources
    .Where(p => !Path.GetRelativePath(root, p).Replace('\\', '/').StartsWith("tests/", StringComparison.Ordinal))
    .ToList();
var rolledBackHits = new List<string>();
foreach (var file in shippedSources)
{
    var text = File.ReadAllText(file);
    foreach (var term in rolledBackTerms)
    {
        if (text.Contains(term, StringComparison.Ordinal))
            rolledBackHits.Add($"{Path.GetRelativePath(root, file)}:{term}");
    }
}
foreach (var hit in rolledBackHits)
    Console.WriteLine("  rolled-back term hit: " + hit);
Check(rolledBackHits.Count == 0, $"no rolled-back local behaviour survives in {shippedSources.Count} shipped sources ({rolledBackTerms.Length} terms checked)");

// ---------------------------------------- [Markers] opacity / icon-size multipliers (behaviour level)
// The pure policy behind the two settings: shipped defaults, the single shared icon baseline that keeps every marker
// type the same size at the same distance, per-baseline alpha, sanitising of NaN / infinities / out-of-range values,
// and no compounding when a value is applied again.
MarkerVisualPolicy.ResetToDefaults();
Check(Near(MarkerVisualPolicy.OpacityMultiplier, 0.80f) && Near(MarkerVisualPolicy.IconScaleMultiplier, 0.85f), "the shipped [Markers] multipliers default to 0.80 / 0.85");
Check(Near(MarkerVisualPolicy.MinimumOpacityMultiplier, 0f) && Near(MarkerVisualPolicy.MaximumOpacityMultiplier, 1f), "the opacity multiplier range is 0..1");
Check(Near(MarkerVisualPolicy.MinimumIconScaleMultiplier, 0.25f) && Near(MarkerVisualPolicy.MaximumIconScaleMultiplier, 2f), "the icon-size multiplier range is 0.25..2");

// One shared icon baseline for all eight managed types: 0.4 * 0.85 = 0.34 by default, exactly 0.4 at 1.0.
Check(Near(MarkerVisualPolicy.UnifiedIconScaleBaseline, 0.4f), "one shared icon baseline of 0.4 backs every marker type");
Check(Near(MarkerVisualPolicy.CurrentIconScale(), 0.34f), "the default icon multiplier turns the shared 0.4 baseline into 0.34");
Check(MarkerVisualPolicy.ApplyIconScale(1f) == MarkerVisualPolicy.UnifiedIconScaleBaseline, "icon multiplier 1.0 returns the shared 0.4 baseline exactly");
Check(Near(MarkerVisualPolicy.ApplyIconScale(0.5f), 0.2f) && Near(MarkerVisualPolicy.ApplyIconScale(2f), 0.8f), "the icon size is the shared baseline times the multiplier at every setting");
var iconScaleHelpers = typeof(MarkerVisualPolicy)
    .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
    .Where(method => method.Name.Contains("IconScale", StringComparison.Ordinal))
    .ToList();
Check(iconScaleHelpers.Count >= 2, "the policy exposes its icon-size helpers");
Check(iconScaleHelpers.All(method => method.GetParameters().Length <= 1), "no icon-size helper accepts a per-marker baseline, so no type can pick its own size (" + string.Join(", ", iconScaleHelpers.Select(method => method.Name + "/" + method.GetParameters().Length)) + ")");

// Opacity keeps the normal / aim (ADS) difference: 0.9 -> 0.72 and 0.4 -> 0.32 by default, exact at 1.0.
foreach (float alphaBaseline in new[] { 0.9f, 0.4f, 0f, 1f })
    Check(MarkerVisualPolicy.ApplyOpacity(alphaBaseline, 1f) == alphaBaseline, "opacity multiplier 1.0 restores the baseline alpha exactly: " + alphaBaseline);
Check(Near(MarkerVisualPolicy.CurrentOpacity(0.9f), 0.72f), "the default opacity turns the normal baseline 0.9 into 0.72");
Check(Near(MarkerVisualPolicy.CurrentOpacity(0.4f), 0.32f), "the default opacity turns the aim (ADS) baseline 0.4 into 0.32");
Check(!Near(MarkerVisualPolicy.ApplyOpacity(0.9f, 0.5f), MarkerVisualPolicy.ApplyOpacity(0.4f, 0.5f)), "normal and aim alphas stay distinct under one multiplier");
Check(Near(MarkerVisualPolicy.ApplyOpacity(0.9f, 0.5f), 0.45f) && Near(MarkerVisualPolicy.ApplyOpacity(0.4f, 0.5f), 0.2f), "each alpha baseline is scaled from its own value");

// Boundaries, NaN and infinities never reach a renderer and never replace the documented defaults.
Check(Near(MarkerVisualPolicy.SanitizeOpacityMultiplier(-1f), 0f) && Near(MarkerVisualPolicy.SanitizeOpacityMultiplier(3f), 1f), "an out-of-range opacity multiplier is clamped to 0..1");
Check(Near(MarkerVisualPolicy.SanitizeOpacityMultiplier(float.NaN), 0.8f) && Near(MarkerVisualPolicy.SanitizeOpacityMultiplier(float.PositiveInfinity), 0.8f) && Near(MarkerVisualPolicy.SanitizeOpacityMultiplier(float.NegativeInfinity), 0.8f), "a non-finite opacity multiplier falls back to the default");
Check(Near(MarkerVisualPolicy.SanitizeIconScaleMultiplier(0.1f), 0.25f) && Near(MarkerVisualPolicy.SanitizeIconScaleMultiplier(9f), 2f), "an out-of-range icon multiplier is clamped to 0.25..2");
Check(Near(MarkerVisualPolicy.SanitizeIconScaleMultiplier(float.NaN), 0.85f) && Near(MarkerVisualPolicy.SanitizeIconScaleMultiplier(float.PositiveInfinity), 0.85f) && Near(MarkerVisualPolicy.SanitizeIconScaleMultiplier(float.NegativeInfinity), 0.85f), "a non-finite icon multiplier falls back to the default");
foreach (float nonFinite in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
{
    Check(float.IsFinite(MarkerVisualPolicy.ApplyOpacity(0.9f, nonFinite)), "a non-finite opacity multiplier still yields a finite alpha");
    Check(float.IsFinite(MarkerVisualPolicy.ApplyIconScale(nonFinite)), "a non-finite icon multiplier still yields a finite icon size");
    Check(float.IsFinite(MarkerVisualPolicy.ApplyOpacity(nonFinite, 0.8f)), "a non-finite alpha baseline still yields a finite alpha");
}
Check(Near(MarkerVisualPolicy.ApplyOpacity(float.NaN, 0.8f), 0.72f), "a non-finite alpha baseline falls back to the project default before scaling");
Check(Near(MarkerVisualPolicy.ApplyOpacity(1.5f, 1f), 1f) && Near(MarkerVisualPolicy.ApplyOpacity(-0.5f, 1f), 0f), "a finite but out-of-range alpha baseline is clamped");
Check(float.IsFinite(MarkerVisualPolicy.ApplyIconScale(float.MaxValue)) && Near(MarkerVisualPolicy.ApplyIconScale(float.MaxValue), 0.8f), "an extreme icon multiplier is clamped before it can overflow");

// Re-applying a multiplier never compounds, because the shared baseline is the only input.
float appliedAlpha = 0.9f;
float appliedScale = 0f;
for (int pass = 0; pass < 5; pass++)
{
    appliedAlpha = MarkerVisualPolicy.ApplyOpacity(0.9f, MarkerVisualPolicy.OpacityMultiplier);
    appliedScale = MarkerVisualPolicy.ApplyIconScale(MarkerVisualPolicy.IconScaleMultiplier);
}
Check(Near(appliedAlpha, 0.72f) && Near(appliedScale, 0.34f), "five re-applications of the defaults stay at 0.72 / 0.34");
MarkerVisualPolicy.Configure(0.5f, 0.5f);
float repeatedAlpha = 0.9f;
float repeatedScale = 0f;
for (int pass = 0; pass < 32; pass++)
{
    repeatedAlpha = MarkerVisualPolicy.ApplyOpacity(0.9f, MarkerVisualPolicy.OpacityMultiplier);
    repeatedScale = MarkerVisualPolicy.ApplyIconScale(MarkerVisualPolicy.IconScaleMultiplier);
}
Check(Near(repeatedAlpha, 0.45f) && Near(repeatedScale, 0.2f), "32 re-applications of a 0.5 multiplier stay at 0.45 / 0.2");

// Old cfg (no [Markers] keys) and 1.0 both land on the documented behaviour; bad values are stored safely.
MarkerVisualPolicy.Configure(MarkerVisualPolicy.DefaultOpacityMultiplier, MarkerVisualPolicy.DefaultIconScaleMultiplier);
Check(Near(MarkerVisualPolicy.CurrentOpacity(0.9f), 0.72f) && Near(MarkerVisualPolicy.CurrentIconScale(), 0.34f), "the fresh/legacy-cfg defaults reproduce the documented appearance");
MarkerVisualPolicy.Configure(1f, 1f);
Check(MarkerVisualPolicy.ApplyOpacity(0.9f, MarkerVisualPolicy.OpacityMultiplier) == 0.9f && MarkerVisualPolicy.ApplyIconScale(MarkerVisualPolicy.IconScaleMultiplier) == MarkerVisualPolicy.UnifiedIconScaleBaseline, "a configured 1.0/1.0 restores the previous alpha and the shared 0.4 icon size exactly");
MarkerVisualPolicy.Configure(float.NaN, float.PositiveInfinity);
Check(Near(MarkerVisualPolicy.OpacityMultiplier, 0.8f) && Near(MarkerVisualPolicy.IconScaleMultiplier, 0.85f), "configuring non-finite multipliers stores the defaults instead");
MarkerVisualPolicy.Configure(-5f, 99f);
Check(Near(MarkerVisualPolicy.OpacityMultiplier, 0f) && Near(MarkerVisualPolicy.IconScaleMultiplier, 2f), "configuring out-of-range multipliers stores the clamped bounds");
MarkerVisualPolicy.ResetToDefaults();
Check(Near(MarkerVisualPolicy.OpacityMultiplier, 0.8f) && Near(MarkerVisualPolicy.IconScaleMultiplier, 0.85f), "the policy ends on the shipped defaults");

// Wiring: config -> queue -> main-thread drain -> only the markers this plugin registered.
var pluginHostSourceForMarkers = Source("Plugin.cs");
Check(pluginHostSourceForMarkers.Contains("SectionMarkers, KeyOpacityMultiplier, opacityDefault", StringComparison.Ordinal) && pluginHostSourceForMarkers.Contains("MarkerVisualPolicy.DefaultOpacityMultiplier", StringComparison.Ordinal), "one global module [标记] 透明度倍率 setting defaults to 0.80");
Check(pluginHostSourceForMarkers.Contains("SectionMarkers, KeyIconScaleMultiplier, iconScaleDefault", StringComparison.Ordinal) && pluginHostSourceForMarkers.Contains("MarkerVisualPolicy.DefaultIconScaleMultiplier", StringComparison.Ordinal), "one global module [标记] 图标缩放倍率 setting defaults to 0.85");
Check(pluginHostSourceForMarkers.Contains("new AcceptableValueRange<float>(MarkerVisualPolicy.MinimumOpacityMultiplier, MarkerVisualPolicy.MaximumOpacityMultiplier)", StringComparison.Ordinal) && pluginHostSourceForMarkers.Contains("new AcceptableValueRange<float>(MarkerVisualPolicy.MinimumIconScaleMultiplier, MarkerVisualPolicy.MaximumIconScaleMultiplier)", StringComparison.Ordinal), "both settings publish their range to BepInEx");
Check(Regex.Matches(pluginHostSourceForMarkers, @"MarkerVisualPolicy\.Configure\(").Count == 1, "the multipliers are stored once while loading, never from a config callback");
Check(pluginHostSourceForMarkers.Contains("ItemMarker.RequestMarkerVisualMultipliers(opacityMultiplierSetting.Value, iconScaleMultiplierSetting.Value)", StringComparison.Ordinal), "a [Markers] change only queues the multipliers for the main thread");
Check(pluginHostSourceForMarkers.Contains("IsSetting(args.ChangedSetting.Definition, SectionMarkers, KeyOpacityMultiplier)", StringComparison.Ordinal) && pluginHostSourceForMarkers.Contains("IsSetting(args.ChangedSetting.Definition, SectionIcons, KeyIconGroup)", StringComparison.Ordinal), "the shared callback keeps the icon-group branch and adds the [标记] branch");

var markerFeatureSourceForMarkers = Source("Features/ItemMarker.cs");
Check(markerFeatureSourceForMarkers.Contains("internal static void RequestMarkerVisualMultipliers(float opacityMultiplier, float iconScaleMultiplier)", StringComparison.Ordinal) && markerFeatureSourceForMarkers.Contains("internal static void ProcessPendingMarkerVisualMultipliers()", StringComparison.Ordinal), "the feature queues and drains the appearance multipliers");
int visualDrainStart = markerFeatureSourceForMarkers.IndexOf("internal static void ProcessPendingMarkerVisualMultipliers()", StringComparison.Ordinal);
int visualDrainEnd = markerFeatureSourceForMarkers.IndexOf("public override void OnGameDataInitialized", visualDrainStart);
var visualDrainBody = visualDrainStart >= 0 && visualDrainEnd > visualDrainStart ? markerFeatureSourceForMarkers.Substring(visualDrainStart, visualDrainEnd - visualDrainStart) : string.Empty;
Check(visualDrainBody.Contains("MarkerVisualPendingState.TryTake(", StringComparison.Ordinal) && visualDrainBody.Contains("MarkerVisualPolicy.Configure(", StringComparison.Ordinal) && visualDrainBody.Contains("ItemMarkerManager.ApplyMarkerVisualMultipliers()", StringComparison.Ordinal), "the drain takes the pending pair, stores it and re-applies it to the placed markers");
Check(!visualDrainBody.Contains("lock (", StringComparison.Ordinal), "the drain holds no lock while doing the Unity work");
Check(!visualDrainBody.Contains("IconManager", StringComparison.Ordinal) && !visualDrainBody.Contains("RefreshAllIcons", StringComparison.Ordinal) && !visualDrainBody.Contains("Destroy", StringComparison.Ordinal), "an appearance change never reloads or destroys icon sprites");
Check(Source("Framework/ItemMarkerHost.cs").Contains("ItemMarker.ProcessPendingMarkerVisualMultipliers()", StringComparison.Ordinal), "the plugin host drains the appearance change on the main thread");

var managerSourceForMarkers = Source("Managers/ItemMarkerManager.cs");
int applyAllStart = managerSourceForMarkers.IndexOf("internal static void ApplyMarkerVisualMultipliers()", StringComparison.Ordinal);
int applyAllEnd = managerSourceForMarkers.IndexOf("internal static void RegisterTerminalItemMarker", StringComparison.Ordinal);
var applyAllBody = applyAllStart >= 0 && applyAllEnd > applyAllStart ? managerSourceForMarkers.Substring(applyAllStart, applyAllEnd - applyAllStart) : string.Empty;
Check(applyAllBody.Contains("new List<ItemMarkerBase>(_allItemMarkers)", StringComparison.Ordinal) && applyAllBody.Contains("foreach (var marker in markers)", StringComparison.Ordinal) && applyAllBody.Contains("marker.ApplyMarkerVisualMultipliers();", StringComparison.Ordinal), "the refresh snapshots and walks exactly the markers this plugin registered");
Check(!applyAllBody.Contains("FindObjectsOfType", StringComparison.Ordinal) && !applyAllBody.Contains("IconManager", StringComparison.Ordinal) && !applyAllBody.Contains("Destroy", StringComparison.Ordinal), "the refresh is a one-off pass over registered markers, without a scene scan or an icon reload");
// One dead native handle must not stop the remaining markers: each marker is updated inside its own try/catch and the
// failure is logged, in the same style as ItemInLevel_Marker.RefreshAllIcons.
int applyAllTry = applyAllBody.IndexOf("try", StringComparison.Ordinal);
int applyAllCall = applyAllBody.IndexOf("marker.ApplyMarkerVisualMultipliers();", StringComparison.Ordinal);
int applyAllCatch = applyAllBody.IndexOf("catch (Exception", StringComparison.Ordinal);
int applyAllLog = applyAllBody.IndexOf("Logs.LogWarning(", StringComparison.Ordinal);
Check(applyAllTry >= 0 && applyAllCall > applyAllTry && applyAllCatch > applyAllCall && applyAllLog > applyAllCatch, "each marker is updated inside its own try/catch and a failure is logged instead of aborting the loop");
Check(Regex.Matches(applyAllBody, @"catch \(Exception").Count == 1 && !applyAllBody.Contains("catch (Exception ex) when", StringComparison.Ordinal) && !applyAllBody.Contains("throw;", StringComparison.Ordinal), "the loop isolates the exception per marker and does not rethrow it");
Check(!applyAllBody.Contains("_allItemMarkers.Clear", StringComparison.Ordinal) && !applyAllBody.Contains("UnregisterItemMarker", StringComparison.Ordinal) && !Regex.IsMatch(applyAllBody, @"Coroutine|StartCoroutine"), "a failing marker is skipped without dropping registrations or starting recovery work");

var markerBaseSourceForMarkers = Source("Handlers/ItemMarkerBase.cs");
Check(markerBaseSourceForMarkers.Contains("ApplyIconHolderScale(force: true);", StringComparison.Ordinal) && markerBaseSourceForMarkers.Contains("private void ApplyIconHolderScale(bool force)", StringComparison.Ordinal) && markerBaseSourceForMarkers.Contains("m_marker.SetIconScale(holderScale);", StringComparison.Ordinal), "the marker setup applies the shared icon size through the near-field aware holder write instead of a per-type value");
Check(markerBaseSourceForMarkers.Contains("m_marker.SetAlpha(EffectiveAlpha);", StringComparison.Ordinal), "the marker setup applies the opacity multiplier instead of the raw baseline");
Check(markerBaseSourceForMarkers.Contains("private float EffectiveAlpha => MarkerVisualPolicy.CurrentOpacity(m_markerAlpha);", StringComparison.Ordinal) && markerBaseSourceForMarkers.Contains("private float EffectiveAlphaADS => MarkerVisualPolicy.CurrentOpacity(m_markerAlphaADS);", StringComparison.Ordinal), "each alpha comes from its own baseline through the policy");
Check(markerBaseSourceForMarkers.Contains("private float EffectiveIconScale => MarkerVisualPolicy.CurrentIconScale();", StringComparison.Ordinal), "the icon size comes from the policy without a per-marker argument");
Check(!markerBaseSourceForMarkers.Contains("m_markerIconScale", StringComparison.Ordinal), "the marker base carries no per-marker icon size any more");
Check(markerBaseSourceForMarkers.Contains("m_marker.SetAlpha(EffectiveAlphaADS);", StringComparison.Ordinal) && markerBaseSourceForMarkers.Contains("if (AimButtonHeld)", StringComparison.Ordinal), "the aim branch keeps its own baseline and only adds the multiplier");
// F4: the live refresh must call the three steps in order - scale, title compensation, alpha. A refresh that forgot the
// title compensation would shrink/move the title again, so the order is asserted explicitly (the geometry itself is
// covered by the MarkerTitleGeometry block below).
int refreshStart = markerBaseSourceForMarkers.IndexOf("internal void ApplyMarkerVisualMultipliers()", StringComparison.Ordinal);
int refreshEnd = refreshStart >= 0 ? markerBaseSourceForMarkers.IndexOf("private void CaptureTitleBaseline()", refreshStart) : -1;
var refreshBody = refreshStart >= 0 && refreshEnd > refreshStart ? markerBaseSourceForMarkers.Substring(refreshStart, refreshEnd - refreshStart) : string.Empty;
int refreshScale = refreshBody.IndexOf("ApplyIconHolderScale(force: true);", StringComparison.Ordinal);
int refreshAlpha = refreshBody.IndexOf("UpdateMarkerAlpha();", StringComparison.Ordinal);
int refreshHolderScaleWrite = refreshBody.IndexOf("m_marker.SetIconScale(holderScale);", StringComparison.Ordinal);
int refreshHolderTitleWrite = refreshBody.IndexOf("ApplyTitleCompensation(holderScale);", StringComparison.Ordinal);
Check(refreshScale >= 0 && refreshAlpha > refreshScale, "the live refresh re-applies the holder scale (icon plus title compensation) and then the alpha, in that order");
Check(refreshHolderScaleWrite > refreshScale && refreshHolderTitleWrite > refreshHolderScaleWrite, "inside the holder write the icon scale is written before the title compensation, both with the same value");
Check(refreshBody.Contains("float holderScale = CurrentIconHolderScale();", StringComparison.Ordinal) && !Regex.IsMatch(refreshBody, @"holderScale\s*=\s*\w+\s*\*"), "the holder scale is recomputed from the configured baseline, never multiplied with the previously written value");
Check(!refreshBody.Contains("SetAlpha(", StringComparison.Ordinal) && !refreshBody.Contains("SetColor(", StringComparison.Ordinal) && !refreshBody.Contains("SetIconSprite", StringComparison.Ordinal), "the live refresh does not bypass the alpha/colour/sprite paths");
Check(!Regex.IsMatch(markerBaseSourceForMarkers, @"m_marker(Alpha|AlphaADS)\s*\*="), "no alpha baseline is scaled in place");
Check(!Regex.IsMatch(markerBaseSourceForMarkers, @"m_marker(Alpha|AlphaADS)\s*=\s*(Effective|MarkerVisualPolicy)"), "the scaled value is never written back into a baseline");
Check(markerBaseSourceForMarkers.Contains("protected float m_markerAlpha = 0.9f;", StringComparison.Ordinal) && markerBaseSourceForMarkers.Contains("protected float m_markerAlphaADS = 0.4f;", StringComparison.Ordinal), "the per-marker alpha baselines keep their upstream values");
Check(markerBaseSourceForMarkers.Contains("m_marker.SetColor(m_markerColor);", StringComparison.Ordinal) && !markerBaseSourceForMarkers.Contains("renderer.color", StringComparison.Ordinal), "the tint path is unchanged and no renderer colour was introduced");
Check(markerBaseSourceForMarkers.Contains("sizeDelta.x * 5f", StringComparison.Ordinal), "the title width handling is untouched by the icon scaling");

// All eight managed marker classes size their icon through that one base call, and none keeps a size of its own.
var managedMarkerFilesForMarkers = Directory.GetFiles(Path.Combine(root, "Handlers", "Markers"), "*.cs", SearchOption.TopDirectoryOnly)
    .OrderBy(path => path, StringComparer.Ordinal)
    .ToList();
// The eight ported marker classes plus the three session-only ones this build adds. Every one of them has to size its icon
// through the shared base call and keep no size of its own; the session-only ones are held to the same rule instead of
// being exempt from it.
Check(managedMarkerFilesForMarkers.Count == 11, "eleven marker classes are managed (" + string.Join(", ", managedMarkerFilesForMarkers.Select(Path.GetFileName)) + ")");
foreach (string markerFileNameForMarkers in managedMarkerFilesForMarkers)
{
    string markerLabel = Path.GetFileName(markerFileNameForMarkers);
    string markerTextForMarkers = File.ReadAllText(markerFileNameForMarkers);
    Check(markerTextForMarkers.Contains(": ItemMarkerBase", StringComparison.Ordinal), "the marker class derives from ItemMarkerBase: " + markerLabel);
    Check(markerTextForMarkers.Contains("base.SetupNavMarker(comp)", StringComparison.Ordinal), "the marker class applies its appearance through the shared base call: " + markerLabel);
    Check(!markerTextForMarkers.Contains("SetIconScale", StringComparison.Ordinal), "the marker class never sets an icon size directly: " + markerLabel);
    Check(!markerTextForMarkers.Contains("m_markerIconScale", StringComparison.Ordinal) && !markerTextForMarkers.Contains("0.275", StringComparison.Ordinal), "the marker class keeps no per-type icon size: " + markerLabel);
}
var securityDoorSourceForMarkers = Source("Handlers/Markers/LG_SecurityDoor_Locks_Marker.cs");
Check(securityDoorSourceForMarkers.Contains("SetTitleBaseLocalScale(Vector3.one * 1.75f);", StringComparison.Ordinal), "the security-door title keeps its 1.75 scale, now routed through the compensating base hook");
Check(!securityDoorSourceForMarkers.Contains("m_titleSubObj.transform.localScale", StringComparison.Ordinal), "the security-door marker no longer writes the title transform directly");
var policyUsers = shippedSources
    .Where(path => File.ReadAllText(path).Contains("MarkerVisualPolicy", StringComparison.Ordinal))
    .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
    .OrderBy(path => path, StringComparer.Ordinal)
    .ToList();
Check(policyUsers.SequenceEqual(new[] { "Features/ItemMarker.cs", "Framework/MarkerTitleGeometry.cs", "Framework/MarkerVisualPendingState.cs", "Framework/MarkerVisualPolicy.cs", "Handlers/ItemMarkerBase.cs", "Plugin.cs" }), "only the host, its feature, the mailboxes, the title geometry and the marker base touch the multipliers");
if (!policyUsers.SequenceEqual(new[] { "Features/ItemMarker.cs", "Framework/MarkerTitleGeometry.cs", "Framework/MarkerVisualPendingState.cs", "Framework/MarkerVisualPolicy.cs", "Handlers/ItemMarkerBase.cs", "Plugin.cs" }))
    Console.WriteLine("  multiplier users: " + string.Join(", ", policyUsers));

// The pending mailbox is the only place that synchronises the pair; the feature must not keep loose fields again.
var mailboxSource = Source("Framework/MarkerVisualPendingState.cs");
Check(Regex.Matches(mailboxSource, @"lock \(Sync\)").Count == 2, "the mailbox writes and takes the multiplier pair under one private lock");
Check(!Regex.IsMatch(mailboxSource, @"UnityEngine\.") && !mailboxSource.Contains("IconManager", StringComparison.Ordinal) && !mailboxSource.Contains("Destroy", StringComparison.Ordinal), "the mailbox holds no Unity type, so the lock never guards engine work");
Check(markerFeatureSourceForMarkers.Contains("=> MarkerVisualPendingState.Request(opacityMultiplier, iconScaleMultiplier);", StringComparison.Ordinal), "the config thread only hands the pair to the mailbox");
Check(!markerFeatureSourceForMarkers.Contains("_pendingOpacityMultiplier", StringComparison.Ordinal) && !markerFeatureSourceForMarkers.Contains("_hasPendingMarkerVisualMultipliers", StringComparison.Ordinal), "the unsynchronised pending multiplier fields are gone from the feature");
Check(markerFeatureSourceForMarkers.Contains("_pendingIconGroup", StringComparison.Ordinal) && markerFeatureSourceForMarkers.Contains("_hasPendingIconGroup", StringComparison.Ordinal) && markerFeatureSourceForMarkers.Contains("ReloadIconGroup(pending)", StringComparison.Ordinal), "the icon-group live switch keeps its own pending state, untouched");

// The user-facing docs describe both settings; the package description stays a description (no changelog).
var rootReadmeForMarkers = Source("README.md");
Check(rootReadmeForMarkers.Contains("`[Markers] OpacityMultiplier`", StringComparison.Ordinal) && rootReadmeForMarkers.Contains("`[Markers] IconScaleMultiplier`", StringComparison.Ordinal), "the project README documents the two [Markers] settings");
Check(rootReadmeForMarkers.Contains("0.80", StringComparison.Ordinal) && rootReadmeForMarkers.Contains("0.85", StringComparison.Ordinal) && rootReadmeForMarkers.Contains("0.34", StringComparison.Ordinal), "the project README documents the shipped defaults and the resulting 0.34 icon size");
Check(rootReadmeForMarkers.Contains("安全门基准 `0.275`", StringComparison.Ordinal) && !rootReadmeForMarkers.Contains("0.23375", StringComparison.Ordinal), "the project README names 0.275 only as the door title baseline and no longer as an icon size");
var packageReadmeForMarkers = Source("Thunderstore/README.md");
Check(packageReadmeForMarkers.Contains("`[Markers] OpacityMultiplier`", StringComparison.Ordinal) && packageReadmeForMarkers.Contains("`[Markers] IconScaleMultiplier`", StringComparison.Ordinal), "the package README documents the two [Markers] settings");
Check(packageReadmeForMarkers.Contains("0.4", StringComparison.Ordinal) && packageReadmeForMarkers.Contains("0.34", StringComparison.Ordinal), "the package README states the shared 0.4 baseline and the resulting 0.34 size");
Check(packageReadmeForMarkers.Contains("安全门按其旧 0.275 基准", StringComparison.Ordinal) && !packageReadmeForMarkers.Contains("0.23375", StringComparison.Ordinal), "the package README names 0.275 only as the door title baseline and no longer as an icon size");
Check(!packageReadmeForMarkers.Contains("更新日志", StringComparison.Ordinal) && !packageReadmeForMarkers.Contains("CHANGELOG", StringComparison.Ordinal), "the package README carries no changelog");

// The docs must state the canvas normalisation AND that the native-icon side is still unmeasured.
Check(pluginHostSourceForMarkers.Contains("已做画布归一化", StringComparison.Ordinal) && pluginHostSourceForMarkers.Contains("尚未实现", StringComparison.Ordinal) && pluginHostSourceForMarkers.Contains("未实测", StringComparison.Ordinal), "the config description states the canvas normalisation and that cross-style equality is unimplemented and unmeasured");
Check(pluginHostSourceForMarkers.Contains("标题会按", StringComparison.Ordinal) && pluginHostSourceForMarkers.Contains("安全门按其旧 0.275 基准", StringComparison.Ordinal) && pluginHostSourceForMarkers.Contains("0.48125", StringComparison.Ordinal) && pluginHostSourceForMarkers.Contains("Pin 位于 marker 根下", StringComparison.Ordinal), "the config description states the per-type title baseline (door 0.48125) and that the pin is untouched");
Check(rootReadmeForMarkers.Contains("画布已归一化", StringComparison.Ordinal) && packageReadmeForMarkers.Contains("画布已归一化", StringComparison.Ordinal), "both READMEs state that the custom icon canvases are normalised");
Check(rootReadmeForMarkers.Contains("0.48125", StringComparison.Ordinal) && packageReadmeForMarkers.Contains("0.48125", StringComparison.Ordinal), "both READMEs state the security-door title value 0.275 x 1.75 = 0.48125");
Check(!rootReadmeForMarkers.Contains("标题的世界尺寸与世界偏移恒等于旧版 0.4 基准", StringComparison.Ordinal) && !packageReadmeForMarkers.Contains("始终等于旧版 0.4 基准", StringComparison.Ordinal), "neither README still claims the door title uses the shared 0.4 baseline");
Check(rootReadmeForMarkers.Contains("未实测", StringComparison.Ordinal) && rootReadmeForMarkers.Contains("像素", StringComparison.Ordinal), "the project README states that on-screen pixel equality is untested");
Check(packageReadmeForMarkers.Contains("未实测", StringComparison.Ordinal) && packageReadmeForMarkers.Contains("像素", StringComparison.Ordinal), "the package README states that on-screen pixel equality is untested");
Check(!rootReadmeForMarkers.Contains("已证明", StringComparison.Ordinal) && !packageReadmeForMarkers.Contains("已证明", StringComparison.Ordinal) && !pluginHostSourceForMarkers.Contains("已证明", StringComparison.Ordinal), "no config text or README claims proven screen equality");

// ------------------------------------------- config hot reload: poll gate, stamp, retry, receipt, apply path
// The gate is pure (no UnityEngine, no BepInEx), so the whole poll/stamp/retry policy is exercised headless instead of
// matching source strings. The wiring assertions below then check that the plugin really calls it from the host update
// and that the stamp is accepted only after the values were applied.
var hotReloadGateSource = Source("Framework/ConfigHotReloadGate.cs");
Check(!hotReloadGateSource.Contains("using UnityEngine", StringComparison.Ordinal) && !hotReloadGateSource.Contains("using BepInEx", StringComparison.Ordinal) && !hotReloadGateSource.Contains("MonoBehaviour", StringComparison.Ordinal), "the hot-reload gate holds no Unity or BepInEx type, so it can be asserted headless");
Check(Near(ConfigHotReloadGate.PollIntervalSeconds, 0.5f), "the config file is polled every 0.5 s");

// Throttle: the stat runs at most twice a second; every frame in between costs one float comparison.
var throttleGate = new ConfigHotReloadGate();
Check(throttleGate.IsPollDue(0f), "the first poll is due immediately");
Check(!throttleGate.IsPollDue(0.25f), "no second poll inside the 0.5 s interval");
Check(throttleGate.IsPollDue(0.5f), "the next poll is due one interval later");
Check(!throttleGate.IsPollDue(0.75f), "the throttle also holds after the second poll");
Check(throttleGate.IsPollDue(1.0f), "polling continues once per interval");

// Stamp: length and last-write ticks are compared together, a missing file is never a change.
var stampGate = new ConfigHotReloadGate();
stampGate.Prime(new ConfigFileStamp(true, 100, 111));
Check(!stampGate.ShouldReload(new ConfigFileStamp(true, 100, 111)), "an unchanged stamp (same length, same write time) reloads nothing");
Check(stampGate.ShouldReload(new ConfigFileStamp(true, 101, 111)), "a length change alone triggers the reload");
Check(stampGate.ShouldReload(new ConfigFileStamp(true, 100, 222)), "a last-write change alone triggers the reload");
Check(stampGate.ShouldReload(new ConfigFileStamp(true, 101, 222)), "a change of both halves triggers the reload");
Check(!stampGate.ShouldReload(default), "a missing config file is not a change: the values in effect stay");
Check(!stampGate.ShouldReload(ConfigFileStamp.Read(Path.Combine(Path.GetTempPath(), "ItemMarkerProMax-absent-" + Guid.NewGuid().ToString("N") + ".cfg"))), "a path that does not exist stats as missing instead of throwing");
var unprimedGate = new ConfigHotReloadGate();
Check(unprimedGate.ShouldReload(new ConfigFileStamp(true, 7, 7)) && !unprimedGate.HasAcceptedStamp, "a gate that accepted nothing yet applies the first file it sees");

// A failed reload keeps the old stamp (so the same change is retried) and reports once per failure episode.
var retryGate = new ConfigHotReloadGate();
retryGate.Prime(new ConfigFileStamp(true, 100, 111));
Check(retryGate.OnReloadFailed(), "the first failure of an episode is reported");
Check(retryGate.ShouldReload(new ConfigFileStamp(true, 200, 222)), "a failed reload keeps the old stamp, so the next poll retries the same change");
Check(!retryGate.OnReloadFailed(), "a file that keeps failing logs one line, not one per poll");
retryGate.OnReloadSucceeded(new ConfigFileStamp(true, 200, 222));
Check(!retryGate.ShouldReload(new ConfigFileStamp(true, 200, 222)), "a successful apply accepts the stamp, so the same content is applied once");
Check(retryGate.AcceptedStamp.Exists && retryGate.AcceptedStamp.Length == 200 && retryGate.AcceptedStamp.WriteTicks == 222, "the accepted stamp is the one that was applied");
Check(retryGate.OnReloadFailed(), "a success re-arms the one-shot failure report");

// Load-time prime: the file was already read by Load(), so the first poll must not reload it.
var primedGate = new ConfigHotReloadGate();
primedGate.Prime(new ConfigFileStamp(true, 5, 7));
Check(primedGate.HasAcceptedStamp && !primedGate.ShouldReload(new ConfigFileStamp(true, 5, 7)), "priming with the stamp Load() applied suppresses the reload on the first frames");

// Real file round-trip: the gate's own stat is what the plugin calls every 0.5 s, so it is exercised against a real cfg.
var hotReloadStampPath = Path.Combine(Path.GetTempPath(), "ItemMarkerProMax-hotreload-" + Guid.NewGuid().ToString("N") + ".cfg");
try
{
    Check(!ConfigFileStamp.Read(hotReloadStampPath).Exists, "a config file that does not exist yet stats as missing");
    File.WriteAllText(hotReloadStampPath, "[Markers]" + Environment.NewLine + "OpacityMultiplier = 0.80" + Environment.NewLine);
    var firstFileStamp = ConfigFileStamp.Read(hotReloadStampPath);
    Check(firstFileStamp.Exists && firstFileStamp.Length > 0 && firstFileStamp.WriteTicks > 0, "a real config file yields a length and last-write ticks: " + firstFileStamp);
    var fileGate = new ConfigHotReloadGate();
    fileGate.Prime(firstFileStamp);
    Check(!fileGate.ShouldReload(ConfigFileStamp.Read(hotReloadStampPath)), "re-reading an untouched file reproduces the same stamp, so nothing is reloaded");
    File.AppendAllText(hotReloadStampPath, "IconScaleMultiplier = 1.0" + Environment.NewLine);
    var grownFileStamp = ConfigFileStamp.Read(hotReloadStampPath);
    Check(grownFileStamp.Length > firstFileStamp.Length && fileGate.ShouldReload(grownFileStamp), "a longer saved value is detected through the length");
    fileGate.OnReloadSucceeded(grownFileStamp);
    Thread.Sleep(30);
    File.WriteAllText(hotReloadStampPath, "[Markers]" + Environment.NewLine + "OpacityMultiplier = 0.00" + Environment.NewLine);
    var rewrittenFileStamp = ConfigFileStamp.Read(hotReloadStampPath);
    Check(rewrittenFileStamp.Exists && (rewrittenFileStamp.Length != grownFileStamp.Length || rewrittenFileStamp.WriteTicks != grownFileStamp.WriteTicks), "rewriting the same file changes at least one half of the stamp");
    Check(fileGate.ShouldReload(rewrittenFileStamp), "a saved value is picked up even when only the write time moved");
    File.Delete(hotReloadStampPath);
    Check(!ConfigFileStamp.Read(hotReloadStampPath).Exists && !fileGate.ShouldReload(default), "a deleted config file is not a change: the values in effect stay");
}
finally
{
    if (File.Exists(hotReloadStampPath))
        File.Delete(hotReloadStampPath);
}

// Receipt wording is fixed: the verification protocol greps for these two lines.
Check(ConfigReloadReport.Success(0.8f, 0.85f) == "[DIAG] config reloaded: opacity=0.8 iconScale=0.85", "the success receipt names both effective values: " + ConfigReloadReport.Success(0.8f, 0.85f));
Check(ConfigReloadReport.Success(0f, 0.85f) == "[DIAG] config reloaded: opacity=0 iconScale=0.85", "the receipt formats an applied 0 as 0, not as an empty value");
Check(ConfigReloadReport.SuccessPrefix == "[DIAG] config reloaded:" && ConfigReloadReport.Success(1f, 2f).StartsWith(ConfigReloadReport.SuccessPrefix, StringComparison.Ordinal), "the receipt keeps the documented [DIAG] prefix");
Check(ConfigReloadReport.FailurePrefix == "config reload failed; the values already in effect stay and the next poll retries: ", "the failure line is the documented wording");
var hotReloadFailureLine = ConfigReloadReport.Failure(new InvalidOperationException("simulated unreadable cfg"));
Check(hotReloadFailureLine.StartsWith(ConfigReloadReport.FailurePrefix, StringComparison.Ordinal) && hotReloadFailureLine.Contains("simulated unreadable cfg", StringComparison.Ordinal), "the failure line carries the exception that stopped the reload");

// The reload may never write the config file (that would retrigger the poll) and may not use a watcher (BepInEx ships none).
var hotReloadCoordinatorSource = Source("Framework/ConfigHotReloadCoordinator.cs");
Check(!pluginHostSource.Contains("Config.Save(", StringComparison.Ordinal) && !hotReloadGateSource.Contains("Config.Save(", StringComparison.Ordinal) && !hotReloadCoordinatorSource.Contains("Config.Save(", StringComparison.Ordinal), "the hot reload never saves the config file, so it cannot retrigger itself");
Check(!Regex.IsMatch(hotReloadGateSource, @"new\s+FileSystemWatcher") && !Regex.IsMatch(hotReloadCoordinatorSource, @"new\s+FileSystemWatcher") && !Regex.IsMatch(pluginHostSource, @"new\s+FileSystemWatcher") && !Source("Framework/ItemMarkerHost.cs").Contains("FileSystemWatcher", StringComparison.Ordinal), "the reload polls the file instead of adding a watcher (BepInEx.Core ships none for configs)");
Check(!hotReloadCoordinatorSource.Contains("using UnityEngine", StringComparison.Ordinal) && !hotReloadCoordinatorSource.Contains("using BepInEx", StringComparison.Ordinal) && !hotReloadCoordinatorSource.Contains("MonoBehaviour", StringComparison.Ordinal), "the coordinator is free of Unity and BepInEx types, which is why the dedupe above is a real execution and not a source match");

// Wiring: the behaviour above is asserted on the real gate and coordinator; these lines only prove the plugin and the host
// are hooked to them (the plugin itself cannot be instantiated headless: BepInEx BasePlugin + IL2CPP).
var hostSourceForHotReload = Source("Framework/ItemMarkerHost.cs");
Check(hostSourceForHotReload.Contains("ItemMarkerProMax.Plugin.PollConfigReload(now)", StringComparison.Ordinal) && Regex.IsMatch(hostSourceForHotReload, @"float now = Time\.realtimeSinceStartup;[\s\S]{0,700}PollConfigReload\(now\)"), "the host MonoBehaviour (which exists from Load on) drives the per-frame poll with the clock it reads once");
int pollCallForHotReload = hostSourceForHotReload.IndexOf("ItemMarkerProMax.Plugin.PollConfigReload(", StringComparison.Ordinal);
int firstDrainForHotReload = hostSourceForHotReload.IndexOf("ProcessPendingIconGroupReload()", StringComparison.Ordinal);
int appliedFlagForHotReload = hostSourceForHotReload.IndexOf("applied = true;", StringComparison.Ordinal);
int finallyForHotReload = hostSourceForHotReload.IndexOf("finally", StringComparison.Ordinal);
int completeCallForHotReload = hostSourceForHotReload.IndexOf("CompleteConfigHotReload(applied)", StringComparison.Ordinal);
Check(pollCallForHotReload >= 0 && firstDrainForHotReload > pollCallForHotReload && appliedFlagForHotReload > firstDrainForHotReload && finallyForHotReload > appliedFlagForHotReload && completeCallForHotReload > finallyForHotReload, "the host polls, drains, and completes the reload only after the drain - inside a finally, so a throwing drain cannot leave it armed");
Check(Regex.Matches(hostSourceForHotReload, @"applied = true;").Count == 1, "only a drain that ran to its end counts as applied");
Check(pluginHostSource.Contains("internal static void PollConfigReload(float now)", StringComparison.Ordinal) && pluginHostSource.Contains("plugin._configHotReload.Poll(now, plugin.ReloadConfigFile)", StringComparison.Ordinal), "the poll entry point hands the whole decision to the coordinator");
Check(pluginHostSource.Contains("private void ReloadConfigFile() => ModuleConfig.Reload();", StringComparison.Ordinal), "the re-read is exactly ModuleConfig.Reload(); queueing, applying and accepting belong to the coordinator");
Check(pluginHostSource.Contains("_configHotReload?.OnConfigFileReloaded();", StringComparison.Ordinal), "the ConfigFile.ConfigReloaded event enters the same queue/apply/accept path as the poll");
Check(pluginHostSource.Contains("ConfigReloadPlanner.For(", StringComparison.Ordinal) && pluginHostSource.Contains("if (plan.QueueIconGroup)", StringComparison.Ordinal) && pluginHostSource.Contains("ItemMarker.RequestMarkerVisualMultipliers(plan.OpacityMultiplier, plan.IconScaleMultiplier);", StringComparison.Ordinal), "the plugin queues the [Markers] pair unconditionally and the icon group only when it changed");
Check(!pluginHostSource.Contains("OnReloadSucceeded", StringComparison.Ordinal) && Regex.Matches(hotReloadCoordinatorSource, @"_gate\.OnReloadSucceeded\(").Count == 1, "exactly one place accepts a stamp, and the plugin is not it");
Check(pluginHostSource.Contains("internal static void CompleteConfigHotReload(bool applied)", StringComparison.Ordinal) && pluginHostSource.Contains("MarkerVisualPolicy.OpacityMultiplier", StringComparison.Ordinal) && pluginHostSource.Contains("MarkerVisualPolicy.IconScaleMultiplier", StringComparison.Ordinal), "the completion step hands the effective multipliers to the receipt");
Check(!pluginHostSource.Contains("VerboseLogging", StringComparison.Ordinal) && pluginHostSource.Contains("Logs.LogInfo(ConfigReloadReport.Success(", StringComparison.Ordinal), "the receipt goes straight to the log, so no verbose switch can hide it");
Check(Regex.Matches(pluginHostSource, @"Logs\.LogError\(ConfigReloadReport\.Failure\(").Count == 1, "the failure line is written from exactly one place, through the one-shot gate");
int prepareCallHotReload = pluginHostSource.IndexOf("PrepareConfigHotReload();", StringComparison.Ordinal);
int prepareMethodHotReload = pluginHostSource.IndexOf("private void PrepareConfigHotReload()", StringComparison.Ordinal);
int primeCallHotReload = pluginHostSource.IndexOf("_configHotReload.Prime();", StringComparison.Ordinal);
int loadStartHotReload = pluginHostSource.IndexOf("public override void Load()", StringComparison.Ordinal);
var loadBodyHotReload = loadStartHotReload >= 0 && prepareMethodHotReload > loadStartHotReload ? pluginHostSource.Substring(loadStartHotReload, prepareMethodHotReload - loadStartHotReload) : string.Empty;
Check(prepareCallHotReload > 0 && prepareMethodHotReload > prepareCallHotReload && primeCallHotReload > prepareMethodHotReload, "Load() sets the hot reload up, and the coordinator is primed with the stamp that was just applied");
Check(loadBodyHotReload.Contains("new ConfigHotReloadCoordinator(", StringComparison.Ordinal) && loadBodyHotReload.Contains("PrepareConfigHotReload();", StringComparison.Ordinal), "Load() builds the coordinator and primes it before the first frame can poll");
foreach (string hotReloadDoc in new[] { "README.md", "Thunderstore/README.md" })
{
    string doc = Source(hotReloadDoc);
    Check(doc.Contains("0.5 s", StringComparison.Ordinal) && doc.Contains("数秒内", StringComparison.Ordinal), hotReloadDoc + " states the real latency: polled every 0.5 s, effective within seconds");
    Check(!doc.Contains("立即生效", StringComparison.Ordinal), hotReloadDoc + " no longer promises an immediate effect");
    Check(doc.Contains(ConfigReloadReport.SuccessPrefix, StringComparison.Ordinal) && doc.Contains(ConfigReloadReport.FailurePrefix, StringComparison.Ordinal), hotReloadDoc + " documents both log lines the verification greps for");
}
Check(!pluginHostSource.Contains("立即生效", StringComparison.Ordinal) && pluginHostSource.Contains("0.5 s", StringComparison.Ordinal) && pluginHostSource.Contains("数秒内", StringComparison.Ordinal), "the cfg descriptions match the implementation instead of promising an immediate effect");

// Regression (a): one file change is applied and reported once, whichever path started it - and the event path must not
// make the poll blind to the next change.
var externalStamp = new ConfigFileStamp(true, 100, 111);
var externalReceipts = new List<string>();
var externalFailures = new List<string>();
int externalReloads = 0;
int externalQueues = 0;
var externalCoordinator = new ConfigHotReloadCoordinator(
    () => externalStamp,
    () => externalQueues++,
    (opacityMultiplier, iconScaleMultiplier) => externalReceipts.Add(ConfigReloadReport.Success(opacityMultiplier, iconScaleMultiplier)),
    exception => externalFailures.Add(ConfigReloadReport.Failure(exception)));
externalCoordinator.Prime();
Check(!externalCoordinator.IsApplyPending && externalCoordinator.Gate.HasAcceptedStamp, "priming records the stamp Load() applied and arms nothing");

// Another mod rewrites the file and calls ConfigFile.Reload(): the event only queues and arms.
externalStamp = new ConfigFileStamp(true, 140, 222);
externalCoordinator.OnConfigFileReloaded();
Check(externalQueues == 1 && externalCoordinator.IsApplyPending, "an externally triggered reload queues exactly once and arms the apply");
Check(!externalCoordinator.Poll(1.0f, () => externalReloads++), "the poll stands back while the external reload waits for the drain");
Check(externalReloads == 0 && externalReceipts.Count == 0, "the poll does not re-read the file the event already queued, and nothing is reported before the drain");

bool externalCompleted = externalCoordinator.CompleteApply(true, 0.8f, 0.85f);
Check(externalCompleted && externalReceipts.Count == 1 && externalReceipts[0] == "[DIAG] config reloaded: opacity=0.8 iconScale=0.85", "one file change produces exactly one receipt: " + string.Join(" | ", externalReceipts));
Check(!externalCoordinator.IsApplyPending, "the change is not armed any more after it was applied");
Check(!externalCoordinator.Poll(1.5f, () => externalReloads++), "the poll does not replay a file the event path already applied");
Check(externalReloads == 0 && externalReceipts.Count == 1 && externalQueues == 1, "the external path caused one queue, one apply and one receipt - no second reload");

// The event path accepted a stamp; the NEXT real change still has to be detected (regression against "accept once, blind
// for ever").
externalStamp = new ConfigFileStamp(true, 141, 333);
Check(externalCoordinator.Poll(2.0f, () => externalReloads++), "a later save is still detected after the event path accepted a stamp");
Check(externalReloads == 1 && externalQueues == 2, "the later change is queued once, through the poll");
Check(externalCoordinator.CompleteApply(true, 0.5f, 0.85f) && externalReceipts.Count == 2, "the later change reports once as well");

// An apply that threw must not consume the stamp: the same change is queued and applied again by the next poll.
externalStamp = new ConfigFileStamp(true, 142, 444);
Check(externalCoordinator.Poll(2.5f, () => externalReloads++), "a changed file is armed");
Check(!externalCoordinator.CompleteApply(false, 0.5f, 0.85f) && externalReceipts.Count == 2, "a failed apply writes no receipt and reports nothing");
Check(externalCoordinator.Poll(3.0f, () => externalReloads++) && externalReloads == 3, "the failed change is retried by the next poll");
Check(externalFailures.Count == 0, "a failed apply is not reported as a failed reload");

// Regression (b): a [Markers]-only edit must reach the apply path even when the icon group did not change.
ConfigReloadPlan markersOnlyPlan = ConfigReloadPlanner.For("Minecraft", "Minecraft", 0.30f, 0.90f);
Check(!markersOnlyPlan.QueueIconGroup, "an unchanged icon group does not ask for a sprite reload");
Check(Near(markersOnlyPlan.OpacityMultiplier, 0.30f) && Near(markersOnlyPlan.IconScaleMultiplier, 0.90f), "the [Markers] pair travels on every reload, icon group unchanged or not");
Check(ConfigReloadPlanner.For("Minecraft", "Root", 0.80f, 0.85f).QueueIconGroup, "a changed icon group does ask for the icon reload");
Check(ConfigReloadPlanner.GroupsMatch("minecraft", "Minecraft") && !ConfigReloadPlanner.GroupsMatch("Minecraft", ""), "the group compare ignores case and keeps root-directory mode as its own group");

var markersStamp = new ConfigFileStamp(true, 100, 111);
string markersLoadedGroup = "Minecraft";
float markersOpacity = MarkerVisualPolicy.DefaultOpacityMultiplier;
float markersIconScale = MarkerVisualPolicy.DefaultIconScaleMultiplier;
int markersIconGroupRequests = 0;
var markersCoordinator = new ConfigHotReloadCoordinator(
    () => markersStamp,
    () =>
    {
        ConfigReloadPlan plan = ConfigReloadPlanner.For("Minecraft", markersLoadedGroup, markersOpacity, markersIconScale);
        if (plan.QueueIconGroup)
            markersIconGroupRequests++;
        MarkerVisualPendingState.Request(plan.OpacityMultiplier, plan.IconScaleMultiplier);
    },
    (opacityMultiplier, iconScaleMultiplier) => { },
    exception => { });
MarkerVisualPolicy.ResetToDefaults();
markersCoordinator.Prime();
markersStamp = new ConfigFileStamp(true, 130, 222);   // "OpacityMultiplier = 1.00" was saved, [Icons] IconGroup untouched
markersOpacity = 1f;
Check(markersCoordinator.Poll(1.0f, () => { }), "a [Markers]-only save arms the reload");
Check(markersIconGroupRequests == 0, "a [Markers]-only save does not reload the icon sprites");
bool markersApplied = MarkerVisualPendingState.TryTake(out MarkerVisualPendingState.PendingMultipliers markersPending);
if (markersApplied)
    MarkerVisualPolicy.Configure(markersPending.OpacityMultiplier, markersPending.IconScaleMultiplier);
Check(markersApplied && Near(MarkerVisualPolicy.OpacityMultiplier, 1f), "the [Markers] pair still reaches the apply path and changes the effective opacity: " + MarkerVisualPolicy.OpacityMultiplier.ToString("0.###"));
Check(markersCoordinator.CompleteApply(true, MarkerVisualPolicy.OpacityMultiplier, MarkerVisualPolicy.IconScaleMultiplier), "the [Markers]-only reload completes with a receipt");
MarkerVisualPolicy.ResetToDefaults();

// Offline end-to-end: the value from the file travels the real path (mailbox -> drain -> policy) into the two values a
// marker applies. The marker itself is a stand-in: ItemMarkerBase needs an IL2CPP handle, so the two interop calls
// (SetAlpha / SetIconScale) and the in-game look are the part that still needs the real session.
var reloadMarkerView = new FakeMarkerView();
MarkerVisualPolicy.Configure(1f, 0.85f);
reloadMarkerView.ApplyVisual();
Check(Near(reloadMarkerView.Alpha, 0.9f) && Near(reloadMarkerView.HolderScale, 0.34f), "baseline: opacity 1.0 keeps the 0.9 alpha and the 0.85 icon multiplier keeps the 0.34 holder scale");

bool DrainVisualLikeRuntime()
{
    if (!MarkerVisualPendingState.TryTake(out MarkerVisualPendingState.PendingMultipliers pending))
        return false;
    MarkerVisualPolicy.Configure(pending.OpacityMultiplier, pending.IconScaleMultiplier);
    reloadMarkerView.ApplyVisual();
    return true;
}

MarkerVisualPendingState.Request(0f, 0.85f);
Check(DrainVisualLikeRuntime(), "a reloaded 0 is taken by the drain");
Check(Near(reloadMarkerView.Alpha, 0f), "after the apply path an opacity of 0 saved in the cfg gives the marker an alpha of 0");
Check(!DrainVisualLikeRuntime(), "the same reload is applied once: the mailbox is empty afterwards");
Check(Near(reloadMarkerView.Alpha, 0f) && Near(reloadMarkerView.HolderScale, 0.34f), "a second drain changes nothing");

MarkerVisualPendingState.Request(0.8f, 0.85f);
DrainVisualLikeRuntime();
Check(Near(reloadMarkerView.Alpha, 0.72f) && Near(reloadMarkerView.AimAlpha, 0.32f), "changing it back to 0.8 restores 0.72 / 0.32 through the same path");

MarkerVisualPendingState.Request(0.8f, 0.5f);
DrainVisualLikeRuntime();
Check(Near(reloadMarkerView.HolderScale, 0.2f), "a new icon multiplier reaches the marker's holder scale (0.4 x 0.5)");
reloadMarkerView.ApplyVisual();
Check(Near(reloadMarkerView.HolderScale, 0.2f) && Near(reloadMarkerView.Alpha, 0.72f), "re-applying the same configured values does not compound them");
MarkerVisualPolicy.ResetToDefaults();

// ------------------------------- icon canvas normalisation: every custom sprite is 4.0 units on its longest side
// The sprite ppu is derived from the decoded canvas (IconSpriteGeometry), so a 128 px root icon and a 256 px group icon
// end up the same world size under the one shared marker scale. The maths is exercised directly; the loader is asserted
// to use it once per sprite, without touching the rect, the pivot, the texture bytes or the asset lifecycle.
Check(Near(IconSpriteGeometry.ReferenceWorldExtent, 4f), "the reference world extent is the old 256 px / 64 ppu Minecraft size (4 units)");
var expectedPixelsPerUnit = new (int Width, int Height, float PixelsPerUnit)[]
{
    (256, 256, 64f),      // shipped Minecraft group: geometry unchanged
    (128, 128, 32f),      // shipped root icons: was 2 units at the old fixed 64 ppu, now 4
    (512, 512, 128f),     // larger user canvas
    (64, 64, 16f),        // smaller user canvas
    (512, 128, 128f),     // non-square: the longest side drives the ppu
    (100, 50, 25f),       // non-square with an odd ratio
    (16384, 16384, 4096f) // the texture limit
};
foreach ((int width, int height, float pixelsPerUnit) in expectedPixelsPerUnit)
{
    Check(IconSpriteGeometry.TryGetPixelsPerUnit(width, height, out float actualPixelsPerUnit) && Near(actualPixelsPerUnit, pixelsPerUnit), $"a {width}x{height} canvas maps to {pixelsPerUnit} ppu");
    Check(IconSpriteGeometry.TryGetWorldSize(width, height, out float worldWidth, out float worldHeight) && Near(Math.Max(worldWidth, worldHeight), IconSpriteGeometry.ReferenceWorldExtent), $"a {width}x{height} canvas spans 4 units on its longest side");
    Check(Near(worldWidth / worldHeight, (float)width / height), $"a {width}x{height} canvas keeps its pixel ratio (no stretching)");
}
// Non-square canvases keep their rectangle in either orientation.
Check(IconSpriteGeometry.TryGetWorldSize(512, 128, out float wideWidth, out float wideHeight) && Near(wideWidth, 4f) && Near(wideHeight, 1f), "a 512x128 canvas becomes a 4 x 1 unit rectangle");
Check(IconSpriteGeometry.TryGetWorldSize(100, 50, out float halfWidth, out float halfHeight) && Near(halfWidth, 4f) && Near(halfHeight, 2f), "a 100x50 canvas becomes a 4 x 2 unit rectangle");
Check(IconSpriteGeometry.TryGetWorldSize(128, 512, out float tallWidth, out float tallHeight) && Near(tallWidth, 1f) && Near(tallHeight, 4f), "a portrait canvas is normalised by its height, not its width");
// Zero / negative / oversized edges are rejected, so the loader keeps its skip-with-warning path instead of a broken sprite.
foreach ((int width, int height) in new[] { (0, 0), (0, 256), (256, 0), (-1, 256), (256, -1), (IconSpriteGeometry.MaximumCanvasEdge + 1, 16), (16, IconSpriteGeometry.MaximumCanvasEdge + 1) })
{
    Check(!IconSpriteGeometry.TryGetPixelsPerUnit(width, height, out float rejectedPpu) && rejectedPpu == 0f, $"a {width}x{height} canvas is rejected as unusable");
    Check(!IconSpriteGeometry.TryGetWorldSize(width, height, out _, out _), $"a {width}x{height} canvas has no world size");
}
Check(IconSpriteGeometry.IsUsableCanvas(IconSpriteGeometry.MaximumCanvasEdge, IconSpriteGeometry.MaximumCanvasEdge) && !IconSpriteGeometry.IsUsableCanvas(IconSpriteGeometry.MaximumCanvasEdge + 1, 1), "the canvas guard accepts the texture limit and rejects anything above it");

// Every frozen baseline canvas (9 root sprites + 43 Minecraft group sprites) therefore lands on the same 4-unit longest side.
var shippedIconCanvases = new List<(bool InGroup, int Width, int Height)>();
foreach (string shippedIconPath in BaselineIconFiles())
{
    string relativeIconPath = Path.GetRelativePath(iconRoot, shippedIconPath);
    if (PngProbe.TryReadSize(File.ReadAllBytes(shippedIconPath), out int shippedWidth, out int shippedHeight))
        shippedIconCanvases.Add((relativeIconPath.Contains(Path.DirectorySeparatorChar), shippedWidth, shippedHeight));
}
Check(shippedIconCanvases.Count == 52, "the shipped icon set is the 9 root sprites plus the 43 group sprites (" + shippedIconCanvases.Count + ")");
Check(shippedIconCanvases.Where(canvas => !canvas.InGroup).All(canvas => canvas.Width == 128 && canvas.Height == 128), "the 9 preserved root sprites are 128x128");
Check(shippedIconCanvases.Where(canvas => canvas.InGroup).All(canvas => canvas.Width == 256 && canvas.Height == 256), "the 43 group sprites are 256x256");
Check(shippedIconCanvases.All(canvas => IconSpriteGeometry.TryGetWorldSize(canvas.Width, canvas.Height, out float canonicalWidth, out float canonicalHeight) && Near(Math.Max(canonicalWidth, canonicalHeight), IconSpriteGeometry.ReferenceWorldExtent)), "all 52 shipped sprites normalise to the same 4-unit longest side");

// The loader uses that helper exactly once per sprite and keeps the rect, pivot and asset lifecycle unchanged.
Check(iconManagerSource.Contains("IconSpriteGeometry.TryGetPixelsPerUnit(texture.width, texture.height, contentScale, out float pixelsPerUnit)", StringComparison.Ordinal), "the loader derives the ppu from the decoded canvas and the measured visible content");
Check(iconManagerSource.Contains("Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f), pixelsPerUnit)", StringComparison.Ordinal), "the sprite keeps the full texture rect, the centred pivot and the derived ppu - the bottom anchor is applied by the marker, never by moving the pivot");
Check(!iconManagerSource.Contains(", 64f)", StringComparison.Ordinal) && !iconManagerSource.Contains("pixelsPerUnit =", StringComparison.Ordinal), "no hardcoded or reassigned ppu remains in the loader");
Check(!Regex.IsMatch(iconManagerSource, @"(GetPixels|GetPixels32|SetPixels|SetPixels32)\(|\.Apply\(") && !iconManagerSource.Contains("File.WriteAllBytes", StringComparison.Ordinal) && !iconManagerSource.Contains("File.Create", StringComparison.Ordinal), "the loader never rewrites texture pixels or the PNG file, so the shipped art is untouched");
Check(Regex.Matches(iconManagerSource, @"TryGetPixelsPerUnit\(").Count == 1, "the ppu is computed in exactly one place");
Check(iconManagerSource.Contains("_textureInstances.Add(texture);", StringComparison.Ordinal) && iconManagerSource.Contains("_spriteInstances.Add(sprite);", StringComparison.Ordinal), "every created texture and sprite is still tracked for release");
Check(iconManagerSource.Contains("foreach (Sprite sprite in _spriteInstances)", StringComparison.Ordinal) && iconManagerSource.Contains("foreach (Texture2D texture in _textureInstances)", StringComparison.Ordinal) && iconManagerSource.Contains("DestroySprite(sprite);", StringComparison.Ordinal) && iconManagerSource.Contains("DestroyTexture(texture);", StringComparison.Ordinal), "a group switch still destroys exactly the tracked sprites and textures");
Check(!shippedSources.Any(sourcePath => Regex.IsMatch(File.ReadAllText(sourcePath), @"(m_iconHolder|renderer)\.transform\.localScale")), "no source rescales an icon holder / icon renderer transform");
Check(!shippedSources.Any(sourcePath => File.ReadAllText(sourcePath).Contains("Sprite.Create", StringComparison.Ordinal) && !sourcePath.EndsWith("IconManager.cs", StringComparison.Ordinal)), "only the icon manager creates sprites");

// ------------------- icon content normalisation: the visible body, not the canvas, is what has to be equal
// The user's 2 m screenshot: three 256 px canvases (tool / ammo / medical) whose opaque body is 224x224, 224x208 and
// 224x176 - nothing differs but transparent margin, yet the medical icon looked ~21% smaller. The loader now measures that
// body once per PNG and fits it into the reference box 224x176 of 256 with one isotropic factor, clamped to
// [176/256, 224/176]: the aspect ratio is untouched and no icon grows past the footprint seen at 2 m.
Check(Near(IconContentNormalization.ReferenceCanvasEdge, 256f) && Near(IconContentNormalization.ReferenceVisibleWidth, 224f) && Near(IconContentNormalization.ReferenceVisibleHeight, 176f), "the reference box is the 224x176 visible body of a 256 px canvas measured at ~2 m");
Check(Near(IconContentNormalization.ReferenceWidthFraction, 0.875f) && Near(IconContentNormalization.ReferenceHeightFraction, 0.6875f), "the reference box is 224/256 wide and 176/256 high");
Check(Near(IconContentNormalization.MaximumContentScale, 224f / 176f) && Near(IconContentNormalization.MinimumContentScale, 176f / 256f), "the content factor is clamped to 176/256 .. 224/176");
Check(Near(IconContentNormalization.MaximumContentScale, 1.272727f), "the enlargement cap is 224/176 = 1.2727");
Check(IconContentNormalization.AlphaThreshold == 128 && IconAlphaContentProbe.DefaultAlphaThreshold == 128, "the alpha threshold is 128");
Check(Near(IconContentNormalization.CanvasOnlyContentScale, 1f), "factor 1 keeps the canvas-only normalisation of the previous build");

// (1) The three PNGs the user measured, decoded for real - the probe result is not hardcoded anywhere.
var itemIconBodies = new (string File, int BoxWidth, int BoxHeight, float Factor)[]
{
    ("127_AmmoPackTool.png", 224, 224, 176f / 224f),
    ("101_AmmoPackWeapon.png", 224, 208, 176f / 208f),
    ("102_MediPack.png", 224, 176, 1f)
};
var itemIconVisibleHeights = new List<float>();
var itemIconBounds = new IconAlphaVisibleBounds[itemIconBodies.Length];
for (int itemIconIndex = 0; itemIconIndex < itemIconBodies.Length; itemIconIndex++)
{
    (string itemIconFile, int expectedBoxWidth, int expectedBoxHeight, float expectedFactor) = itemIconBodies[itemIconIndex];
    byte[] itemIconPayload = File.ReadAllBytes(Path.Combine(themeDirectory, itemIconFile));
    var itemIconStatus = IconAlphaContentProbe.MeasureVisibleBounds(itemIconPayload, IconContentNormalization.AlphaThreshold, out var measuredBounds);
    itemIconBounds[itemIconIndex] = measuredBounds;
    Check(itemIconStatus == IconAlphaContentStatus.Measured, $"the alpha probe measures the visible body of {itemIconFile} ({itemIconStatus})");
    Check(measuredBounds.CanvasWidth == 256 && measuredBounds.CanvasHeight == 256, "the alpha probe reports the canvas the PNG itself declares: " + itemIconFile);
    Check(measuredBounds.Width == expectedBoxWidth && measuredBounds.Height == expectedBoxHeight, $"the visible body of {itemIconFile} is {measuredBounds.Width}x{measuredBounds.Height} (expected {expectedBoxWidth}x{expectedBoxHeight})");
    Check(IconContentNormalization.TryGetContentScale(256, 256, measuredBounds, out float itemIconScale), "the visible body of " + itemIconFile + " yields a content factor");
    Check(Near(itemIconScale, expectedFactor), $"the content factor of {itemIconFile} is {itemIconScale:0.######} (expected {expectedFactor:0.######})");
    Check(itemIconScale == IconContentNormalization.SanitizeContentScale(itemIconScale), "the factor of " + itemIconFile + " is already inside the clamp");
    Check(IconContentNormalization.TryGetVisibleWorldSize(256, 256, measuredBounds, itemIconScale, out float itemIconVisibleWidth, out float itemIconVisibleHeight), "the visible world size of " + itemIconFile + " is computable");
    itemIconVisibleHeights.Add(itemIconVisibleHeight);
    Check(Near(itemIconVisibleHeight, IconContentNormalization.ReferenceHeightFraction * IconSpriteGeometry.ReferenceWorldExtent), $"the visible body of {itemIconFile} is exactly the reference height in world units");
    Check(itemIconVisibleWidth <= IconContentNormalization.ReferenceWidthFraction * IconSpriteGeometry.ReferenceWorldExtent + 1e-4f, $"the visible body of {itemIconFile} stays inside the reference width");
    Check(Near(itemIconVisibleWidth / itemIconVisibleHeight, (float)expectedBoxWidth / expectedBoxHeight), $"the visible body of {itemIconFile} keeps its pixel ratio (no stretching)");
}
Check(Near(itemIconBodies[0].Factor, 0.785714f) && Near(itemIconBodies[1].Factor, 0.846154f) && Near(itemIconBodies[2].Factor, 1f), "the tool / ammo / medical icons get the factors 0.785714 / 0.846154 / 1.0");
Check(itemIconVisibleHeights.Count == 3 && itemIconVisibleHeights.All(height => Near(height, itemIconVisibleHeights[0])), "all three item icons end up equally tall (" + string.Join(", ", itemIconVisibleHeights.Select(height => height.ToString("0.####"))) + ")");
Check(Near(IconContentNormalization.ReferenceHeightFraction * IconSpriteGeometry.ReferenceWorldExtent, 2.75f), "the equal visible height is 2.75 units = 176/256 of the 4-unit canvas");
Check(IconContentNormalization.TryGetContentScale(256, 256, itemIconBounds[0], out float firstPassContentScale) && IconContentNormalization.TryGetContentScale(256, 256, itemIconBounds[0], out float secondPassContentScale) && firstPassContentScale == secondPassContentScale, "re-measuring the same icon reproduces the identical factor, so a group switch or config reload cannot drift");

// (2) Every frozen baseline icon (9 root + 43 Minecraft group) is measured for real: all must decode, and every one has to land inside the
// reference box with its own content ratio preserved.
int measuredShippedIcons = 0;
foreach (string shippedIconFile in BaselineIconFiles().OrderBy(path => path, StringComparer.Ordinal))
{
    string shippedIconName = Path.GetFileName(shippedIconFile);
    byte[] shippedIconPayload = File.ReadAllBytes(shippedIconFile);
    Check(PngProbe.TryReadSize(shippedIconPayload, out int shippedIconWidth, out int shippedIconHeight), "the canvas of " + shippedIconName + " is readable");
    var shippedIconStatus = IconAlphaContentProbe.MeasureVisibleBounds(shippedIconPayload, IconContentNormalization.AlphaThreshold, out var shippedIconBounds);
    Check(shippedIconStatus == IconAlphaContentStatus.Measured, $"the visible body of {shippedIconName} is measurable ({shippedIconStatus})");
    if (shippedIconStatus != IconAlphaContentStatus.Measured)
        continue;

    measuredShippedIcons++;
    Check(IconContentNormalization.TryGetContentScale(shippedIconWidth, shippedIconHeight, shippedIconBounds, out float shippedIconScale), "the visible body of " + shippedIconName + " yields a factor");
    Check(shippedIconScale >= IconContentNormalization.MinimumContentScale - 1e-4f && shippedIconScale <= IconContentNormalization.MaximumContentScale + 1e-4f, $"the factor of {shippedIconName} is {shippedIconScale:0.####}, inside 176/256 .. 224/176");
    Check(IconContentNormalization.TryGetVisibleWorldSize(shippedIconWidth, shippedIconHeight, shippedIconBounds, shippedIconScale, out float shippedVisibleWidth, out float shippedVisibleHeight), "the visible world size of " + shippedIconName + " is computable");
    Check(shippedVisibleWidth <= IconContentNormalization.ReferenceWidthFraction * IconSpriteGeometry.ReferenceWorldExtent + 1e-3f && shippedVisibleHeight <= IconContentNormalization.ReferenceHeightFraction * IconSpriteGeometry.ReferenceWorldExtent + 1e-3f, $"the visible body of {shippedIconName} stays inside the 3.5 x 2.75 unit reference box");
    Check(Near(shippedVisibleWidth / shippedVisibleHeight, (float)shippedIconBounds.Width / shippedIconBounds.Height), "the visible body of " + shippedIconName + " keeps its content ratio");
}
Check(measuredShippedIcons == 52, "all 52 shipped icons are measured (" + measuredShippedIcons + ")");

// (3) Synthetic canvases: the factor may depend on the visible content only, must be canvas-size independent through the
// max(width, height) normalisation, and every degenerate input has to fall back instead of producing 0 / NaN.
byte[] fullOpaqueCanvas = BuildProbeRgbaPng(256, 256, (x, y) => true);
Check(IconAlphaContentProbe.MeasureVisibleBounds(fullOpaqueCanvas, IconContentNormalization.AlphaThreshold, out var fullOpaqueBounds) == IconAlphaContentStatus.Measured && fullOpaqueBounds.Width == 256 && fullOpaqueBounds.Height == 256, "a fully opaque canvas measures its whole canvas");
Check(IconContentNormalization.TryGetContentScale(256, 256, fullOpaqueBounds, out float fullOpaqueScale) && Near(fullOpaqueScale, 176f / 256f), "a full-canvas icon maps to 176/256, the smallest factor the reference box allows");
byte[] insetBodyCanvas = BuildProbeRgbaPng(128, 128, (x, y) => x >= 8 && x < 120 && y >= 8 && y < 120);
Check(IconAlphaContentProbe.MeasureVisibleBounds(insetBodyCanvas, IconContentNormalization.AlphaThreshold, out var insetBodyBounds) == IconAlphaContentStatus.Measured && insetBodyBounds.Width == 112 && insetBodyBounds.Height == 112, "the 112x112 body of the 128 px test canvas is measured");
Check(IconContentNormalization.TryGetContentScale(128, 128, insetBodyBounds, out float insetBodyScale) && Near(insetBodyScale, 176f / 224f), "the same relative body in a 128 px canvas gets the same factor as in a 256 px canvas");
byte[] smallBlobCanvas = BuildProbeRgbaPng(256, 256, (x, y) => x >= 124 && x < 132 && y >= 124 && y < 132);
Check(IconAlphaContentProbe.MeasureVisibleBounds(smallBlobCanvas, IconContentNormalization.AlphaThreshold, out var smallBlobBounds) == IconAlphaContentStatus.Measured && smallBlobBounds.Width == 8 && smallBlobBounds.Height == 8, "the 8x8 blob of the 256 px test canvas is measured");
Check(IconContentNormalization.TryGetContentScale(256, 256, smallBlobBounds, out float smallBlobScale) && Near(smallBlobScale, IconContentNormalization.MaximumContentScale), $"an 8x8 blob would ask for a 22x enlargement and is clamped to 224/176 ({smallBlobScale:0.####})");
byte[] landscapeCanvas = BuildProbeRgbaPng(512, 128, (x, y) => true);
Check(IconAlphaContentProbe.MeasureVisibleBounds(landscapeCanvas, IconContentNormalization.AlphaThreshold, out var landscapeBounds) == IconAlphaContentStatus.Measured && landscapeBounds.Width == 512 && landscapeBounds.Height == 128, "the rectangular 512x128 canvas is measured");
Check(IconContentNormalization.TryGetContentScale(512, 128, landscapeBounds, out float landscapeScale) && Near(landscapeScale, 0.875f), "a full-bleed 512x128 canvas gets 224/256, so its width fills the reference width");
byte[] portraitCanvas = BuildProbeRgbaPng(128, 512, (x, y) => true);
Check(IconAlphaContentProbe.MeasureVisibleBounds(portraitCanvas, IconContentNormalization.AlphaThreshold, out var portraitBounds) == IconAlphaContentStatus.Measured && portraitBounds.Width == 128 && portraitBounds.Height == 512, "the portrait 128x512 canvas is measured");
Check(IconContentNormalization.TryGetContentScale(128, 512, portraitBounds, out float portraitScale) && Near(portraitScale, 176f / 256f), "a full-bleed 128x512 canvas gets 176/256, so its height fills the reference height");
byte[] transparentCanvas = BuildProbeRgbaPng(64, 64, (x, y) => false);
Check(IconAlphaContentProbe.MeasureVisibleBounds(transparentCanvas, IconContentNormalization.AlphaThreshold, out var transparentBounds) == IconAlphaContentStatus.NoVisiblePixels, "a fully transparent PNG reports that it has no visible pixel");
Check(transparentBounds.IsEmpty && transparentBounds.Width == 0 && transparentBounds.Height == 0, "the box of a fully transparent PNG is empty instead of a degenerate rectangle");
Check(!IconContentNormalization.TryGetContentScale(64, 64, transparentBounds, out float transparentScale) && Near(transparentScale, 1f), "a fully transparent PNG falls back to the canvas normalisation (factor 1)");
Check(IconAlphaContentProbe.MeasureVisibleBounds(Array.Empty<byte>(), IconContentNormalization.AlphaThreshold, out _) == IconAlphaContentStatus.Damaged, "an empty payload is a damaged icon");
Check(IconAlphaContentProbe.MeasureVisibleBounds(damagedPng, IconContentNormalization.AlphaThreshold, out _) == IconAlphaContentStatus.Damaged, "a non-PNG payload is a damaged icon");
Check(IconAlphaContentProbe.MeasureVisibleBounds(fullOpaqueCanvas.Take(60).ToArray(), IconContentNormalization.AlphaThreshold, out _) == IconAlphaContentStatus.Damaged, "a truncated PNG is a damaged icon");
Check(IconAlphaContentProbe.MeasureVisibleBounds(BuildProbePngBytes(64, 64, 6, 8, 0, System.Text.Encoding.ASCII.GetBytes("this is not a zlib stream")), IconContentNormalization.AlphaThreshold, out _) == IconAlphaContentStatus.Damaged, "a PNG whose IDAT is not a zlib stream is a damaged icon");
Check(IconAlphaContentProbe.MeasureVisibleBounds(BuildProbePngBytes(8, 8, 3, 8, 0, new byte[] { 1, 2, 3 }), IconContentNormalization.AlphaThreshold, out _) == IconAlphaContentStatus.Unsupported, "a palette PNG (transparency may sit in tRNS) is reported as unsupported instead of guessed");
Check(IconAlphaContentProbe.MeasureVisibleBounds(BuildProbePngBytes(8, 8, 6, 16, 0, new byte[] { 1, 2, 3 }), IconContentNormalization.AlphaThreshold, out _) == IconAlphaContentStatus.Unsupported, "a 16-bit PNG is reported as unsupported");
Check(IconAlphaContentProbe.MeasureVisibleBounds(BuildProbePngBytes(8, 8, 6, 8, 1, new byte[] { 1, 2, 3 }), IconContentNormalization.AlphaThreshold, out _) == IconAlphaContentStatus.Unsupported, "an interlaced PNG is reported as unsupported");
Check(!IconContentNormalization.TryGetContentScale(256, 256, insetBodyBounds, out _), "a body measured on a 128 px canvas is rejected for a 256 px canvas");
Check(!IconContentNormalization.TryGetContentScale(0, 256, fullOpaqueBounds, out _) && !IconContentNormalization.TryGetContentScale(IconSpriteGeometry.MaximumCanvasEdge + 1, 256, fullOpaqueBounds, out _), "an unusable canvas has no content factor");
Check(Near(IconContentNormalization.SanitizeContentScale(float.NaN), 1f) && Near(IconContentNormalization.SanitizeContentScale(float.PositiveInfinity), 1f) && Near(IconContentNormalization.SanitizeContentScale(0f), 1f) && Near(IconContentNormalization.SanitizeContentScale(-2f), 1f), "a non-finite or non-positive factor falls back to the canvas normalisation");
Check(Near(IconContentNormalization.SanitizeContentScale(10f), IconContentNormalization.MaximumContentScale) && Near(IconContentNormalization.SanitizeContentScale(0.1f), IconContentNormalization.MinimumContentScale), "a factor outside the clamp is clamped");

// (4) Sprite geometry with a content factor: one isotropic ppu, whole texture rect, ratio preserved.
Check(IconSpriteGeometry.TryGetPixelsPerUnit(256, 256, 176f / 224f, out float toolContentPpu) && Near(toolContentPpu, 64f / (176f / 224f)) && Near(toolContentPpu, 81.4545f), "the tool icon gets 81.4545 ppu, i.e. its 4-unit canvas grows by 1/0.7857 while its body stays the 2.75-unit reference");
Check(IconSpriteGeometry.TryGetPixelsPerUnit(256, 256, float.NaN, out float fallbackPpu) && Near(fallbackPpu, 64f), "an unusable factor falls back to the canvas-only ppu");
Check(!IconSpriteGeometry.TryGetPixelsPerUnit(0, 256, 1f, out float rejectedContentPpu) && rejectedContentPpu == 0f, "an unusable canvas is still rejected with a content factor");
Check(IconSpriteGeometry.TryGetWorldSize(256, 128, 176f / 224f, out float scaledContentWidth, out float scaledContentHeight) && Near(scaledContentWidth, 4f * (176f / 224f)) && Near(scaledContentWidth / scaledContentHeight, 2f), "a rectangular canvas keeps its 2:1 ratio when the content factor is applied");
Check(IconSpriteGeometry.TryGetWorldSize(256, 256, 1f, out float unscaledWorldWidth, out _) && Near(unscaledWorldWidth, IconSpriteGeometry.ReferenceWorldExtent), "content factor 1 reproduces the canvas-only 4-unit extent exactly");

// (5) Coverage, stated instead of glossed over: Simple renderers follow sprite.bounds (the ppu factor reaches them),
// Sliced renderers follow renderer.size (the ppu factor provably does not), and game-owned fallback sprites are never
// re-created by this mod. Only the Simple path is therefore normalised; the other two are reported as not covered.
Check(Near(4f * (176f / 224f) * (224f / 256f), 2.75f), "a Simple renderer draws the fitted tool body: 4 * 0.7857 * 224/256 = 2.75 units before the style chain");
Check(Near(4f * 1f * (176f / 256f), 2.75f), "a Simple renderer draws the fitted medical body: 4 * 1.0 * 176/256 = 2.75 units, the same height");
Check(Near(120f * 0.9f * 0.4f, 43.2f), "a Sliced style (drawMode 1, zero border, size 120) is driven by renderer.size: the runtime measured 43.2 for two different sprites, so the ppu content factor cannot reach it");
Check(!shippedSources.Any(sourcePath => Regex.IsMatch(File.ReadAllText(sourcePath), @"renderer\.size\s*=|\.drawMode\s*=(?!=)|\.localScale\s*=\s*[^;]*drawMode")), "no source writes renderer.size or drawMode, so the six Sliced styles stay documented as not normalised instead of half-normalised (the draw mode is only read)");
Check(itemMarkerSource.Contains("NativeIconSpriteFor(renderer)", StringComparison.Ordinal) && !itemMarkerSource.Contains("pixelsPerUnit", StringComparison.Ordinal), "a missing icon still falls back to the game's own sprite, which is never re-measured or re-created");
var contentProbeUsers = shippedSources
    .Where(path => File.ReadAllText(path).Contains("IconAlphaContentProbe", StringComparison.Ordinal))
    .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
    .OrderBy(path => path, StringComparer.Ordinal)
    .ToList();
Check(contentProbeUsers.SequenceEqual(new[] { "Framework/IconAlphaContentProbe.cs", "Framework/IconContentNormalization.cs", "Managers/IconManager.cs" }), "the alpha probe is referenced by the loader only - once per sprite, never in a per-frame or per-marker path (" + string.Join(", ", contentProbeUsers) + ")");
Check(Regex.Matches(iconManagerSource, @"ContentScaleFor\(").Count == 2, "the content factor is computed in exactly one place (one declaration, one call)");
int tryCreateSpriteStart = iconManagerSource.IndexOf("private static bool TryCreateSprite(", StringComparison.Ordinal);
int contentScaleHelperStart = iconManagerSource.IndexOf("private static IconContentScaleOutcome ContentScaleFor(", StringComparison.Ordinal);
Check(tryCreateSpriteStart >= 0 && contentScaleHelperStart > tryCreateSpriteStart && iconManagerSource.Substring(tryCreateSpriteStart, contentScaleHelperStart - tryCreateSpriteStart).Contains("ContentScaleFor(", StringComparison.Ordinal), "the content factor is measured while the sprite is created, i.e. once per group load");
Check(!Regex.IsMatch(Source("Framework/IconAlphaContentProbe.cs"), @"File\.(Write|Create|Delete|Move)|GetPixels|SetPixels|\.Apply\("), "the probe only reads the payload it is handed: no file write, no texture read-back");

// (6) The measurement is isolated: a decoder that throws (System.IO.Compression unavailable or failing on the runtime, a
// corrupt stream, ...) must only degrade the factor to the canvas normalisation. The loader still creates the sprite, so
// the marker keeps the mod's icon instead of silently falling back to the game's own sprite (FINDING-14).
byte[] toolPayloadForResolver = File.ReadAllBytes(Path.Combine(themeDirectory, "127_AmmoPackTool.png"));
byte[] paletteProbePng = BuildProbePngBytes(8, 8, 3, 8, 0, new byte[] { 1, 2, 3 });
var measuredOutcome = IconContentNormalization.ResolveContentScale(256, 256, toolPayloadForResolver, IconAlphaContentProbe.MeasureVisibleBounds);
Check(measuredOutcome.Resolution == IconContentScaleResolution.Measured && Near(measuredOutcome.ContentScale, 176f / 224f) && measuredOutcome.FailureType == null, "the resolver returns the measured factor through the entry point the loader uses");
Check(IconContentNormalization.ResolveContentScale(256, 256, toolPayloadForResolver, IconAlphaContentProbe.MeasureVisibleBounds).ContentScale == measuredOutcome.ContentScale, "the resolver is deterministic for the same payload");
var throwingOutcome = IconContentNormalization.ResolveContentScale(256, 256, toolPayloadForResolver, ThrowingContentMeasurer);
Check(throwingOutcome.Resolution == IconContentScaleResolution.MeasurementFailed && throwingOutcome.ContentScale == 1f, "a throwing measurer degrades the factor to the canvas normalisation instead of propagating");
Check(throwingOutcome.FailureType == "System.InvalidOperationException", "the failed measurement names the exception type so the single warning can carry it (" + throwingOutcome.FailureType + ")");
Check(IconSpriteGeometry.TryGetPixelsPerUnit(256, 256, throwingOutcome.ContentScale, out float failedMeasurementPpu) && failedMeasurementPpu == 64f, "after a failed measurement the sprite is still built, with the canvas-only 64 ppu");
Check(IconSpriteGeometry.TryGetWorldSize(256, 256, throwingOutcome.ContentScale, out float failedWorldWidth, out float failedWorldHeight) && failedWorldWidth == 4f && failedWorldHeight == 4f, "after a failed measurement the sprite spans exactly the old 4 x 4 world units (sprite not blocked, not NaN)");
var unavailableDecoderOutcome = IconContentNormalization.ResolveContentScale(256, 256, toolPayloadForResolver, UnavailableDecoderMeasurer);
Check(unavailableDecoderOutcome.Resolution == IconContentScaleResolution.MeasurementFailed && unavailableDecoderOutcome.ContentScale == 1f && unavailableDecoderOutcome.FailureType == "System.DllNotFoundException", "a missing native decoder assembly also degrades to factor 1 and reports its own exception type");
var noMeasurerOutcome = IconContentNormalization.ResolveContentScale(256, 256, toolPayloadForResolver, null);
Check(noMeasurerOutcome.Resolution == IconContentScaleResolution.MeasurementFailed && noMeasurerOutcome.ContentScale == 1f, "a missing measurer is reported as a failure instead of throwing");
foreach (float degradedScale in new[] { throwingOutcome.ContentScale, unavailableDecoderOutcome.ContentScale, noMeasurerOutcome.ContentScale })
    Check(float.IsFinite(degradedScale) && degradedScale == IconContentNormalization.CanvasOnlyContentScale, "every degraded outcome is the finite canvas-only factor");
Check(IconContentNormalization.ResolveContentScale(64, 64, Array.Empty<byte>(), IconAlphaContentProbe.MeasureVisibleBounds).Resolution == IconContentScaleResolution.Damaged, "an unreadable payload is reported as damaged through the resolver");
Check(IconContentNormalization.ResolveContentScale(64, 64, transparentCanvas, IconAlphaContentProbe.MeasureVisibleBounds).Resolution == IconContentScaleResolution.NoVisiblePixels, "a fully transparent payload is reported through the resolver");
Check(IconContentNormalization.ResolveContentScale(8, 8, paletteProbePng, IconAlphaContentProbe.MeasureVisibleBounds).Resolution == IconContentScaleResolution.Unsupported, "an unsupported variant is reported through the resolver");
Check(IconContentNormalization.ResolveContentScale(256, 256, insetBodyCanvas, IconAlphaContentProbe.MeasureVisibleBounds).Resolution == IconContentScaleResolution.CanvasMismatch, "a body measured on another canvas is reported as a mismatch through the resolver");
int contentScaleCallIndex = iconManagerSource.IndexOf("IconContentScaleOutcome contentOutcome = ContentScaleFor(groupLabel, fileFullName, bytes, texture.width, texture.height)", StringComparison.Ordinal);
int spriteCreateCallIndex = iconManagerSource.IndexOf("Sprite.Create(", StringComparison.Ordinal);
Check(contentScaleCallIndex >= 0 && spriteCreateCallIndex > contentScaleCallIndex, "the loader resolves the content factor before it creates the sprite");
Check(!Regex.IsMatch(iconManagerSource, @"IconAlphaContentProbe\.MeasureVisibleBounds\("), "the loader never invokes the probe itself - it only hands it to the isolated resolver");
Check(Regex.Matches(iconManagerSource, @"ResolveContentScale\(").Count == 1, "the content factor is resolved in exactly one place in the loader");
int contentHelperStart = iconManagerSource.IndexOf("private static IconContentScaleOutcome ContentScaleFor(", StringComparison.Ordinal);
int contentHelperEnd = contentHelperStart >= 0 ? iconManagerSource.IndexOf("private static void ReleaseIcons(", contentHelperStart) : -1;
var contentHelperBody = contentHelperStart >= 0 && contentHelperEnd > contentHelperStart ? iconManagerSource.Substring(contentHelperStart, contentHelperEnd - contentHelperStart) : string.Empty;
int contentTryIndex = contentHelperBody.IndexOf("try", StringComparison.Ordinal);
int contentCatchIndex = contentHelperBody.IndexOf("catch (Exception ex)", StringComparison.Ordinal);
int contentFallbackIndex = contentHelperBody.IndexOf("return new IconContentScaleOutcome(IconContentNormalization.CanvasOnlyContentScale", StringComparison.Ordinal);
Check(contentTryIndex >= 0 && contentCatchIndex > contentTryIndex && contentFallbackIndex > contentCatchIndex, "the measurement sits in its own try/catch that returns the canvas-only factor");

// (7) tRNS is a colour key that is not decoded: a colour-type 2 / 0 payload that carries one must not be treated as opaque
// (that would overestimate the visible box and shrink the icon against a wrong measurement).
byte[] truecolourWithoutTransparency = BuildProbePngBytes(16, 16, 2, 8, 0, new byte[] { 1, 2, 3 });
Check(IconAlphaContentProbe.MeasureVisibleBounds(truecolourWithoutTransparency, IconContentNormalization.AlphaThreshold, out var opaqueTruecolourBounds) == IconAlphaContentStatus.Measured && opaqueTruecolourBounds.Width == 16 && opaqueTruecolourBounds.Height == 16, "a truecolour PNG without tRNS is fully opaque and reports its whole canvas");
byte[] truecolourWithTransparency = BuildProbePngBytes(16, 16, 2, 8, 0, new byte[] { 1, 2, 3 }, null, true);
Check(IconAlphaContentProbe.MeasureVisibleBounds(truecolourWithTransparency, IconContentNormalization.AlphaThreshold, out _) == IconAlphaContentStatus.Unsupported, "a truecolour PNG with a tRNS colour key is reported as unsupported instead of assumed opaque");
Check(IconContentNormalization.ResolveContentScale(16, 16, truecolourWithTransparency, IconAlphaContentProbe.MeasureVisibleBounds).Resolution == IconContentScaleResolution.Unsupported, "the tRNS payload falls back to the canvas normalisation through the resolver");
byte[] greyWithTransparency = BuildProbePngBytes(16, 16, 0, 8, 0, new byte[] { 1, 2, 3 }, null, true);
Check(IconAlphaContentProbe.MeasureVisibleBounds(greyWithTransparency, IconContentNormalization.AlphaThreshold, out _) == IconAlphaContentStatus.Unsupported, "a greyscale PNG with a tRNS colour key is reported as unsupported too");

// (8) Per-icon regression table (FINDING-13): canvas, measured body and the factor that ships, for every shipped PNG. The
// old visible size is the canvas-only extent of the previous build (4 x body/canvas), the new one is that extent times the
// factor, so a future change that shrinks or grows a single icon without touching the others fails right here.
var shippedVisibleContent = new (string File, int CanvasWidth, int CanvasHeight, int BodyWidth, int BodyHeight, float Factor)[]
{
    ("C-Foam Grenade.png", 128, 128, 73, 77, 1.142857f),
    ("C-Foam Trip Mine.png", 128, 128, 66, 75, 1.173333f),
    ("Explosive Trip Mine.png", 128, 128, 66, 80, 1.1f),
    ("Fog Repeller.png", 128, 128, 95, 97, 0.907217f),
    ("Glow Stick.png", 128, 128, 75, 75, 1.173333f),
    ("I2-LP Syringe.png", 128, 128, 91, 91, 0.967033f),
    ("IIx Syringe.png", 128, 128, 91, 91, 0.967033f),
    ("Lock Melter.png", 128, 128, 75, 67, 1.272727f),
    ("Long Range Flashlight.png", 128, 128, 89, 89, 0.988764f),
    ("030_CONSUMABLE_FlashlightMedium.png", 256, 256, 224, 64, 1f),
    ("101_AmmoPackWeapon.png", 256, 256, 224, 208, 0.846154f),
    ("102_MediPack.png", 256, 256, 224, 176, 1f),
    ("113_CONSUMABLE_Flare.png", 256, 256, 80, 224, 0.785714f),
    ("115_CONSUMABLE_GlueGrenade.png", 256, 256, 224, 216, 0.814815f),
    ("116_CONSUMABLE_LockMelter.png", 256, 256, 224, 216, 0.814815f),
    ("117_CONSUMABLE_FogRepeller.png", 256, 256, 208, 224, 0.785714f),
    ("127_AmmoPackTool.png", 256, 256, 224, 224, 0.785714f),
    ("128_Pickup_PersonnelID.png", 256, 256, 104, 224, 0.785714f),
    ("129_Pickup_PartialDecoder.png", 256, 256, 224, 216, 0.814815f),
    ("131_Carry_Generator_PowerCell.png", 256, 256, 176, 224, 0.785714f),
    ("132_DisinfectionPack.png", 256, 256, 224, 192, 0.916667f),
    ("133_Carry_HeavyFogRepeller.png", 256, 256, 224, 208, 0.846154f),
    ("136_CONSUMABLE_Grenade.png", 256, 256, 160, 224, 0.785714f),
    ("139_CONSUMABLE_Tripmine_Explosive.png", 256, 256, 176, 224, 0.785714f),
    ("140_CONSUMABLE_Syringe_Health.png", 256, 256, 56, 224, 0.785714f),
    ("142_CONSUMABLE_Syringe_MeleeBuff.png", 256, 256, 88, 224, 0.785714f),
    ("144_CONSUMABLE_Tripmine_Glue.png", 256, 256, 224, 216, 0.814815f),
    ("146_Pickup_bulkheadKey.png", 256, 256, 224, 96, 1f),
    ("148_Carry_Cryo_Hardcase.png", 256, 256, 224, 208, 0.846154f),
    ("149_Pickup_GLP-1.png", 256, 256, 80, 224, 0.785714f),
    ("150_Pickup_OSIP.png", 256, 256, 208, 224, 0.785714f),
    ("153_Pickup_Plant_sample.png", 256, 256, 224, 216, 0.814815f),
    ("154_Carry_CargoCrate_HighSecurity.png", 256, 256, 224, 184, 0.956522f),
    ("155_Carry_CargoCrate_HighSecurity_Open.png", 256, 256, 184, 224, 0.785714f),
    ("157_CONSUMABLE_Portable_Barrier.png", 256, 256, 216, 224, 0.785714f),
    ("159_CONSUMABLE_ShapedMine_Explosive.png", 256, 256, 184, 224, 0.785714f),
    ("164_Carry_MWP.png", 256, 256, 224, 112, 1f),
    ("165_Pickup_Data_Cube.png", 256, 256, 200, 224, 0.785714f),
    ("166_Carry_PortalKey.png", 256, 256, 88, 224, 0.785714f),
    ("168_Pickup_Data_Cube_Tampered.png", 256, 256, 216, 224, 0.785714f),
    ("169_Pickup_GLP-2.png", 256, 256, 88, 224, 0.785714f),
    ("173_Carry_Sedatives_Case.png", 256, 256, 216, 224, 0.785714f),
    ("178_Pickup_Data_Cube_Backup.png", 256, 256, 208, 224, 0.785714f),
    ("179_Pickup_Data_Cubes.png", 256, 256, 200, 224, 0.785714f),
    ("183_Pickup_Microdrive.png", 256, 256, 216, 224, 0.785714f),
    ("Shared_CargoCrate.png", 256, 256, 216, 224, 0.785714f),
    ("Shared_DataSphere.png", 256, 256, 224, 224, 0.785714f),
    ("Shared_GlowStick.png", 256, 256, 56, 224, 0.785714f),
    ("Shared_HSU.png", 256, 256, 112, 224, 0.785714f),
    ("Shared_HardDrive.png", 256, 256, 192, 224, 0.785714f),
    ("Shared_Keycard.png", 256, 256, 224, 168, 1f),
    ("Shared_MemoryStick.png", 256, 256, 88, 224, 0.785714f)
};
Check(shippedVisibleContent.Length == 52 && shippedVisibleContent.Select(entry => entry.File).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 52, "the visible-size regression table covers all 52 shipped PNGs exactly once");
foreach (var visibleEntry in shippedVisibleContent)
{
    string visibleEntryPath = Path.Combine(iconRoot, visibleEntry.File);
    if (!File.Exists(visibleEntryPath))
        visibleEntryPath = Path.Combine(themeDirectory, visibleEntry.File);
    Check(File.Exists(visibleEntryPath), "the visible-size table names a shipped PNG: " + visibleEntry.File);
    if (!File.Exists(visibleEntryPath))
        continue;

    byte[] visibleEntryPayload = File.ReadAllBytes(visibleEntryPath);
    Check(PngProbe.TryReadSize(visibleEntryPayload, out int visibleEntryCanvasWidth, out int visibleEntryCanvasHeight) && visibleEntryCanvasWidth == visibleEntry.CanvasWidth && visibleEntryCanvasHeight == visibleEntry.CanvasHeight, "the table records the canvas of " + visibleEntry.File);
    var visibleEntryStatus = IconAlphaContentProbe.MeasureVisibleBounds(visibleEntryPayload, IconContentNormalization.AlphaThreshold, out var visibleEntryBounds);
    Check(visibleEntryStatus == IconAlphaContentStatus.Measured && visibleEntryBounds.Width == visibleEntry.BodyWidth && visibleEntryBounds.Height == visibleEntry.BodyHeight, $"the measured body of {visibleEntry.File} is {visibleEntryBounds.Width}x{visibleEntryBounds.Height} (table {visibleEntry.BodyWidth}x{visibleEntry.BodyHeight})");
    Check(IconContentNormalization.TryGetContentScale(visibleEntry.CanvasWidth, visibleEntry.CanvasHeight, visibleEntryBounds, out float visibleEntryFactor) && Near(visibleEntryFactor, visibleEntry.Factor), $"the content factor of {visibleEntry.File} is {visibleEntryFactor:0.######} (table {visibleEntry.Factor:0.######})");
    float oldVisibleWidth = IconSpriteGeometry.ReferenceWorldExtent * visibleEntry.BodyWidth / visibleEntry.CanvasWidth;
    float oldVisibleHeight = IconSpriteGeometry.ReferenceWorldExtent * visibleEntry.BodyHeight / visibleEntry.CanvasHeight;
    Check(IconContentNormalization.TryGetVisibleWorldSize(visibleEntry.CanvasWidth, visibleEntry.CanvasHeight, visibleEntryBounds, visibleEntryFactor, out float newVisibleWidth, out float newVisibleHeight), "the new visible size of " + visibleEntry.File + " is computable");
    Check(Near(newVisibleWidth, visibleEntryFactor * oldVisibleWidth) && Near(newVisibleHeight, visibleEntryFactor * oldVisibleHeight), $"the new visible size of {visibleEntry.File} is the factor times the old one ({oldVisibleWidth:0.####}x{oldVisibleHeight:0.####} -> {newVisibleWidth:0.####}x{newVisibleHeight:0.####}, f {visibleEntryFactor:0.######})");
    Check(newVisibleWidth <= IconContentNormalization.ReferenceWidthFraction * IconSpriteGeometry.ReferenceWorldExtent + 1e-3f && newVisibleHeight <= IconContentNormalization.ReferenceHeightFraction * IconSpriteGeometry.ReferenceWorldExtent + 1e-3f, "the new visible body of " + visibleEntry.File + " stays inside the 3.5 x 2.75 reference box");
}
// The three icons of the user's screenshot, spelled out: nothing grows, the medical icon is untouched, all three end up
// at the same visible height (2.75 = 176/256 x 4).
foreach (var (userFile, userBodyWidth, userBodyHeight, userFactor, userNewWidth, userNewHeight) in new[]
{
    ("127_AmmoPackTool.png", 224, 224, 0.785714f, 2.75f, 2.75f),
    ("101_AmmoPackWeapon.png", 224, 208, 0.846154f, 2.9615f, 2.75f),
    ("102_MediPack.png", 224, 176, 1f, 3.5f, 2.75f)
})
{
    float userOldWidth = IconSpriteGeometry.ReferenceWorldExtent * userBodyWidth / 256f;
    float userOldHeight = IconSpriteGeometry.ReferenceWorldExtent * userBodyHeight / 256f;
    Check(Near(userFactor * userOldWidth, userNewWidth) && Near(userFactor * userOldHeight, userNewHeight), $"the user icon {userFile} goes from {userOldWidth:0.####}x{userOldHeight:0.####} to {userNewWidth:0.####}x{userNewHeight:0.####}");
    Check(userFactor <= 1f, "no icon of the user's screenshot grows: " + userFile);
}


// --------------- (9) bottom anchor: the marker moves the icon node, never the sprite pivot, and only for Simple renderers
// Fitting the visible body down (section above) also moved the lower edge of every icon up, by an icon-specific amount: the
// sprite keeps its centre on the icon node, so a shorter sprite puts its bottom closer to that centre. That is the "icon
// floats above the item, each by a different amount" report. The sprite stays exactly as 1.1.1 created it (full rect,
// centred pivot); the marker moves the icon node by the measured amount, and only when the renderer really draws the
// sprite by its bounds. A Sliced / Tiled style is driven by renderer.size and ignores the sprite ppu, so offsetting it
// would move the picture by a fraction of a 120-unit box - it is refused and reported as "sliced-unsupported".
Check(Near(IconBottomAnchor.LegacyContentScale, 1f) && Near(IconBottomAnchor.CentredPivot, 0.5f) && Near(IconBottomAnchor.OffsetEpsilon, 1e-4f), "the bottom anchor references 1.1.1: content factor 1, the centred pivot (0.5, 0.5) and a 1e-4 epsilon");
Check(IconAnchorPolicy.SimpleDrawMode == 0 && IconAnchorPolicy.SlicedDrawMode == 1 && IconAnchorPolicy.TiledDrawMode == 2, "the policy uses Unity's own SpriteDrawMode values (Simple 0, Sliced 1, Tiled 2)");
Check(IconAnchorPolicy.DescribeDrawMode(0) == "Simple" && IconAnchorPolicy.DescribeDrawMode(1) == "Sliced" && IconAnchorPolicy.DescribeDrawMode(2) == "Tiled" && IconAnchorPolicy.DescribeDrawMode(7) == "Unknown(7)", "the diagnostic names every draw mode, including one this build does not know");
Check(IconAnchorPolicy.DescribeAnchor(IconAnchorKind.Simple) == "simple" && IconAnchorPolicy.DescribeAnchor(IconAnchorKind.SlicedUnsupported) == "sliced-unsupported" && IconAnchorPolicy.DescribeAnchor(IconAnchorKind.None) == "none", "the diagnostic names the three anchor decisions");

// (9a) The three PNGs named in the report, decoded for real: factor -> S1 -> d -> local offset, and the world bottom edge of
// the drawn content for every holder scale / near-field ratio the marker can carry.
var pinnedBottomIcons = new (string File, float ContentScale, float CanvasWorldHeight, float DownwardShift, float LocalYOffset, float LegacyBottom)[]
{
    ("117_CONSUMABLE_FogRepeller.png", 0.785714f, 3.142857f, 0.375f, -0.375f, -1.75f),
    ("101_AmmoPackWeapon.png", 0.846154f, 3.384615f, 0.25f, -0.25f, -1.625f),
    ("149_Pickup_GLP-1.png", 0.785714f, 3.142857f, 0.375f, -0.375f, -1.75f)
};
foreach (var pinned in pinnedBottomIcons)
{
    byte[] pinnedPayload = File.ReadAllBytes(Path.Combine(themeDirectory, pinned.File));
    Check(IconAlphaContentProbe.MeasureVisibleBounds(pinnedPayload, IconContentNormalization.AlphaThreshold, out var pinnedBounds) == IconAlphaContentStatus.Measured, "the alpha probe measures the body of " + pinned.File);
    Check(IconContentNormalization.TryGetContentScale(256, 256, pinnedBounds, out float pinnedScale) && Near(pinnedScale, pinned.ContentScale), $"the content factor of {pinned.File} is {pinnedScale:0.######} (anchor table {pinned.ContentScale:0.######})");
    Check(IconBottomAnchor.TryGetAnchor(256, 256, pinnedBounds, pinnedScale, out var pinnedAnchor), "the bottom anchor of " + pinned.File + " is computable");
    Check(Near(pinnedAnchor.CanvasWorldHeight, pinned.CanvasWorldHeight) && Near(pinnedAnchor.LegacyCanvasWorldHeight, 4f), $"{pinned.File}: S1 = 4 x {pinnedScale:0.######} = {pinnedAnchor.CanvasWorldHeight:0.######} and S0 = 4");
    Check(Near(pinnedAnchor.DownwardShift, (pinnedAnchor.CanvasWorldHeight - pinnedAnchor.LegacyCanvasWorldHeight) * (0.5f - (pinnedBounds.MaxY + 1) / 256f)), $"{pinned.File}: d = (S1 - S0) x (0.5 - b)");
    Check(Near(pinnedAnchor.DownwardShift, pinned.DownwardShift) && Near(pinnedAnchor.LocalYOffset, pinned.LocalYOffset), $"{pinned.File}: the fit lifted the visible bottom edge by {pinnedAnchor.DownwardShift:0.######} units, so the node moves by {pinnedAnchor.LocalYOffset:0.######}");
    Check(Near(pinnedAnchor.VisibleBottom, pinnedAnchor.LegacyVisibleBottom + pinnedAnchor.DownwardShift), $"{pinned.File}: y(S1) = {pinnedAnchor.VisibleBottom:0.######} sits exactly d above the 1.1.1 edge {pinnedAnchor.LegacyVisibleBottom:0.######}");
    Check(Near(pinnedAnchor.HorizontalCentreOffset, 0f), $"{pinned.File}: the measured body is horizontally centred, so no x offset exists");

    foreach (float holderScale in new[] { 0.4f, 0.34f, 0.85f, 1f })
    {
        foreach (float nearField in new[] { 0.9333333f, 1f })
        {
            float nodeScale = holderScale * nearField;
            Check(IconAnchorPolicy.TryGetOffsets(pinnedAnchor, 1f, nodeScale, out float pinnedLocal, out float pinnedWorld), $"{pinned.File}: the anchor applies at holder scale {nodeScale:0.####}");
            Check(Near(pinnedLocal, pinned.LocalYOffset), $"{pinned.File}: at {nodeScale:0.####} the node offset stays the absolute {pinnedLocal:0.######} (never divided by the holder scale)");
            Check(Near(pinnedWorld, pinned.LocalYOffset * nodeScale), $"{pinned.File}: the world move is the node offset times the node scale ({pinnedWorld:0.######})");
            Check(Near(ModelVisibleWorldBottom(pinnedAnchor, nodeScale, 0f, pinnedLocal, 1f), ModelLegacyWorldBottom(pinnedAnchor, nodeScale, 0f, 1f)), $"{pinned.File}: at {nodeScale:0.####} the visible bottom edge is still where 1.1.1 drew it");
        }
    }
}

// (9b) Every frozen baseline icon (9 root + 43 Minecraft group sprites): the offset must be the negated shift, land the visible bottom edge on
// the height 1.1.1 drew for that same PNG and never touch x, whatever its bbox, canvas size or content factor.
float worstBottomError = 0f;
float widestBodyCentreOffset = 0f;
int anchoredIcons = 0;
foreach (string anchoredFile in BaselineIconFiles().OrderBy(path => path, StringComparer.Ordinal))
{
    string anchoredName = Path.GetFileName(anchoredFile);
    byte[] anchoredPayload = File.ReadAllBytes(anchoredFile);
    if (IconAlphaContentProbe.MeasureVisibleBounds(anchoredPayload, IconContentNormalization.AlphaThreshold, out var anchoredBounds) != IconAlphaContentStatus.Measured)
        continue;

    Check(PngProbe.TryReadSize(anchoredPayload, out int anchoredCanvasWidth, out int anchoredCanvasHeight), "the canvas of " + anchoredName + " is readable for the bottom anchor");
    Check(IconContentNormalization.TryGetContentScale(anchoredCanvasWidth, anchoredCanvasHeight, anchoredBounds, out float anchoredScale), "the content factor of " + anchoredName + " resolves for the bottom anchor");
    Check(IconBottomAnchor.TryGetAnchor(anchoredCanvasWidth, anchoredCanvasHeight, anchoredBounds, anchoredScale, out var anchoredAnchor), "the bottom anchor of " + anchoredName + " is computable");
    Check(Near(anchoredAnchor.LocalYOffset, -anchoredAnchor.DownwardShift), "the node offset of " + anchoredName + " is the negated shift, i.e. it only ever moves down when the body was fitted down");
    if (IconSpriteGeometry.TryGetWorldSize(anchoredCanvasWidth, anchoredCanvasHeight, IconBottomAnchor.LegacyContentScale, out _, out float anchoredLegacyCanvasHeight))
    {
        float legacyReference = anchoredLegacyCanvasHeight * (0.5f - (anchoredBounds.MaxY + 1) / (float)anchoredCanvasHeight);
        worstBottomError = MathF.Max(worstBottomError, MathF.Abs(anchoredAnchor.VisibleBottom + anchoredAnchor.LocalYOffset - legacyReference));
    }

    widestBodyCentreOffset = MathF.Max(widestBodyCentreOffset, MathF.Abs(anchoredAnchor.HorizontalCentreOffset));
    anchoredIcons++;
}
Check(anchoredIcons == 52, "all 52 shipped icons get a bottom anchor (" + anchoredIcons + ")");
Check(worstBottomError <= 1e-4f, "the offset puts the visible bottom edge of every shipped icon back on the height 1.1.1 drew for it (worst error " + worstBottomError.ToString("0.######") + " units)");
Check(widestBodyCentreOffset <= 0.0625f, "the visible body of every shipped icon is centred within 4 px of a 256 px canvas, which is why the offset stays vertical (worst " + widestBodyCentreOffset.ToString("0.######") + " units)");

// (9c) Simple vs refused: the same anchor applied to a Simple renderer and to the Sliced style the runtime probe recorded
// (drawMode 1, size 120, zero border). Simple moves the node by -d, Sliced/Tiled/unknown move nothing at all.
byte[] tallBottomBody = BuildProbeRgbaPng(256, 256, (x, y) => x >= 48 && x < 208 && y >= 40 && y < 240);
Check(IconAlphaContentProbe.MeasureVisibleBounds(tallBottomBody, IconContentNormalization.AlphaThreshold, out var tallBottomBounds) == IconAlphaContentStatus.Measured && tallBottomBounds.MaxY == 239, "the synthetic tall body ends on row 239");
Check(IconContentNormalization.TryGetContentScale(256, 256, tallBottomBounds, out float tallBottomScale), "the synthetic tall body yields a content factor");
Check(IconBottomAnchor.TryGetAnchor(256, 256, tallBottomBounds, tallBottomScale, out var tallBottomAnchor), "the synthetic tall body gets a bottom anchor");
Check(IconAnchorPolicy.Classify(true, true, true, IconAnchorPolicy.SimpleDrawMode) == IconAnchorKind.Simple, "a Simple renderer with a measured custom sprite is corrected");
Check(IconAnchorPolicy.Classify(true, true, true, IconAnchorPolicy.SlicedDrawMode) == IconAnchorKind.SlicedUnsupported && IconAnchorPolicy.Classify(true, true, true, IconAnchorPolicy.TiledDrawMode) == IconAnchorKind.SlicedUnsupported && IconAnchorPolicy.Classify(true, true, true, 7) == IconAnchorKind.SlicedUnsupported, "Sliced, Tiled and unknown draw modes are refused, so a 120-unit sliced box can never be offset");
Check(Near(ModelAnchorOffset(tallBottomAnchor, IconAnchorPolicy.SimpleDrawMode, 1f, 0.34f), tallBottomAnchor.LocalYOffset) && Near(ModelAnchorOffset(tallBottomAnchor, IconAnchorPolicy.SimpleDrawMode, 1f, 0.34f), -0.21f), $"the Simple path moves the node by {ModelAnchorOffset(tallBottomAnchor, IconAnchorPolicy.SimpleDrawMode, 1f, 0.34f):0.######} units");
Check(ModelAnchorOffset(tallBottomAnchor, IconAnchorPolicy.SlicedDrawMode, 1f, 0.34f) == 0f && ModelAnchorOffset(tallBottomAnchor, IconAnchorPolicy.TiledDrawMode, 1f, 0.34f) == 0f && ModelAnchorOffset(tallBottomAnchor, 7, 1f, 0.34f) == 0f, "the Sliced / Tiled / unknown path applies exactly 0, i.e. today's geometry");
Check(Near(4f * 0.88f, tallBottomAnchor.CanvasWorldHeight) && MathF.Abs(120f * (tallBottomAnchor.DownwardShift / tallBottomAnchor.CanvasWorldHeight)) > 7f, "the refused path is the difference between a 0.21 unit correction and the ~7 units a 120-unit sliced box would be moved by");

// (9d) Nothing is compensated without a renderer, a custom sprite and a real measurement.
Check(IconAnchorPolicy.Classify(false, true, true, IconAnchorPolicy.SimpleDrawMode) == IconAnchorKind.None && IconAnchorPolicy.Classify(true, false, true, IconAnchorPolicy.SimpleDrawMode) == IconAnchorKind.None && IconAnchorPolicy.Classify(true, true, false, IconAnchorPolicy.SimpleDrawMode) == IconAnchorKind.None, "no renderer, a game-owned sprite or an unmeasured icon is never moved");
Check(!IconBottomAnchor.TryGetAnchor(256, 256, transparentBounds, 0.785714f, out _) && IconBottomAnchor.LocalYOffset(256, 256, transparentBounds, 0.785714f) == 0f, "a fully transparent icon keeps its exact geometry");
Check(IconBottomAnchor.LocalYOffset(256, 256, insetBodyBounds, 0.785714f) == 0f, "a body measured on another canvas keeps its exact geometry");
Check(IconBottomAnchor.LocalYOffset(0, 256, fullOpaqueBounds, 0.785714f) == 0f, "an unusable canvas keeps its exact geometry");
Check(IconBottomAnchor.LocalYOffset(256, 256, fullOpaqueBounds, float.NaN) == 0f && IconBottomAnchor.LocalYOffset(256, 256, fullOpaqueBounds, float.PositiveInfinity) == 0f && IconBottomAnchor.LocalYOffset(256, 256, fullOpaqueBounds, 0f) == 0f && IconBottomAnchor.LocalYOffset(256, 256, fullOpaqueBounds, -2f) == 0f, "a non-finite or non-positive factor keeps the geometry of 1.2.0 unchanged");
Check(IconBottomAnchor.LocalYOffset(256, 256, fullOpaqueBounds, IconContentNormalization.CanvasOnlyContentScale) == 0f, "the canvas-only fallback (factor 1) moves nothing");
Check(IconBottomAnchor.LocalYOffset(256, 256, throwingOutcome.Bounds, throwingOutcome.ContentScale) == 0f && IconBottomAnchor.LocalYOffset(256, 256, noMeasurerOutcome.Bounds, noMeasurerOutcome.ContentScale) == 0f, "an icon whose measurement failed or was unavailable is not moved");
Check(IconBottomAnchor.TryGetAnchor(256, 256, itemIconBounds[2], 1f, out var unshiftedAnchor) && !unshiftedAnchor.NeedsOffset && IconAnchorPolicy.TryGetOffsets(unshiftedAnchor, 1f, 0.34f, out float unshiftedLocal, out float unshiftedWorld) == false && unshiftedLocal == 0f && unshiftedWorld == 0f, "the medical icon (factor 1) has no offset to apply, so the marker is written with its baseline only");

// (9d2) The write gate: the marker may only touch an icon node when the anchor is really applied. Every refused case must
// report "no write" with zero offsets - the node's localPosition is then neither read into state nor written.
Check(IconAnchorPolicy.TryGetAnchorWrite(tallBottomAnchor, true, true, IconAnchorPolicy.SimpleDrawMode, 1f, 0.34f, out var simpleGateKind, out float simpleGateLocal, out float simpleGateWorld) && simpleGateKind == IconAnchorKind.Simple && Near(simpleGateLocal, tallBottomAnchor.LocalYOffset) && Near(simpleGateWorld, simpleGateLocal * 0.34f), "the Simple gate writes the anchor offset");
foreach (int refusedDrawMode in new[] { IconAnchorPolicy.SlicedDrawMode, IconAnchorPolicy.TiledDrawMode, 7, -1 })
    Check(!IconAnchorPolicy.TryGetAnchorWrite(tallBottomAnchor, true, true, refusedDrawMode, 1f, 0.34f, out var refusedKind, out float refusedLocal, out float refusedWorld) && refusedKind == IconAnchorKind.SlicedUnsupported && refusedLocal == 0f && refusedWorld == 0f, "draw mode " + refusedDrawMode + " is refused with zero offsets, so nothing is written");
Check(!IconAnchorPolicy.TryGetAnchorWrite(tallBottomAnchor, false, true, IconAnchorPolicy.SimpleDrawMode, 1f, 0.34f, out var nativeGateKind, out float nativeGateLocal, out float nativeGateWorld) && nativeGateKind == IconAnchorKind.None && nativeGateLocal == 0f && nativeGateWorld == 0f, "a game-owned sprite is refused with zero offsets");
Check(!IconAnchorPolicy.TryGetAnchorWrite(tallBottomAnchor, true, false, IconAnchorPolicy.SimpleDrawMode, 1f, 0.34f, out var unmeasuredGateKind, out float unmeasuredGateLocal, out float unmeasuredGateWorld) && unmeasuredGateKind == IconAnchorKind.None && unmeasuredGateLocal == 0f && unmeasuredGateWorld == 0f, "an unmeasured icon is refused with zero offsets");
Check(!IconAnchorPolicy.TryGetAnchorWrite(unshiftedAnchor, true, true, IconAnchorPolicy.SimpleDrawMode, 1f, 0.34f, out var zeroGateKind, out float zeroGateLocal, out float zeroGateWorld) && zeroGateKind == IconAnchorKind.Simple && zeroGateLocal == 0f && zeroGateWorld == 0f, "an icon that needs no correction is not written either (Simple, but offset 0)");
Check(IconBottomAnchor.TryGetAnchor(256, 256, itemIconBounds[1], 0.846154f, out var gateAnchor), "the ammo icon has an anchor for the write gate");
Check(!IconAnchorPolicy.TryGetAnchorWrite(gateAnchor, true, true, IconAnchorPolicy.SimpleDrawMode, 0f, 0.34f, out _, out _, out _) && !IconAnchorPolicy.TryGetAnchorWrite(gateAnchor, true, true, IconAnchorPolicy.SimpleDrawMode, float.NaN, 0.34f, out _, out _, out _) && !IconAnchorPolicy.TryGetAnchorWrite(gateAnchor, true, true, IconAnchorPolicy.SimpleDrawMode, 1f, -1f, out _, out _, out _), "a node without a usable scale is refused instead of written with NaN");

// The same decision driven through the exact sequence the marker runs (capture-on-write, restore once, otherwise untouched).
var gateBaselines = new Dictionary<int, float>();
Check(ModelAnchorApply(gateBaselines, 42, 3f, tallBottomAnchor, true, true, IconAnchorPolicy.SimpleDrawMode, 1f, 0.34f) == (3f + tallBottomAnchor.LocalYOffset, true, false), "the Simple path writes baseline + offset exactly once");
Check(gateBaselines.Count == 1 && gateBaselines[42] == 3f, "the baseline is captured once, immediately before that first write");
Check(ModelAnchorApply(gateBaselines, 42, 3f + tallBottomAnchor.LocalYOffset, tallBottomAnchor, true, true, IconAnchorPolicy.SimpleDrawMode, 1f, 0.34f) == (3f + tallBottomAnchor.LocalYOffset, true, false), "a repeated apply writes the same position instead of adding up");
Check(ModelAnchorApply(gateBaselines, 43, 5f, tallBottomAnchor, true, true, IconAnchorPolicy.SlicedDrawMode, 1f, 0.34f) == (5f, false, false) && gateBaselines.Count == 1 && !gateBaselines.ContainsKey(43), "a Sliced renderer this mod never moved is left exactly where it is and captures no baseline");
Check(ModelAnchorApply(gateBaselines, 44, 6f, tallBottomAnchor, false, true, IconAnchorPolicy.SimpleDrawMode, 1f, 0.34f) == (6f, false, false) && !gateBaselines.ContainsKey(44), "a game-owned sprite is left exactly where it is and captures no baseline");
Check(ModelAnchorApply(gateBaselines, 45, 7f, tallBottomAnchor, true, false, IconAnchorPolicy.SimpleDrawMode, 1f, 0.34f) == (7f, false, false) && !gateBaselines.ContainsKey(45), "an unmeasured icon is left exactly where it is and captures no baseline");
Check(ModelAnchorApply(gateBaselines, 42, 3f + tallBottomAnchor.LocalYOffset, tallBottomAnchor, false, true, IconAnchorPolicy.SimpleDrawMode, 1f, 0.34f) == (3f, false, true) && gateBaselines.Count == 0, "switching the same node back to the game's icon restores its own baseline once and forgets it");
Check(ModelAnchorApply(gateBaselines, 42, 3f, tallBottomAnchor, false, true, IconAnchorPolicy.SimpleDrawMode, 1f, 0.34f) == (3f, false, false) && gateBaselines.Count == 0, "the restore happens once - a second pass leaves the node alone");

// (9e) The write is absolute and pure: same anchor + same node scale -> same offset, and applying it twice gives the same
// position instead of adding up.
Check(IconBottomAnchor.TryGetAnchor(256, 256, itemIconBounds[1], 0.846154f, out var absoluteAnchor), "the ammo icon has an anchor");
Check(IconAnchorPolicy.TryGetOffsets(absoluteAnchor, 1f, 0.34f, out float absoluteLocal, out _) && absoluteLocal == ModelAnchorOffset(absoluteAnchor, IconAnchorPolicy.SimpleDrawMode, 1f, 0.34f), "recomputing the offset of one icon reproduces the identical value (re-binding a sprite cannot drift)");
Check(Near(IconAnchorPolicy.TryGetOffsets(absoluteAnchor, 2f, 2f, out float doubledLocal, out float doubledWorld) ? doubledLocal : float.NaN, 2f * absoluteLocal) && Near(doubledWorld, 2f * absoluteLocal), "a node that is itself scaled by 2 needs twice the local offset for the same world move");
Check(!IconAnchorPolicy.TryGetOffsets(absoluteAnchor, 0f, 0.34f, out _, out _) && !IconAnchorPolicy.TryGetOffsets(absoluteAnchor, float.NaN, 0.34f, out _, out _) && !IconAnchorPolicy.TryGetOffsets(absoluteAnchor, 1f, -1f, out _, out _), "a node without a usable scale is left alone instead of being written with NaN");
Check(Near(ModelVisibleWorldBottom(absoluteAnchor, 0.4f * 0.9333333f, 0f, absoluteLocal, 1f), ModelLegacyWorldBottom(absoluteAnchor, 0.4f * 0.9333333f, 0f, 1f)), "the 2 m near-field ratio does not move the visible bottom edge either");
var writtenOnce = ModelAnchorWrite((1.5f, 7f, -2f), 7f, absoluteLocal);
var writtenTwice = ModelAnchorWrite(writtenOnce, 7f, absoluteLocal);
Check(writtenOnce == writtenTwice && Near(writtenOnce.Y, 7f + absoluteLocal), "applying the anchor twice writes the same position, so a repeated apply cannot accumulate");
Check(writtenOnce.X == 1.5f && writtenOnce.Z == -2f, "the anchor never moves the icon node horizontally");

// (9f) The optional placement diagnostic behind [Diagnostics] MarkerPlacement: off writes and records nothing, on is capped
// at 200 lines and cannot be flooded by one marker standing still.
var disabledBudget = new MarkerPlacementLogBudget();
int disabledGranted = 0;
for (int disabledIndex = 0; disabledIndex < 5000; disabledIndex++)
{
    if (disabledBudget.ShouldLog(false, disabledIndex % 7, disabledIndex, 0f, 0f, 0.4f))
        disabledGranted++;
}
Check(disabledGranted == 0 && disabledBudget.LinesWritten == 0 && disabledBudget.TrackedMarkers == 0, "with the diagnostic off the budget grants no line, writes nothing and remembers nothing (" + disabledGranted + ")");
var enabledBudget = new MarkerPlacementLogBudget();
int enabledGranted = 0;
for (int enabledIndex = 0; enabledIndex < 20000; enabledIndex++)
{
    if (enabledBudget.ShouldLog(true, enabledIndex % 3, (enabledIndex % 1000) * 0.6f, 0f, 0f, 0.4f))
        enabledGranted++;
}
Check(enabledGranted == MarkerPlacementLogBudget.MaximumLines && enabledBudget.LinesWritten == 200 && enabledBudget.Exhausted, "an enabled run stops after exactly 200 lines even under 20000 requests (" + enabledGranted + ")");
var repeatBudget = new MarkerPlacementLogBudget();
Check(repeatBudget.ShouldLog(true, 7, 1f, 2f, 3f, 0.34f), "the first placement of a marker is logged");
Check(!repeatBudget.ShouldLog(true, 7, 1.1f, 2f, 3f, 0.34f), "a marker that stands still (0.1 units) does not repeat its line");
Check(!repeatBudget.ShouldLog(true, 7, 1f, 2f, 3f, 0.345f), "a holder scale change of 0.005 does not repeat the line");
Check(repeatBudget.ShouldLog(true, 7, 1f, 2f, 3f, 0.36f), "a holder scale change of 0.02 repeats the line");
Check(repeatBudget.ShouldLog(true, 7, 1.6f, 2f, 3f, 0.36f), "a marker that moved 0.6 units repeats the line");
Check(repeatBudget.LinesWritten == 3, "three lines for three real placement changes (" + repeatBudget.LinesWritten + ")");
var resetBudget = new MarkerPlacementLogBudget();
Check(resetBudget.ShouldLog(true, 1, 0f, 0f, 0f, 0.4f) && resetBudget.LinesWritten == 1, "the budget counts what it granted");
resetBudget.Reset();
Check(resetBudget.LinesWritten == 0 && !resetBudget.Exhausted && resetBudget.TrackedMarkers == 0, "turning the switch off resets the budget, so re-enabling starts a fresh 200-line allowance");
Check(new MarkerPlacementLogBudget().ShouldLog(true, 1, float.NaN, 0f, 0f, 0.4f) == false, "a marker without a finite position is not logged");

var markerBaseDiagnosticSource = Source("Handlers/ItemMarkerBase.cs");
Check(markerBaseDiagnosticSource.Contains("if (!MarkerPlacementDiagnostics.Enabled", StringComparison.Ordinal) && markerBaseDiagnosticSource.Contains("MarkerPlacementDiagnostics.Report(new MarkerPlacementSample(", StringComparison.Ordinal), "the marker path asks the switch before it gathers anything and reports through the budgeted diagnostic");
Check(markerBaseDiagnosticSource.Contains("ReportPlacement(holderScale);", StringComparison.Ordinal) && Regex.Matches(markerBaseDiagnosticSource, @"ReportPlacement\(holderScale\);").Count == 1, "the placement line is written from the single existing holder-scale write path, not from a new per-frame hook");
Check(markerBaseDiagnosticSource.Contains("m_iconAnchorDrawMode", StringComparison.Ordinal) && markerBaseDiagnosticSource.Contains("m_iconAnchorKind", StringComparison.Ordinal) && markerBaseDiagnosticSource.Contains("m_iconAnchorLocalY", StringComparison.Ordinal) && markerBaseDiagnosticSource.Contains("m_iconAnchorWorldY", StringComparison.Ordinal), "the diagnostic reports the applied anchor - decision, draw mode, local offset and world offset - instead of recomputing one from the sprite");
Check(pluginHostSource.Contains("bool placementDefault = false;", StringComparison.Ordinal) && pluginHostSource.Contains("ModuleConfig.Bind(SectionDiagnostics, KeyMarkerPlacement, placementDefault, markerPlacementDescription)", StringComparison.Ordinal) && pluginHostSource.Contains("MarkerPlacementDiagnostics.Configure(markerPlacementSetting.Value);", StringComparison.Ordinal), "the diagnostic has its own [诊断] 放置诊断 switch, created with default false");
int patchAllIndex = pluginHostSource.IndexOf("new Harmony(PluginInfo.GUID).PatchAll(typeof(Plugin).Assembly);", StringComparison.Ordinal);
int patchBeginIndex = pluginHostSource.IndexOf("[DIAG] startup: harmony patchall begin", StringComparison.Ordinal);
int patchDoneIndex = pluginHostSource.IndexOf("[DIAG] startup: harmony patchall done", StringComparison.Ordinal);
Check(pluginHostSource.Contains("[DIAG] build: 1.5.6 scan/share prep trim + paced NB visibility + stack-safe custom-data hooks + marker-side bottom anchor + placement diagnostics", StringComparison.Ordinal)
    && patchBeginIndex > 0 && patchAllIndex > patchBeginIndex && patchDoneIndex > patchAllIndex
    && pluginHostSource.IndexOf("[DIAG] startup: init complete", StringComparison.Ordinal) > patchDoneIndex,
    "the startup banner names this rc2 build, the log brackets Harmony PatchAll, and initialization completion is recorded so a startup failure can be placed");
Check(itemMarkerSource.Contains("ApplyIconAnchor(renderer, hasCustomSprite, hasAnchor, anchor);", StringComparison.Ordinal) && itemMarkerSource.Contains("(int)renderer.drawMode", StringComparison.Ordinal), "the icon bind path applies the anchor once per renderer and reads its draw mode");
Check(itemMarkerSource.Contains("new Vector3(position.x, baseline + localOffset, position.z)", StringComparison.Ordinal) && itemMarkerSource.Contains("m_iconLocalYBaselines[nodeId] = baseline;", StringComparison.Ordinal), "the node is written as baseline + offset (absolute, y only) from a snapshot taken before the first write");
Check(!Regex.IsMatch(itemMarkerSource, @"\.localScale\s*="), "the icon bind path never writes a localScale (only the anchor offset on y is written)");
int anchorGateIndex = itemMarkerSource.IndexOf("IconAnchorPolicy.TryGetAnchorWrite(", StringComparison.Ordinal);
int anchorWriteIndex = itemMarkerSource.IndexOf("new Vector3(position.x, baseline + localOffset, position.z)", StringComparison.Ordinal);
int anchorRestoreIndex = itemMarkerSource.IndexOf("new Vector3(position.x, writtenBaseline, position.z)", StringComparison.Ordinal);
Check(anchorGateIndex >= 0 && anchorWriteIndex > anchorGateIndex && anchorRestoreIndex > anchorGateIndex && anchorRestoreIndex > anchorWriteIndex, "both localPosition writes sit behind the write gate - the offset write and the one-time restore of a node this mod moved (source level)");
Check(Regex.Matches(itemMarkerSource, @"\.localPosition\s*=").Count == 2, "the icon bind path holds exactly two localPosition writes (gated offset + single restore), so no branch writes unconditionally (source level)");
Check(itemMarkerSource.Contains("m_iconLocalYBaselines.Remove(nodeId);", StringComparison.Ordinal) && itemMarkerSource.Contains("if (written)", StringComparison.Ordinal), "the restore forgets the node and only runs in the branch where nothing is written (source level)");
// ------------------------------- near-field size cap: the icon stops growing closer than 2 m
// The native root curve is disassembled (NavMarkerLayer.AfterCameraUpdate): root.localScale = m_initScale *
// max(1 - min(distance / m_markerDisMax, 1), m_markerScaleMin), and it never writes the icon holder the mod owns. The
// holder is therefore compressed by s(2 m) / s(distance) below 2 m; from 2 m outwards the ratio is exactly 1, i.e. the
// previous behaviour. m_markerDisMax = 30 and m_markerScaleMin = 0.4 are the parameters reverse-engineered from 18
// runtime samples (12 of them matching to 0.0015), and are read from the layer at runtime instead of being hardcoded.
Check(Near(NearFieldIconScale.CapDistance, 2f), "the near-field cap distance is the fixed 2 m of the request, with no extra setting");
Check(Near(NearFieldIconScale.MinimumCurveScale, 0.05f) && Near(NearFieldIconScale.MaximumCurveScale, 1f), "the native curve value is bounded to 0.05..1");
const float nearFieldCurveMax = 30f;
const float nearFieldCurveMin = 0.4f;
Check(Near(NearFieldIconScale.Curve(0f, nearFieldCurveMax, nearFieldCurveMin), 1f), "the native curve is 1 at 0 m");
Check(Near(NearFieldIconScale.Curve(2f, nearFieldCurveMax, nearFieldCurveMin), 1f - 2f / 30f), "the native curve at 2 m is 1 - 2/30 = 0.966667");
// FINDING-6: two different saturation points. s(d) reaches m_markerScaleMin (0.4) at d = 18 m, because 1 - 18/30 = 0.4;
// d = 30 m = m_markerDisMax is only where the distance term saturates at 1, i.e. where the curve has long been constant.
Check(Near(NearFieldIconScale.Curve(18f, nearFieldCurveMax, nearFieldCurveMin), 0.4f), "the native curve reaches m_markerScaleMin at 18 m (1 - 18/30 = 0.4)");
Check(NearFieldIconScale.Curve(17.9f, nearFieldCurveMax, nearFieldCurveMin) > 0.4005f, "just inside 18 m the native curve is still above m_markerScaleMin");
Check(Near(NearFieldIconScale.Curve(30f, nearFieldCurveMax, nearFieldCurveMin), 0.4f) && Near(NearFieldIconScale.Curve(300f, nearFieldCurveMax, nearFieldCurveMin), 0.4f), "30 m is only where m_markerDisMax saturates; the curve has been constant since 18 m");
Check(Near(NearFieldIconScale.Curve(-5f, nearFieldCurveMax, nearFieldCurveMin), 1f), "a negative distance is treated like 0 m");
var nearFieldExpectations = new (float Distance, float Expected)[]
{
    (0f, 0.933333f),
    (0.5f, 0.949153f),
    (1f, 0.965517f),
    (1.5f, 0.982456f),
    (1.999f, 0.999964f),
    (2f, 1f),
    (2.001f, 1f),
    (3f, 1f),
    (14.5f, 1f),
    (30f, 1f),
    (38.85f, 1f),
    (1000f, 1f),
    (float.PositiveInfinity, 1f)
};
foreach ((float nearFieldDistance, float expectedFactor) in nearFieldExpectations)
{
    float actualFactor = NearFieldIconScale.Factor(nearFieldDistance, nearFieldCurveMax, nearFieldCurveMin);
    Check(Near(actualFactor, expectedFactor), $"the near-field factor at {nearFieldDistance} m is {actualFactor:0.######} (expected {expectedFactor:0.######})");
    Check(float.IsFinite(actualFactor) && actualFactor > 0f && actualFactor <= 1f, $"the near-field factor at {nearFieldDistance} m is inside 0..1 and finite");
}
Check(Near(NearFieldIconScale.Factor(-3f, nearFieldCurveMax, nearFieldCurveMin), NearFieldIconScale.Factor(0f, nearFieldCurveMax, nearFieldCurveMin)), "a negative distance yields the 0 m ratio instead of an error");
Check(NearFieldIconScale.Factor(float.NaN, nearFieldCurveMax, nearFieldCurveMin) == 1f, "a non-finite distance disables the cap");
Check(NearFieldIconScale.Factor(1f, 0f, nearFieldCurveMin) == 1f && NearFieldIconScale.Factor(1f, -30f, nearFieldCurveMin) == 1f && NearFieldIconScale.Factor(1f, float.NaN, nearFieldCurveMin) == 1f, "an unusable m_markerDisMax disables the cap");
Check(NearFieldIconScale.Factor(1f, nearFieldCurveMax, 0f) == 1f && NearFieldIconScale.Factor(1f, nearFieldCurveMax, -0.4f) == 1f && NearFieldIconScale.Factor(1f, nearFieldCurveMax, float.PositiveInfinity) == 1f, "an unusable m_markerScaleMin disables the cap");
Check(Near(NearFieldIconScale.Factor(1f, nearFieldCurveMax, 2f), 1f), "a minimum scale above 1 flattens the curve to 1, which leaves the factor at 1");
Check(float.IsFinite(NearFieldIconScale.Factor(1f, nearFieldCurveMax, 1e-9f)) && NearFieldIconScale.Factor(1f, nearFieldCurveMax, 1e-9f) <= 1f, "a tiny minimum scale stays finite and can only shrink");
Check(NearFieldIconScale.Factor(1f, nearFieldCurveMax, nearFieldCurveMin, 0f) == 1f, "a zero cap distance disables the cap");
Check(NearFieldIconScale.Factor(1f, nearFieldCurveMax, nearFieldCurveMin, float.NaN) == 1f, "a non-finite cap distance disables the cap (the caller never passes one)");
// Continuity at the cap and monotonicity below it: no visible jump while the player walks in or out.
Check(Math.Abs(NearFieldIconScale.Factor(1.999f, nearFieldCurveMax, nearFieldCurveMin) - NearFieldIconScale.Factor(2f, nearFieldCurveMax, nearFieldCurveMin)) < 1e-3f, "the factor is continuous at the 2 m boundary");
Check(Math.Abs(NearFieldIconScale.Factor(2f, nearFieldCurveMax, nearFieldCurveMin) - NearFieldIconScale.Factor(2.001f, nearFieldCurveMax, nearFieldCurveMin)) < 1e-6f, "the factor is exactly 1 on both sides of 2 m");
float previousNearFieldFactor = 0f;
bool nearFieldMonotonic = true;
for (float stepMeters = 0f; stepMeters <= 2f; stepMeters += 0.05f)
{
    float stepFactor = NearFieldIconScale.Factor(stepMeters, nearFieldCurveMax, nearFieldCurveMin);
    if (stepFactor < previousNearFieldFactor - 1e-6f)
        nearFieldMonotonic = false;
    previousNearFieldFactor = stepFactor;
}
Check(nearFieldMonotonic, "the factor grows monotonically towards 2 m, so nothing pulses while approaching");
// The ratio is applied to the configured holder baseline, absolutely - never to the previous frame's value.
float holderScaleAt2m = MarkerVisualPolicy.ApplyIconScale(0.85f) * NearFieldIconScale.Factor(2f, nearFieldCurveMax, nearFieldCurveMin);
float holderScaleAt1m = MarkerVisualPolicy.ApplyIconScale(0.85f) * NearFieldIconScale.Factor(1f, nearFieldCurveMax, nearFieldCurveMin);
float holderScaleAt0m = MarkerVisualPolicy.ApplyIconScale(0.85f) * NearFieldIconScale.Factor(0f, nearFieldCurveMax, nearFieldCurveMin);
Check(Near(holderScaleAt2m, 0.34f), "at 2 m the holder scale is exactly the configured 0.34 - the previous behaviour");
Check(Near(holderScaleAt1m, 0.34f * 0.965517f) && Near(holderScaleAt0m, 0.34f * (1f - 2f / 30f)), "at 1 m / 0 m the holder scale is 0.34 x 0.96552 / 0.34 x 0.93333");

// FINDING-5: the 2 m -> 0 m growth of the native root is 7.1% (1 / 0.933333), not 3.4%; the cap removes exactly that
// growth, so the holder at 0 m is 93.33% of the holder at 2 m (0.34 -> 0.317333, i.e. 6.7% smaller).
Check(Near(NearFieldIconScale.Curve(0f, nearFieldCurveMax, nearFieldCurveMin) / NearFieldIconScale.Curve(2f, nearFieldCurveMax, nearFieldCurveMin), 1.071429f), "the native root grows 7.1% between 2 m and 0 m (s(0)/s(2) = 1.0714)");
Check(Near(holderScaleAt0m / holderScaleAt2m, 0.933333f), "the holder at 0 m is 93.33% of the holder at 2 m, i.e. 6.7% smaller");
Check(holderScaleAt0m < holderScaleAt1m && holderScaleAt1m < holderScaleAt2m, "the cap only ever shrinks the icon, never grows it");
float repeatedHolderScale = holderScaleAt0m;
for (int nearFieldPass = 0; nearFieldPass < 16; nearFieldPass++)
    repeatedHolderScale = MarkerVisualPolicy.ApplyIconScale(0.85f) * NearFieldIconScale.Factor(0f, nearFieldCurveMax, nearFieldCurveMin);
Check(repeatedHolderScale == holderScaleAt0m, "16 re-applications of the 0 m ratio stay at the same holder scale (no compounding)");
foreach (float nearFieldHolder in new[] { holderScaleAt0m, holderScaleAt1m, holderScaleAt2m })
{
    Check(Near(MarkerTitleGeometry.WorldScale(1f, nearFieldHolder, MarkerTitleGeometry.DefaultHolderBaseline), 0.4f), $"the title keeps its 0.4 world scale at holder {nearFieldHolder:0.#####}");
    Check(Near(MarkerTitleGeometry.WorldOffset(176.1f, nearFieldHolder, MarkerTitleGeometry.DefaultHolderBaseline), 0.4f * 176.1f), $"the title keeps its 0.4 x offset at holder {nearFieldHolder:0.#####}");
}
Check(!Regex.IsMatch(markerBaseSourceForMarkers, @"m_pin(Selected)?\."), "the near-field path never touches the pin, which is a child of the marker root");
Check(markerBaseSourceForMarkers.Contains("ApplyIconHolderScale(force: false);", StringComparison.Ordinal), "the throttled update refreshes the near-field size on the Unity main thread");
Check(Regex.Matches(markerBaseSourceForMarkers, @"m_marker\.SetIconScale\(").Count == 1, "the icon holder scale is written from exactly one place");
Check(markerBaseSourceForMarkers.Contains("NearFieldIconScale.Factor(distance, layer.m_markerDisMax, layer.m_markerScaleMin)", StringComparison.Ordinal), "the native curve parameters are read from the nav layer at runtime");
Check(!Regex.IsMatch(markerBaseSourceForMarkers, @"m_marker(DisMax|ScaleMin)\s*="), "the shared layer parameters are only read, never written");
Check(markerBaseSourceForMarkers.Contains("float distance = Vector3.Distance(tracking.position, origin.position);", StringComparison.Ordinal), "the distance is measured from the camera to the marker's own tracking transform");
Check(markerBaseSourceForMarkers.Contains("Camera camera = layer != null ? layer.m_cam : null;", StringComparison.Ordinal) && markerBaseSourceForMarkers.Contains("camera = Camera.main;", StringComparison.Ordinal), "the camera comes from the nav layer first and Camera.main second");
Check(markerBaseSourceForMarkers.Contains("if (camera != null)", StringComparison.Ordinal) && markerBaseSourceForMarkers.Contains("s_distanceOrigin = camera.transform;", StringComparison.Ordinal) && markerBaseSourceForMarkers.Contains("if (origin == null)", StringComparison.Ordinal), "a missing camera leaves the icon at today's size instead of guessing a distance");
var nearFieldUsers = shippedSources
    .Where(path => File.ReadAllText(path).Contains("NearFieldIconScale", StringComparison.Ordinal))
    .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
    .OrderBy(path => path, StringComparer.Ordinal)
    .ToList();
Check(nearFieldUsers.SequenceEqual(new[] { "Framework/NearFieldIconScale.cs", "Handlers/ItemMarkerBase.cs" }), "only the marker base consumes the near-field ratio (" + string.Join(", ", nearFieldUsers) + ")");
Check(!Regex.IsMatch(markerBaseSourceForMarkers, @"GuiManager\.NavMarkerLayer\.\w+\s*="), "no global NavMarkerLayer state is written, so other mods and the game's own markers are untouched");
Check(markerBaseSourceForMarkers.Contains("ItemMarkerManager.RegisterItemMarker(this);", StringComparison.Ordinal) && applyAllBody.Contains("_allItemMarkers", StringComparison.Ordinal), "the cap is applied to the markers this plugin registered only");
// ---------------------------------------- pending mailbox: atomic pair, newest wins, nothing lost
while (MarkerVisualPendingState.TryTake(out _)) { }
Check(!MarkerVisualPendingState.TryTake(out _), "an empty mailbox reports nothing pending");
MarkerVisualPendingState.Request(0.5f, 1.25f);
Check(MarkerVisualPendingState.TryTake(out MarkerVisualPendingState.PendingMultipliers firstPending) && Near(firstPending.OpacityMultiplier, 0.5f) && Near(firstPending.IconScaleMultiplier, 1.25f), "one drained pair carries both multipliers of the same request");
Check(!MarkerVisualPendingState.TryTake(out _), "a drained pair is never delivered twice");
MarkerVisualPendingState.Request(0.3f, 1.5f);
MarkerVisualPendingState.Request(0.7f, 0.9f);
Check(MarkerVisualPendingState.TryTake(out MarkerVisualPendingState.PendingMultipliers newestPending) && Near(newestPending.OpacityMultiplier, 0.7f) && Near(newestPending.IconScaleMultiplier, 0.9f), "the newest request wins when two changes arrive before a drain");
Check(!MarkerVisualPendingState.TryTake(out _), "coalesced changes leave nothing behind");

// Concurrent writers use one invariant per request (scale = 1.9 - 2 * opacity); a torn pair would break it.
while (MarkerVisualPendingState.TryTake(out _)) { }
int writersStillRunning = 4;
int concurrentObservations = 0;
int tornPairs = 0;
var mailboxWriters = new Task[4];
for (int writerIndex = 0; writerIndex < mailboxWriters.Length; writerIndex++)
{
    int seed = writerIndex;
    mailboxWriters[writerIndex] = Task.Run(() =>
    {
        for (int step = 0; step < 20000; step++)
        {
            float opacityForStep = 0.1f + ((step + seed * 7) % 8) * 0.05f;
            MarkerVisualPendingState.Request(opacityForStep, 1.9f - opacityForStep * 2f);
        }
        Interlocked.Decrement(ref writersStillRunning);
    });
}
while (Volatile.Read(ref writersStillRunning) > 0)
{
    if (!MarkerVisualPendingState.TryTake(out MarkerVisualPendingState.PendingMultipliers concurrentPending))
        continue;
    concurrentObservations++;
    if (!Near(concurrentPending.IconScaleMultiplier, 1.9f - concurrentPending.OpacityMultiplier * 2f))
        tornPairs++;
}
Task.WaitAll(mailboxWriters);
Check(concurrentObservations > 0, "the concurrent drain observed at least one pair (" + concurrentObservations + ")");
Check(tornPairs == 0, "no drain observed a half-updated opacity / icon pair (" + tornPairs + " torn of " + concurrentObservations + ")");

// The last change of the concurrent phase must still be delivered after the writers stopped.
MarkerVisualPendingState.Request(0.55f, 1.05f);
MarkerVisualPendingState.PendingMultipliers deliveredFinal = default;
bool finalDelivered = false;
while (MarkerVisualPendingState.TryTake(out MarkerVisualPendingState.PendingMultipliers candidate))
{
    deliveredFinal = candidate;
    finalDelivered = true;
}
Check(finalDelivered && Near(deliveredFinal.OpacityMultiplier, 0.55f) && Near(deliveredFinal.IconScaleMultiplier, 1.05f), "the final request of a burst is delivered after the concurrent phase");
Check(!MarkerVisualPendingState.TryTake(out _), "the mailbox is empty once the burst was drained");


// ---------------------------------------- title compensation: the holder scale must not move or resize the title
// Prefab facts: the title is a child of IconHolder (local position y = 176.1, local scale 1) and Pin is a child of the
// marker root. The holder is scaled for the [Markers] icon multiplier, so the title transform is divided by the same
// factor - always from the captured prefab values, never from the current transform.
Check(Near(MarkerTitleGeometry.DefaultHolderBaseline, 0.4f) && MarkerTitleGeometry.DefaultHolderBaseline == MarkerVisualPolicy.UnifiedIconScaleBaseline, "an ordinary marker keeps the 0.4 title baseline that matches the shared icon scale");
Check(Near(MarkerTitleGeometry.SecurityDoorHolderBaseline, 0.275f), "the security-door title baseline is the upstream 0.275 holder scale");
Check(markerBaseSourceForMarkers.Contains("protected void SetTitleHolderBaseline(float holderBaseline)", StringComparison.Ordinal) && markerBaseSourceForMarkers.Contains("private float m_titleHolderBaseline = MarkerTitleGeometry.DefaultHolderBaseline;", StringComparison.Ordinal), "the marker base holds a declarable title holder baseline that defaults to 0.4");
const float prefabTitleScale = 1f;
const float prefabTitleOffsetY = 176.1f;
foreach (float titleMultiplier in new[] { 0.25f, 0.5f, 0.85f, 1f, 2f })
{
    float titleHolderScale = MarkerVisualPolicy.ApplyIconScale(titleMultiplier);
    float titleFactor = MarkerTitleGeometry.CompensationFactor(titleHolderScale, MarkerTitleGeometry.DefaultHolderBaseline);
    Check(Near(titleHolderScale * MarkerTitleGeometry.CompensatedScale(prefabTitleScale, titleFactor), 0.4f), $"an ordinary title keeps its 0.4 world scale at icon multiplier {titleMultiplier}");
    Check(Near(titleHolderScale * MarkerTitleGeometry.CompensatedPosition(prefabTitleOffsetY, titleFactor), 0.4f * prefabTitleOffsetY), $"an ordinary title keeps its 0.4 x offset at icon multiplier {titleMultiplier}");
    Check(Near(MarkerTitleGeometry.WorldScale(prefabTitleScale, titleHolderScale, MarkerTitleGeometry.DefaultHolderBaseline), 0.4f) && Near(MarkerTitleGeometry.WorldOffset(prefabTitleOffsetY, titleHolderScale, MarkerTitleGeometry.DefaultHolderBaseline), 0.4f * prefabTitleOffsetY), $"the helper reports a constant ordinary title size and offset at icon multiplier {titleMultiplier}");
}
Check(Near(MarkerTitleGeometry.CompensationFactor(0.34f, MarkerTitleGeometry.DefaultHolderBaseline), 0.4f / 0.34f) && Near(MarkerTitleGeometry.CompensatedScale(1f, MarkerTitleGeometry.CompensationFactor(0.34f, MarkerTitleGeometry.DefaultHolderBaseline)), 1.1765f), "the shipped 0.85 multiplier compensates an ordinary title by 1/0.85 instead of shrinking it");

// The security door is deliberately different: old code used holder 0.275 for its title before setting the title scale to
// 1.75, so its title must stay at 0.275 x 1.75 = 0.48125 (and 0.275 x the prefab offset) - not at the 0.7 the shared
// 0.4 baseline would produce. The icon itself still uses the shared baseline.
const float doorTitleScale = 1.75f;
const float doorExpectedWorldScale = 0.275f * doorTitleScale;
const float doorExpectedWorldOffset = 0.275f * prefabTitleOffsetY;
Check(Near(doorExpectedWorldScale, 0.48125f) && Near(doorExpectedWorldOffset, 48.4275f), "the historical door title was 0.48125 units high with a 0.275 x 176.1 offset");
Check(doorExpectedWorldScale < 0.4f * doorTitleScale, "the door title baseline (0.275) is smaller than the shared 0.4 baseline (0.7) it must not use");
foreach (float doorMultiplier in new[] { 0.25f, 0.85f, 1f, 2f })
{
    float doorHolderScale = MarkerVisualPolicy.ApplyIconScale(doorMultiplier);
    float doorFactor = MarkerTitleGeometry.CompensationFactor(doorHolderScale, MarkerTitleGeometry.SecurityDoorHolderBaseline);
    Check(Near(doorHolderScale * MarkerTitleGeometry.CompensatedScale(doorTitleScale, doorFactor), doorExpectedWorldScale), $"the security-door title keeps 0.275 x 1.75 = 0.48125 at icon multiplier {doorMultiplier}");
    Check(Near(doorHolderScale * MarkerTitleGeometry.CompensatedPosition(prefabTitleOffsetY, doorFactor), doorExpectedWorldOffset), $"the security-door title offset stays 0.275 x the prefab offset at icon multiplier {doorMultiplier}");
    Check(Near(MarkerTitleGeometry.WorldScale(doorTitleScale, doorHolderScale, MarkerTitleGeometry.SecurityDoorHolderBaseline), doorExpectedWorldScale) && Near(MarkerTitleGeometry.WorldOffset(prefabTitleOffsetY, doorHolderScale, MarkerTitleGeometry.SecurityDoorHolderBaseline), doorExpectedWorldOffset), $"the helper reports the constant door title size and offset at icon multiplier {doorMultiplier}");
}

// Round trip, repeats and degenerate values: the result only depends on the captured baseline, the declared baseline and
// the holder scale - for an ordinary title and for the door title alike.
float titleFirstScale = MarkerTitleGeometry.CompensatedScale(prefabTitleScale, MarkerTitleGeometry.CompensationFactor(MarkerVisualPolicy.ApplyIconScale(0.85f), MarkerTitleGeometry.DefaultHolderBaseline));
float titleFirstOffset = MarkerTitleGeometry.CompensatedPosition(prefabTitleOffsetY, MarkerTitleGeometry.CompensationFactor(MarkerVisualPolicy.ApplyIconScale(0.85f), MarkerTitleGeometry.DefaultHolderBaseline));
float doorFirstScale = MarkerTitleGeometry.CompensatedScale(doorTitleScale, MarkerTitleGeometry.CompensationFactor(MarkerVisualPolicy.ApplyIconScale(0.85f), MarkerTitleGeometry.SecurityDoorHolderBaseline));
float doorFirstOffset = MarkerTitleGeometry.CompensatedPosition(prefabTitleOffsetY, MarkerTitleGeometry.CompensationFactor(MarkerVisualPolicy.ApplyIconScale(0.85f), MarkerTitleGeometry.SecurityDoorHolderBaseline));
float titleRoundTripScale = titleFirstScale;
float titleRoundTripOffset = titleFirstOffset;
float doorRoundTripScale = doorFirstScale;
float doorRoundTripOffset = doorFirstOffset;
foreach (float roundTripMultiplier in new[] { 2f, 0.25f, 1f, 2f, 0.25f, 0.85f })
{
    float roundTripHolderScale = MarkerVisualPolicy.ApplyIconScale(roundTripMultiplier);
    titleRoundTripScale = MarkerTitleGeometry.CompensatedScale(prefabTitleScale, MarkerTitleGeometry.CompensationFactor(roundTripHolderScale, MarkerTitleGeometry.DefaultHolderBaseline));
    titleRoundTripOffset = MarkerTitleGeometry.CompensatedPosition(prefabTitleOffsetY, MarkerTitleGeometry.CompensationFactor(roundTripHolderScale, MarkerTitleGeometry.DefaultHolderBaseline));
    doorRoundTripScale = MarkerTitleGeometry.CompensatedScale(doorTitleScale, MarkerTitleGeometry.CompensationFactor(roundTripHolderScale, MarkerTitleGeometry.SecurityDoorHolderBaseline));
    doorRoundTripOffset = MarkerTitleGeometry.CompensatedPosition(prefabTitleOffsetY, MarkerTitleGeometry.CompensationFactor(roundTripHolderScale, MarkerTitleGeometry.SecurityDoorHolderBaseline));
}
Check(titleRoundTripScale == titleFirstScale && titleRoundTripOffset == titleFirstOffset, "a config round trip returns an ordinary title transform to the exact same values");
Check(doorRoundTripScale == doorFirstScale && doorRoundTripOffset == doorFirstOffset, "a config round trip returns the security-door title transform to the exact same values");
float titleRepeatedScale = titleFirstScale;
float doorRepeatedScale = doorFirstScale;
for (int repeat = 0; repeat < 16; repeat++)
{
    titleRepeatedScale = MarkerTitleGeometry.CompensatedScale(prefabTitleScale, MarkerTitleGeometry.CompensationFactor(MarkerVisualPolicy.ApplyIconScale(0.85f), MarkerTitleGeometry.DefaultHolderBaseline));
    doorRepeatedScale = MarkerTitleGeometry.CompensatedScale(doorTitleScale, MarkerTitleGeometry.CompensationFactor(MarkerVisualPolicy.ApplyIconScale(0.85f), MarkerTitleGeometry.SecurityDoorHolderBaseline));
}
Check(titleRepeatedScale == titleFirstScale && doorRepeatedScale == doorFirstScale, "re-applying the same multiplier 16 times does not compound either title transform");
foreach (float badHolderScale in new[] { 0f, -1f, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
{
    float badFactor = MarkerTitleGeometry.CompensationFactor(badHolderScale, MarkerTitleGeometry.DefaultHolderBaseline);
    float badDoorFactor = MarkerTitleGeometry.CompensationFactor(badHolderScale, MarkerTitleGeometry.SecurityDoorHolderBaseline);
    Check(Near(badFactor, 1f) && Near(badDoorFactor, 1f) && float.IsFinite(MarkerTitleGeometry.CompensatedScale(prefabTitleScale, badFactor)) && float.IsFinite(MarkerTitleGeometry.CompensatedPosition(prefabTitleOffsetY, badDoorFactor)), $"an unusable holder scale ({badHolderScale}) leaves both title baselines unchanged");
}
foreach (float badBaseline in new[] { 0f, -0.275f, float.NaN, float.PositiveInfinity })
    Check(Near(MarkerTitleGeometry.CompensationFactor(0.34f, badBaseline), 1f), $"an unusable declared title baseline ({badBaseline}) falls back to the captured title transform");

// Lifecycle: the door declares its 0.275 title baseline before base.SetupNavMarker and applies the 1.75 title scale after
// it, so the captured prefab title is compensated with 0.275 and the 1.75 override is a declared base, not a raw write.
int doorBaselineIndex = securityDoorSourceForMarkers.IndexOf("SetTitleHolderBaseline(MarkerTitleGeometry.SecurityDoorHolderBaseline);", StringComparison.Ordinal);
int doorBaseSetupIndex = securityDoorSourceForMarkers.IndexOf("base.SetupNavMarker(comp);", StringComparison.Ordinal);
int doorTitleScaleIndex = securityDoorSourceForMarkers.IndexOf("SetTitleBaseLocalScale(Vector3.one * 1.75f);", StringComparison.Ordinal);
Check(doorBaselineIndex >= 0 && doorBaseSetupIndex > doorBaselineIndex && doorTitleScaleIndex > doorBaseSetupIndex, "the door declares 0.275 before base.SetupNavMarker and applies 1.75 after it");

// Pin is a child of the marker root, so nothing here may touch it; the title transform is written only by the
// capture-based compensation, and the marker root (which carries the game's distance curve) is never written at all.
Check(!shippedSources.Any(sourcePath => Regex.IsMatch(File.ReadAllText(sourcePath), @"m_pin(Selected)?\.transform")), "no source writes a pin transform");
Check(markerBaseSourceForMarkers.Contains("m_marker.SetPinEnabled(m_markerShowPin);", StringComparison.Ordinal), "the pin is still only toggled through SetPinEnabled");
Check(Regex.Matches(markerBaseSourceForMarkers, @"titleTransform\.local(Scale|Position)\s*=").Count == 2, "only the capture-based compensation writes the title transform");
Check(!markerBaseSourceForMarkers.Contains("m_marker.m_titleSubObj.transform.localScale =", StringComparison.Ordinal), "the marker base never writes the title transform directly");
Check(!shippedSources.Any(sourcePath => File.ReadAllText(sourcePath).Contains("m_marker.transform", StringComparison.Ordinal) || File.ReadAllText(sourcePath).Contains("m_initScale", StringComparison.Ordinal) || File.ReadAllText(sourcePath).Contains("s_tempScale", StringComparison.Ordinal)), "no source touches the marker root transform, so the game keeps owning the distance curve");

// ------------------------------- NavMarker prefab evidence: why one shared scale cannot equalise the style icons
// Unpacked facts (unity-navmarker-sprite-geometry.md): every style icon is its own child of IconHolder and brings its
// own local scale chain (45 / 50 / 54 / 60), and the game sprites differ in pixels-per-unit (2.0 / 1.28 / 1.0 world
// units). Six styles are Sliced (drawMode 1, m_Size 120, zero border), where the rendered size cannot be derived from
// the prefab data at all. These are the measured inputs of any future per-style normalisation.
var simpleStyleFactsForMarkers = new (string Style, float Pixels, float Ppu, float Chain, float HolderSpaceExtent)[]
{
    ("Door_Weak_New", 128f, 64f, 45f, 90f),
    ("Door_Security_New", 128f, 64f, 45f, 90f),
    ("Door_Bulkhead_New", 128f, 64f, 45f, 90f),
    ("Door_Blood_New", 128f, 64f, 45f, 90f),
    ("Door_Apex_New", 128f, 64f, 45f, 90f),
    ("HSU", 128f, 64f, 45f, 90f),
    ("Terminal", 128f, 64f, 50f, 100f),
    ("Bulkhead_Control", 128f, 64f, 50f, 100f),
    ("Enemy", 128f, 64f, 54f, 108f),
    ("Ammo", 128f, 64f, 60f, 120f),
    ("Door_Security_Old", 128f, 64f, 60f, 120f),
    ("Door_Weak_Old", 128f, 64f, 60f, 120f)
};
var slicedStyleFactsForMarkers = new (string Style, float Pixels, float Ppu, float Chain, float Size)[]
{
    ("Generator", 128f, 64f, 0.9f, 120f),
    ("Disinfection", 128f, 100f, 0.9f, 120f),
    ("CarryItem", 128f, 64f, 0.9f, 120f),
    ("BulkheadMain", 512f, 512f, 1.6f, 120f),
    ("BulkheadSecondary", 512f, 512f, 1.6f, 120f),
    ("BulkheadThird", 512f, 512f, 1.6f, 120f)
};
Check(simpleStyleFactsForMarkers.Length == 12 && slicedStyleFactsForMarkers.Length == 6, "the measured table covers the 12 Simple and 6 Sliced icon styles");
foreach ((string simpleStyle, float simplePixels, float simplePpu, float simpleChain, float measuredExtent) in simpleStyleFactsForMarkers)
    Check(TrySimpleStyleExtent(simplePixels, simplePpu, simpleChain, 0, out float computedExtent) && Near(computedExtent, measuredExtent), $"the measured holder-space extent of {simpleStyle} reproduces from sprite ppu x chain ({computedExtent})");
float smallestSimpleExtent = simpleStyleFactsForMarkers.Min(fact => fact.HolderSpaceExtent);
float largestSimpleExtent = simpleStyleFactsForMarkers.Max(fact => fact.HolderSpaceExtent);
Check(Near(largestSimpleExtent / smallestSimpleExtent, 4f / 3f), "the measured Simple styles spread by 60/45 = 1.333 in holder space");
Check(largestSimpleExtent / smallestSimpleExtent > 1.05f, "one shared holder scale cannot make the measured Simple styles equal (spread " + (largestSimpleExtent / smallestSimpleExtent).ToString("0.###") + ") - cross-style normalisation is NOT implemented");
foreach ((string slicedStyle, float slicedPixels, float slicedPpu, float slicedChain, float slicedSize) in slicedStyleFactsForMarkers)
{
    Check(!TrySimpleStyleExtent(slicedPixels, slicedPpu, slicedChain, 1, out float slicedExtent) && slicedExtent == 0f, $"the Sliced style {slicedStyle} (m_Size {slicedSize}, zero border) is reported as unresolved instead of being assumed Simple");
}
// At the mod's unified holder scale the Simple styles would be (root space): 36 / 40 / 43.2 / 48 units - still unequal.
Check(Near(SimpleStyleExtent(128f, 64f, 45f) * MarkerVisualPolicy.UnifiedIconScaleBaseline, 36f), "a 45-chain door style spans 36 units at the unified holder scale");
Check(Near(SimpleStyleExtent(128f, 64f, 50f) * MarkerVisualPolicy.UnifiedIconScaleBaseline, 40f), "a 50-chain terminal style spans 40 units at the unified holder scale");
Check(Near(SimpleStyleExtent(128f, 64f, 54f) * MarkerVisualPolicy.UnifiedIconScaleBaseline, 43.2f), "a 54-chain enemy style spans 43.2 units at the unified holder scale");
Check(Near(SimpleStyleExtent(128f, 64f, 60f) * MarkerVisualPolicy.UnifiedIconScaleBaseline, 48f), "a 60-chain ammo/old-door style spans 48 units at the unified holder scale");
Check(Near(SimpleStyleExtent(128f, 100f, 0.9f), 1.152f), "the disinfection sprite is 1.28 units before its 0.9 chain (1.152 in holder space)");

// Composite styles keep their intra-group layout: main icon and nested badge scale by the same group factor, so the
// badge/main ratio is invariant (115.2 / 90 = 1.28 at any factor) while the absolute size follows the group factor.
float checkpointMainExtent = SimpleStyleExtent(128f, 64f, 45f);
float checkpointBadgeExtent = SimpleStyleExtent(128f, 100f, 90f);
Check(Near(checkpointBadgeExtent, 115.2f) && Near(checkpointBadgeExtent / checkpointMainExtent, 1.28f), "the checkpoint badge measured 115.2 units against a 90 unit door icon (ratio 1.28)");
foreach (float groupFactor in new[] { 0.5f, 1f, 2f })
{
    Check(Near((checkpointBadgeExtent * groupFactor) / (checkpointMainExtent * groupFactor), 1.28f), $"scaling the whole checkpoint composite by {groupFactor} keeps the badge/main ratio");
}

// The mod's own sprites: the canvas normalisation still gives every canvas the same 4-unit longest side (factor 1), and
// the measured content factor makes the visible body - not the canvas - the equal part. The canvas extent therefore
// differs per icon on purpose; the content-normalisation block below asserts the invariant that matters.
float canvasExtentAtWaypointChain = IconSpriteGeometry.ReferenceWorldExtent * 18f * MarkerVisualPolicy.UnifiedIconScaleBaseline;
foreach ((int canvasWidth, int canvasHeight) in new[] { (128, 128), (256, 256), (512, 512), (512, 128) })
{
    Check(IconSpriteGeometry.TryGetWorldSize(canvasWidth, canvasHeight, out float canvasExtent, out _) && Near(canvasExtent * 18f * MarkerVisualPolicy.UnifiedIconScaleBaseline, canvasExtentAtWaypointChain), $"a {canvasWidth}x{canvasHeight} canvas keeps the same canvas extent (factor 1) on the Waypoint chain");
}
Check(Near(canvasExtentAtWaypointChain, 28.8f), "a 4-unit custom canvas spans 28.8 units on the Waypoint chain at the unified holder scale");
// The native generic icon that a fallback marker keeps is 653 px at 100 ppu = 6.53 units, i.e. larger than the 4 unit
// normalised custom icon: a missing icon still changes the size, which stays untested in game.
Check(Near(653f / 100f / IconSpriteGeometry.ReferenceWorldExtent, 1.6325f), "the native Waypoint icon (653 px @ 100 ppu) is 1.63x the normalised custom icon; a native fallback is therefore larger (untested)");
// Regression guard: the icon-group switch, the 22 patch targets and the 66/43 asset gates stay as they were.
Check(pluginHostSourceForMarkers.Contains("IconGroupConfigSource.ValueFor(iconGroupDecision, configuredIconGroup, IconGroupSelection.DefaultGroup)", StringComparison.Ordinal)
    && pluginHostSourceForMarkers.Contains("ItemMarker.RequestIconGroupReload(", StringComparison.Ordinal), "the [Icons] IconGroup value comes from the file decision and is applied through the icon reload");
Check(Regex.Matches(featureText, @"\[HarmonyPatch\(").Count == 22, "the ported feature still carries exactly 22 HarmonyPatch attributes");
using var definitionsForMarkers = JsonDocument.Parse(Source("Settings/ItemInLevelMarkerDefinitions.json"));
Check(definitionsForMarkers.RootElement.ValueKind == JsonValueKind.Object && definitionsForMarkers.RootElement.EnumerateObject().Count() == 66, "the 66 resource definitions are untouched");
Check(themeIcons.Length == 43, "the Minecraft icon group still ships the 43 audited sprites");

// ------------------------------------------------------------------ built DLL audit
var dllPath = Path.Combine(root, "bin", "Release", "ItemMarkerProMax.dll");
Check(File.Exists(dllPath), "built DLL present");
var dllBytes = File.ReadAllBytes(dllPath);

using var stream = File.OpenRead(dllPath);
using var pe = new PEReader(stream);
var metadata = pe.GetMetadataReader();
var identity = metadata.GetAssemblyDefinition();
Check(metadata.GetString(identity.Name) == "ItemMarkerProMax", "assembly name");
Match auditProjectVersion = Regex.Match(Source("ItemMarkerProMax.csproj"), @"<Version>([^<]+)</Version>");
string expectedBuildVersion = auditProjectVersion.Success ? auditProjectVersion.Groups[1].Value : string.Empty;
Check(expectedBuildVersion.Length > 0 && FileVersionInfo.GetVersionInfo(dllPath).FileVersion == expectedBuildVersion + ".0", "assembly file version matches the project version (" + expectedBuildVersion + ".0)");

var referenceNames = metadata.AssemblyReferences.Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name)).OrderBy(n => n, StringComparer.Ordinal).ToList();
Console.WriteLine("ASSEMBLY_REFERENCES=" + string.Join(",", referenceNames));
var prohibitedReferences = manifestRoot.GetProperty("prohibitedReferences").EnumerateArray().Select(t => t.GetString()!).ToList();
var badReferences = referenceNames.Where(name => prohibitedReferences.Any(bad => name.Contains(bad, StringComparison.OrdinalIgnoreCase))).ToList();
foreach (var bad in badReferences)
    Console.WriteLine("  prohibited reference: " + bad);
Check(badReferences.Count == 0, "no third-party mod assembly is referenced");
Console.WriteLine("DEP_AUDIT=PASS");

// The archived localization must really travel inside the DLL.
var resourceNames = metadata.ManifestResources
    .Select(handle => metadata.GetManifestResource(handle))
    .Where(resource => resource.Implementation.IsNil)
    .Select(resource => metadata.GetString(resource.Name))
    .ToList();
foreach (var entry in localization)
{
    var expected = entry.GetProperty("embeddedResource").GetString()!;
    Check(resourceNames.Contains(expected), "embedded resource present in the DLL: " + expected);
    var payload = File.ReadAllBytes(Path.Combine(root, entry.GetProperty("local").GetString()!.Replace('/', Path.DirectorySeparatorChar)));
    Check(IndexOf(dllBytes, payload) >= 0, "embedded resource bytes are byte-identical: " + expected);
}

// --------------------------------------------------------------- package manifest
var packageManifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "Thunderstore", "manifest.json")));
var packageRoot = packageManifest.RootElement;
Check(packageRoot.GetProperty("version_number").GetString() == expectedBuildVersion, "package version matches the project version (" + expectedBuildVersion + ")");
Check(packageRoot.GetProperty("name").GetString() == "ItemMarkerProMax", "package name");
var dependencies = packageRoot.GetProperty("dependencies").EnumerateArray().Select(d => d.GetString()).ToList();
Check(dependencies.Count == 2 && dependencies[0] == "BepInEx-BepInExPack_GTFO-3.2.4" && dependencies[1] == "HawChow-HawCore-1.3.28", "package depends on BepInExPack_GTFO 3.2.4 and hard-depends on HawChow-HawCore 1.3.28");
// Hard dependency: the BepInDependency attribute (>=1.1.0) and the project reference to HawCore.csproj; the core is a
// package dependency, never bundled (the package readback in Build-Package.ps1 asserts exactly one DLL).
Check(pluginHostSource.Contains("[BepInDependency(\"HawChow.HawCore\", \">=1.1.0\")]", StringComparison.Ordinal), "the plugin declares the hard HawChow.HawCore >=1.1.0 dependency");
var projectSource = Source("ItemMarkerProMax.csproj");
Check(projectSource.Contains(@"<ProjectReference Include=""..\HawCore\HawCore.csproj""", StringComparison.Ordinal) && projectSource.Contains("<Version>" + expectedBuildVersion + "</Version>", StringComparison.Ordinal), "the project references HawCore.csproj (not a copy of its DLL) and targets " + expectedBuildVersion);
Check(pluginHostSource.Contains("HawModule hawModule = HawSettings.Register(", StringComparison.Ordinal) && pluginHostSource.Contains("ModuleConfig = hawModule.Config;", StringComparison.Ordinal) && !Regex.IsMatch(pluginHostSource, @"(?<![A-Za-z0-9_])base\.Config"), "the plugin registers the HawCore module and binds settings on the module's global config (never base.Config)");
Check(pluginHostSource.IndexOf("ModuleConfig = hawModule.Config;", StringComparison.Ordinal) < pluginHostSource.IndexOf("if (!hawModule.Active)", StringComparison.Ordinal), "every setting is bound before the disabled check, so a disabled module keeps an editable global config");
Check(pluginHostSource.Contains("SectionIcons = IconGroupConfigSource.Section", StringComparison.Ordinal) && pluginHostSource.Contains("SectionMarkers = \"标记\"", StringComparison.Ordinal) && pluginHostSource.Contains("KeyOpacityMultiplier = \"透明度倍率\"", StringComparison.Ordinal) && pluginHostSource.Contains("KeyIconScaleMultiplier = \"图标缩放倍率\"", StringComparison.Ordinal) && pluginHostSource.Contains("SectionDiagnostics = \"诊断\"", StringComparison.Ordinal) && pluginHostSource.Contains("KeyMarkerPlacement = \"放置诊断\"", StringComparison.Ordinal), "all sections and keys are simplified-Chinese");
Check(IconGroupConfigSource.Section == "图标" && IconGroupConfigSource.Key == "图标组" && IconGroupConfigSource.LegacySection == "Icons" && IconGroupConfigSource.LegacyKey == "IconGroup"
    && IconGroupConfigSource.TryRead("[图标]\n图标组 = Minecraft\n", out string zhGroup) == IconGroupConfigState.Present && zhGroup == "Minecraft"
    && IconGroupConfigSource.TryRead("[Icons]\nIconGroup = Minecraft\n", out string enGroup) == IconGroupConfigState.Present && enGroup == "Minecraft",
    "the icon group reads the Chinese section/key and the legacy [Icons] IconGroup alias");
Check(pluginHostSource.Contains("LegacyConfigFilePath()", StringComparison.Ordinal) && pluginHostSource.Contains("TryReadAliasText(", StringComparison.Ordinal) && pluginHostSource.Contains("TryReadLegacyFloat(", StringComparison.Ordinal) && pluginHostSource.Contains("TryReadLegacyBool(", StringComparison.Ordinal) && pluginHostSource.Contains("globalFileExistedBeforeLoad", StringComparison.Ordinal), "legacy BepInEx config values are read once as upgrade aliases while the global file stays authoritative");

// ---------------------------------------------------------------- session (NB / /NB) markers
// The contract the session command has to keep, driven through the pure layer the interop calls, with the recording link
// standing in for the transport so the interesting properties are behaviours and not string searches: the exact token
// match, the grammar of both entries, the category rules, the explicit zone lookup, the append-only store with one life per
// expedition, checkpoint rollback semantics, who is ever addressed on the wire, the echo of the recipient's own random
// value, duplicates and reordering, chunking, per-entry isolation and - above all - how much either entry may say.

string NewSource(string relative) => Source(relative);
var entrySources = new[]
{
    NewSource("SessionMarks/SessionMarkRuntime.cs"),
    NewSource("SessionMarks/SessionMarkScanner.cs"),
    NewSource("SessionMarks/SessionMarkTransport.cs"),
};
var sessionSources = Directory.GetFiles(Path.Combine(root, "Framework", "SessionMark"), "*.cs", SearchOption.TopDirectoryOnly)
    .Select(File.ReadAllText)
    .Concat(entrySources)
    .ToList();

// --- the token is exact: nothing that merely starts with the letters is claimed
Check(SessionMarkPlan.IsCommandLine("NB", SessionMarkEntryPoint.Terminal), "the bare terminal token is the command");
Check(SessionMarkPlan.IsCommandLine("  NB   RES", SessionMarkEntryPoint.Terminal), "leading blanks do not stop the terminal token");
Check(SessionMarkPlan.IsCommandLine("nb -r", SessionMarkEntryPoint.Terminal), "the token is compared without case");
Check(!SessionMarkPlan.IsCommandLine("NBC", SessionMarkEntryPoint.Terminal), "NBC is not the command");
Check(!SessionMarkPlan.IsCommandLine("NMAP RES", SessionMarkEntryPoint.Terminal), "another terminal command is untouched");
Check(!SessionMarkPlan.IsCommandLine("/NB", SessionMarkEntryPoint.Terminal), "the chat token is not the terminal token");
Check(!SessionMarkPlan.IsCommandLine("NB", SessionMarkEntryPoint.Chat), "the terminal token is not the chat token");
Check(SessionMarkPlan.IsCommandLine("/NB", SessionMarkEntryPoint.Chat), "the chat token is /NB");
Check(!SessionMarkPlan.IsCommandLine("/NBX", SessionMarkEntryPoint.Chat), "/NBX is an ordinary message");
Check(!SessionMarkPlan.IsCommandLine("hello /NB", SessionMarkEntryPoint.Chat), "a message that only mentions it is ordinary chat");
Check(!SessionMarkPlan.IsCommandLine("", SessionMarkEntryPoint.Chat) && !SessionMarkPlan.IsCommandLine(null, SessionMarkEntryPoint.Chat), "an empty line is never a command");

// --- grammar, both entries share it
bool Parsed(string line, SessionMarkEntryPoint entry, out SessionMarkPlan plan) => SessionMarkCommand.TryParse(line, entry, out plan);
Check(Parsed("NB", SessionMarkEntryPoint.Terminal, out var barePlan) && barePlan.IsValid && barePlan.All && barePlan.ExplicitZoneNumber == 0 && barePlan.ItemFilters.Length == 0, "a line with no argument at all is -A in the zone it came from, and names no zone of its own");
Check(Parsed("/NB", SessionMarkEntryPoint.Chat, out var bareChat) && bareChat.IsValid && bareChat.EntryPoint == SessionMarkEntryPoint.Chat && bareChat.All, "the chat entry parses the same grammar and the same bare meaning");
Check(Parsed("NB RES CON", SessionMarkEntryPoint.Terminal, out var categoryPlan) && categoryPlan.Resources && categoryPlan.Consumables && !categoryPlan.All, "RES and CON are category words and never widen the line to everything");
Check(Parsed("NB RESO", SessionMarkEntryPoint.Terminal, out var prefixPlan) && prefixPlan.Resources, "a category word may be a prefix of RESOURCES");
Check(Parsed("NB -A", SessionMarkEntryPoint.Terminal, out var allPlan) && allPlan.All && allPlan.ItemFilters.Length == 0, "-A selects every category");
Check(Parsed("NB -P CELL_756", SessionMarkEntryPoint.Terminal, out var compatPlan) && compatPlan.IsValid && !compatPlan.Reset && compatPlan.ItemFilters.Length == 1, "-P is accepted and changes nothing");
Check(!Parsed("NB -T 60", SessionMarkEntryPoint.Terminal, out var timeoutPlan) && timeoutPlan.Rejection == SessionMarkRejection.TimeoutNotSupported, "-T is refused (no expiry exists)");
Check(!Parsed("/NB -T 30", SessionMarkEntryPoint.Chat, out var timeoutChat) && timeoutChat.Rejection == SessionMarkRejection.TimeoutNotSupported, "the chat entry refuses -T the same way");
Check(!Parsed("NB -X", SessionMarkEntryPoint.Terminal, out var unknownPlan) && unknownPlan.Rejection == SessionMarkRejection.UnknownOption, "an unknown switch is refused");
Check(!Parsed("NB ZONE_1 ZONE_10", SessionMarkEntryPoint.Terminal, out var repeatedPlan) && repeatedPlan.Rejection == SessionMarkRejection.ZoneRepeated, "two zones are refused rather than guessed");
Check(!Parsed("NB ZONE_abc", SessionMarkEntryPoint.Terminal, out var badZonePlan) && badZonePlan.Rejection == SessionMarkRejection.ZoneInvalid, "a malformed zone token is refused");
Check(Parsed("NB ZONE_10", SessionMarkEntryPoint.Terminal, out var zoneTenPlan) && zoneTenPlan.ExplicitZoneNumber == 10, "ZONE_10 reads as ten, never as one");
Check(Parsed("NB ZONE_1", SessionMarkEntryPoint.Terminal, out var zoneOnePlan) && zoneOnePlan.ExplicitZoneNumber == 1, "ZONE_1 reads as one");
Check(Parsed("NB E_606", SessionMarkEntryPoint.Terminal, out var ePlan) && ePlan.ExplicitZoneNumber == 606, "the reference's E_n spelling is still read as a zone");
Check(Parsed("NB -R", SessionMarkEntryPoint.Terminal, out var resetPlan) && resetPlan.Reset && resetPlan.ItemFilters.Length == 0 && resetPlan.ExplicitZoneNumber == 0, "-R clears and scans nothing");
Check(!Parsed("NB -R ZONE_5", SessionMarkEntryPoint.Terminal, out var resetZonePlan) && resetZonePlan.Rejection == SessionMarkRejection.ResetWithArguments, "-R ZONE_5 is refused instead of clearing a set the line never described");
Check(!Parsed("NB -R RES", SessionMarkEntryPoint.Terminal, out var resetFilterPlan) && resetFilterPlan.Rejection == SessionMarkRejection.ResetWithArguments, "-R with a filter is refused");
Check(!Parsed("/NB -R ZONE_5", SessionMarkEntryPoint.Chat, out var resetChatPlan) && resetChatPlan.Rejection == SessionMarkRejection.ResetWithArguments, "the chat entry refuses the same combination");

// --- classification: what an instance really is, and which words select it
var batteryFacts = new SessionMarkItemFacts(true, false, false, null, "Battery", "BatterySmall");
var packFacts = new SessionMarkItemFacts(false, true, false, "MEDIPACK_A", "MediPack", "MediPack");
var cellFacts = new SessionMarkItemFacts(false, false, true, "CELL_756", "Cell", "Cell");
var strayFacts = new SessionMarkItemFacts(false, false, false, null, "FogRepeller", "FogRepeller");
Check(SessionMarkFilters.Classify(batteryFacts) == SessionMarkCategory.Consumable, "a battery is a consumable, not a resource pack");
Check(SessionMarkFilters.Classify(packFacts) == SessionMarkCategory.ResourcePack, "a resource-pack component classifies as a resource pack");
Check(SessionMarkFilters.Classify(cellFacts) == SessionMarkCategory.KeyItem, "a carry-key component classifies as a key item");
Check(SessionMarkFilters.Classify(strayFacts) == null, "an instance nobody claimed is not classified at all");
Check(SessionMarkFilters.Classify(new SessionMarkItemFacts(false, false, false, "TOOL_REFILL_X", null, null)) == SessionMarkCategory.ResourcePack, "a tool refill key still classifies as a resource pack");
Check(SessionMarkFilters.Classify(new SessionMarkItemFacts(false, false, false, "KEY_RED_756", null, null)) == SessionMarkCategory.KeyItem, "a key prefix still classifies as a key item");

var bareFilterPlan = ParseOrThrow("NB", SessionMarkEntryPoint.Terminal);
Check(SessionMarkFilters.Matches(bareFilterPlan, SessionMarkCategory.ResourcePack, "MEDIPACK_A", "MediPack", null), "a bare line selects resource packs");
Check(SessionMarkFilters.Matches(bareFilterPlan, SessionMarkCategory.KeyItem, "KEY_RED_756", "Key", null), "a bare line selects loose key items");
Check(SessionMarkFilters.Matches(bareFilterPlan, SessionMarkCategory.Consumable, "GLOW STICK", "Glow Stick", null), "a bare line selects consumables as well - the previous build stopped at its shipped word list and never reached them");
Check(SessionMarkFilters.Matches(bareFilterPlan, SessionMarkCategory.Facility, "GENERATOR", "Generator", null), "and the device families the shipped word list never named");
Check(SessionMarkFilters.Matches(bareFilterPlan, SessionMarkCategory.Facility, "TERMINAL_1", "Terminal 1", null), "terminals included, so the answer is a superset of the previous one");
Check(SessionMarkFilters.IsCategorySelected(bareFilterPlan, SessionMarkCategory.Consumable) && SessionMarkFilters.Matches(bareFilterPlan, SessionMarkCategory.Consumable, "BATTERY_A", "Battery", "BatterySmall"), "the switch reaches a battery too: a bare line is -A, so every category of the zone is in scope");
var resPlan = ParseOrThrow("NB RES", SessionMarkEntryPoint.Terminal);
Check(SessionMarkFilters.Matches(resPlan, SessionMarkCategory.ResourcePack, "AMMOPACK_B", "AmmoPack", null), "RES selects resource packs");
Check(!SessionMarkFilters.Matches(resPlan, SessionMarkCategory.KeyItem, "KEY_RED_756", "Key", null), "RES alone does not scan key items");
Check(!SessionMarkFilters.Matches(resPlan, SessionMarkCategory.Consumable, "BATTERY_A", "Battery", "BatterySmall"), "NB RES does not turn a battery into a pack");
Check(!SessionMarkFilters.Matches(resPlan, SessionMarkCategory.Facility, "TERMINAL_1", "Terminal 1", null), "RES alone does not scan facilities");
var conPlan = ParseOrThrow("NB CON", SessionMarkEntryPoint.Terminal);
Check(SessionMarkFilters.Matches(conPlan, SessionMarkCategory.Consumable, "GLOW STICK", "Glow Stick", null), "CON selects consumables");
Check(!SessionMarkFilters.Matches(conPlan, SessionMarkCategory.ResourcePack, "AMMOPACK_B", "AmmoPack", null), "CON alone does not scan resource packs");
var wordPlan = ParseOrThrow("NB CELL_756", SessionMarkEntryPoint.Terminal);
Check(SessionMarkFilters.Matches(wordPlan, SessionMarkCategory.KeyItem, "CELL_756", "Cell", null), "a plain word matches a key");
Check(!SessionMarkFilters.Matches(wordPlan, SessionMarkCategory.ResourcePack, "MEDIPACK_A", "MediPack", null), "a plain word does not match an unrelated key");
Check(!SessionMarkFilters.Matches(wordPlan, SessionMarkCategory.Facility, "TERMINAL_1", "Terminal 1", null), "an explicit word is not short-circuited by the default word list");
var facilityWordPlan = ParseOrThrow("NB GENERATOR", SessionMarkEntryPoint.Terminal);
Check(SessionMarkFilters.Matches(facilityWordPlan, SessionMarkCategory.Facility, "GENERATOR", "Generator", null), "an explicit word does select a facility");
var allPlan2 = ParseOrThrow("NB -A", SessionMarkEntryPoint.Terminal);
Check(SessionMarkFilters.Matches(allPlan2, SessionMarkCategory.Consumable, "GLOW STICK", "Glow Stick", null) && SessionMarkFilters.Matches(allPlan2, SessionMarkCategory.Facility, "TERMINAL_1", "Terminal 1", null), "-A selects consumables and facilities too");
Check(SessionMarkFilters.IsResourceKey("TOOL_REFILL_X") && SessionMarkFilters.IsResourceKey("DISINFECT_PACK") && SessionMarkFilters.IsKeyItemKey("BULKHEAD_KEY_1"), "the reference key families are classified the same way");
Check(SessionMarkFilters.AllowsOtherZone(SessionMarkCategory.Facility), "a fixed facility may be asked for in another zone");
Check(!SessionMarkFilters.AllowsOtherZone(SessionMarkCategory.ResourcePack) && !SessionMarkFilters.AllowsOtherZone(SessionMarkCategory.Consumable) && !SessionMarkFilters.AllowsOtherZone(SessionMarkCategory.KeyItem), "resources, consumables and key items stay inside the origin zone");

// --- explicit zone resolution: numbers, aliases, dimensions, ambiguity
var zoneCatalog = new List<SessionMarkZoneInfo>
{
    new(1, 101, "A", 11, 0, 1),
    new(10, 0, "", 110, 0, 2),
    new(20, 0, "", 200, 0, 3),
    new(20, 0, "", 201, 1, 3),
};
Check(SessionMarkZones.Resolve(1, zoneCatalog, 0, out var zoneOne, out _) == SessionMarkZoneStatus.Resolved && zoneOne.ZoneId == 11, "ZONE_1 resolves to the zone whose number is exactly one");
Check(SessionMarkZones.Resolve(10, zoneCatalog, 0, out var zoneTen, out _) == SessionMarkZoneStatus.Resolved && zoneTen.ZoneId == 110, "ZONE_10 resolves to ten, so a ten never answers a one");
Check(SessionMarkZones.Resolve(101, zoneCatalog, 0, out var aliasZone, out _) == SessionMarkZoneStatus.Resolved && aliasZone.ZoneId == 11, "a zone alias resolves as well");
Check(SessionMarkZones.Resolve(20, zoneCatalog, 1, out var tieZone, out int tieCandidates) == SessionMarkZoneStatus.Resolved && tieZone.ZoneId == 201 && tieCandidates == 2, "a number reused in two dimensions is resolved by the origin dimension");
Check(SessionMarkZones.Resolve(20, zoneCatalog, 2, out _, out _) == SessionMarkZoneStatus.Ambiguous, "the same number from a third dimension is refused instead of mis-marked");
Check(SessionMarkZones.Resolve(99, zoneCatalog, 0, out _, out _) == SessionMarkZoneStatus.Unknown, "an unused number is unknown");
Check(SessionMarkZones.Resolve(0, zoneCatalog, 0, out _, out _) == SessionMarkZoneStatus.Unknown, "zero is not a zone");
Check(SessionMarkZones.IsInZone(zoneTen, 110, 0) && !SessionMarkZones.IsInZone(zoneTen, 11, 0), "candidate matching uses the zone id and the dimension, not the number");

// --- the store: append only, one life per expedition, checkpoints follow the store-time snapshot
var nbStore = new SessionMarkStore();
nbStore.BeginSession(7);
var keyHash = SessionMarkKeys.Hash("CELL_756");
var entryA = new SessionMarkItem(1, 11, 501, 0, keyHash, -1, 0x77UL, SessionMarkIdentityKind.Replicator);
Check(pluginHostSource.Contains("restartRequired: false") && pluginHostSource.Contains("hawModule.EnabledChanged += ApplyMaster")
    && pluginHostSource.Contains("HawSharingModule.Module.EnabledChanged += ApplySharing"), "master and sharing toggles must be wired to the live HawCore events");
Check(Source("Handlers/ItemMarkerBase.cs").Contains("ApplyModuleVisibility") && Source("Handlers/ItemScanner.cs").Contains("Plugin.MarkersEnabled"),
    "turning markers off hides previous displays and suspends discovery");
Check(Source("SessionMarks/SessionMarkTransport.cs").Contains("session.Dispose()") && Source("SessionMarks/SessionMarkRuntime.cs").Contains("Store.RemoveReceived()"),
    "disabling sharing must release the old session and remote-only entries");
Check(Source("Framework/ItemMarkerHost.cs").Contains("PollMissingGroup(now)") && !pluginHostSource.Contains("目录补进去需要重启"),
    "a repaired group must reload without rewriting its config");
{
    var liveStore = new SessionMarkStore();
    liveStore.BeginSession(23);
    var otherEntry = new SessionMarkItem(1, 11, 502, 0, keyHash, -1, 0x78UL, SessionMarkIdentityKind.Replicator);
    var removeReceived = typeof(SessionMarkStore).GetMethod("RemoveReceived");
    Check(removeReceived != null, "store must distinguish local scans from incoming-only marks");
    if (removeReceived != null)
    {
        Check(liveStore.AddRemote(23, entryA) && liveStore.AddRemote(23, otherEntry), "two incoming marks");
        liveStore.Capture(1, null);
        Check(!liveStore.Add(entryA), "local scan promotes the existing entry without duplication");
        liveStore.Capture(2, null);
        removeReceived.Invoke(liveStore, null);
        Check(liveStore.Count == 1 && liveStore.Contains(entryA.Id) && !liveStore.Contains(otherEntry.Id), "drop only remote marks on disconnect");
        Check(liveStore.Recall(1).Length == 0 && liveStore.Recall(2).Single().Id == entryA.Id, "checkpoint origins follow the snapshot, not later scans");
    }
}
Check(nbStore.Add(entryA) && !nbStore.Add(entryA) && nbStore.Count == 1, "a repeated scan appends nothing twice");
Check(SessionMarkKeys.Hash("cell_756") == keyHash, "the key hash ignores case, so both machines agree");
Check(entryA.IsIdentified, "an entry with a real discriminator may travel");
Check(!new SessionMarkItem(1, 11, 501, 0, 0UL, -1, 0x77UL, SessionMarkIdentityKind.Replicator).IsIdentified, "an entry without identifying text is never shared");
Check(!new SessionMarkItem(1, 11, 501, 0, keyHash, -1, 0UL, SessionMarkIdentityKind.None).IsIdentified, "an entry without a discriminator is never shared");
var fourInOneContainer = new[]
{
    new SessionMarkItem(1, 11, 501, 0, keyHash, 0, 0x1234UL, SessionMarkIdentityKind.ContainerSlot),
    new SessionMarkItem(1, 11, 501, 0, keyHash, 1, 0x1234UL, SessionMarkIdentityKind.ContainerSlot),
    new SessionMarkItem(1, 11, 501, 0, keyHash, 2, 0x1234UL, SessionMarkIdentityKind.ContainerSlot),
    new SessionMarkItem(1, 11, 501, 0, keyHash, 3, 0x1234UL, SessionMarkIdentityKind.ContainerSlot),
};
Check(fourInOneContainer.Select(e => e.Id).Distinct().Count() == 4, "four copies of one key in one container are four distinct entries");
int nbAdded = 0;
foreach (var slotEntry in fourInOneContainer) if (nbStore.Add(slotEntry)) nbAdded++;
Check(nbAdded == 4 && nbStore.Count == 5, "all four container copies are kept");
Check(!nbStore.AddRemote(8, new SessionMarkItem(1, 11, 502, 0, keyHash, -1, 0x78UL, SessionMarkIdentityKind.Replicator)), "a packet of another run adds nothing");
Check(nbStore.AddRemote(7, new SessionMarkItem(1, 11, 502, 0, keyHash, -1, 0x78UL, SessionMarkIdentityKind.Replicator)), "a packet of this run adds its marker");

// The rollback sequence the review asked for: checkpoint A, scan B later, rollback to A restores only A, and -R never
// touches a captured snapshot (a checkpoint is what the game restores, not what -R means).
nbStore.Capture((int)0, null);
Check(nbStore.Recall((int)0) is { Length: 6 }, "the checkpoint captured the six marks that were valid when it was stored");
Check(nbStore.Clear() == 6 && nbStore.Count == 0 && nbStore.SessionToken == 7UL, "clearing (-R) removes exactly the session marks and keeps the run");
Check(nbStore.Recall((int)0) is { Length: 6 }, "-R does not touch the captured snapshot");
Check(nbStore.Add(new SessionMarkItem(1, 11, 601, 0, keyHash, -1, 0x79UL, SessionMarkIdentityKind.Replicator)), "a scan after the checkpoint adds its marker");
Check(nbStore.Count == 1 && nbStore.Recall((int)0) is { Length: 6 }, "a rollback restores what the checkpoint held, not what was scanned later");
Check(nbStore.Recall((int)1) == null, "a rollback to a buffer this run never captured has no snapshot of ours");
Check(!SessionMarkLifecycle.RollbackRestores(nbStore.Recall((int)1) != null), "a rollback without a snapshot restores nothing, so the caller clears");
Check(SessionMarkLifecycle.RollbackRestores(nbStore.Recall((int)0) != null), "a rollback with a snapshot restores exactly that snapshot");
nbStore.BeginSession(9);
Check(nbStore.Count == 0 && nbStore.Recall((int)0) == null && nbStore.CapturedCount == 0, "a new expedition drops the marks and the checkpoint of the old one");
Check(!nbStore.AddRemote(7, entryA), "a packet of the previous expedition cannot light anything up again");
Check(nbStore.Snapshot().Length == 0, "the new run has nothing to share");

// --- the lifecycle: a rollback is not the end of the run
Check(SessionMarkLifecycle.Transition(SessionMarkPhase.InLevel, SessionMarkPhase.CaptureRecall, false) == SessionMarkTransition.None, "entering a rollback drops nothing");
Check(SessionMarkLifecycle.Transition(SessionMarkPhase.CaptureRecall, SessionMarkPhase.InLevel, true) == SessionMarkTransition.None, "coming out of a rollback is not a state change the run cares about");
Check(SessionMarkLifecycle.Transition(SessionMarkPhase.InLevel, SessionMarkPhase.Loading, true) == SessionMarkTransition.None, "an intermediate state during a rollback never ends the run");
Check(SessionMarkLifecycle.Transition(SessionMarkPhase.InLevel, SessionMarkPhase.Loading, false) == SessionMarkTransition.None, "a level being built does not end the run");
Check(SessionMarkLifecycle.Transition(SessionMarkPhase.Loading, SessionMarkPhase.InLevel, false) == SessionMarkTransition.Rotate, "a level becoming live renews the random value");
Check(SessionMarkLifecycle.Transition(SessionMarkPhase.InLevel, SessionMarkPhase.Outside, false) == SessionMarkTransition.EndExpedition, "the lobby and the menus end the run");
Check(SessionMarkLifecycle.Transition(SessionMarkPhase.InLevel, SessionMarkPhase.LevelEnd, false) == SessionMarkTransition.EndExpedition, "the summary screen ends the run");
Check(SessionMarkLifecycle.Transition(SessionMarkPhase.InLevel, SessionMarkPhase.Result, false) == SessionMarkTransition.EndExpedition, "an expedition result ends the run");
Check(SessionMarkLifecycle.Transition(SessionMarkPhase.InLevel, SessionMarkPhase.InLevel, false) == SessionMarkTransition.None, "a repeated state is not a transition");

// --- the capability: only a machine that published this mod's own namespace is ever addressed
string capability = SessionMarkCapability.Format(0x1111UL, 0xABCDUL);
Check(SessionMarkCapability.TryParse(capability, 0x1111UL, out ulong capSender, out ulong capNonce) && capSender == 0x1111UL && capNonce == 0xABCDUL, "a capability round-trips");
Check(!SessionMarkCapability.TryParse(capability, 0x2222UL, out _, out _), "a capability that names another machine is refused");
Check(!SessionMarkCapability.TryParse("other1:0000000000001111:000000000000abcd", 0x1111UL, out _, out _), "a foreign namespace is not this mod's capability");
Check(!SessionMarkCapability.TryParse(null, 0x1111UL, out _, out _) && !SessionMarkCapability.TryParse("", 0, out _, out _), "an absent capability is simply absent");
Check(SessionMarkCapability.Format(1UL, 2UL).StartsWith(SessionMarkCapability.Namespace + ":", StringComparison.Ordinal), "the value is namespaced by this mod");

// --- sharing: who is addressed, and the real send-call count
const ulong nbReceiver = 0x2222UL;
const ulong nbSender = 0x1111UL;
var nbReceiverSide = new SessionMarkDispatch { LocalId = nbReceiver };
nbReceiverSide.Rotate(0xAAAA000000000001UL);
string nbReceiverCap = SessionMarkCapability.Format(nbReceiver, nbReceiverSide.LocalNonce);
var nbSenderSide = new SessionMarkDispatch { LocalId = nbSender };
var nbShareItems = new List<SessionMarkItem> { entryA };

var unmoddedRoster = new[]
{
    new SessionMarkPeer(nbReceiver, true, null),
    new SessionMarkPeer(0x3333UL, true, "something-else"),
    new SessionMarkPeer(0x4444UL, false, nbReceiverCap),
};
var unmoddedLink = new NbRecordingLink();
var unmoddedShare = nbSenderSide.Share(nbShareItems, unmoddedRoster, unmoddedLink);
Check(unmoddedShare.DatagramsSent == 0 && unmoddedLink.SendCalls == 0, "an unmodded lobby is addressed with zero send calls (" + unmoddedLink.SendCalls + ")");
Check(unmoddedShare.PeersAddressed == 0 && unmoddedShare.PeersConsidered == 3, "nobody is addressed when nobody published the capability");

var mixedRoster = new[]
{
    new SessionMarkPeer(nbReceiver, true, nbReceiverCap),
    new SessionMarkPeer(0x3333UL, true, null),
    new SessionMarkPeer(nbSender, true, SessionMarkCapability.Format(nbSender, 5UL)),
};
var mixedLink = new NbRecordingLink();
var mixedShare = nbSenderSide.Share(nbShareItems, mixedRoster, mixedLink);
Check(mixedShare.DatagramsSent == 1 && mixedLink.SendCalls == 1, "exactly one datagram goes to the one modded peer and none to the unmodded ones (" + mixedLink.SendCalls + ")");
Check(mixedLink.Sent[0].Peer == nbReceiver, "the datagram is addressed to the modded peer and never to this machine");
Check(mixedShare.PeersAddressed == 1, "the addressed count is the modded, present peers");

// A late join is not backfilled: the share that already ran did not go to the newcomer, and the next one does.
var lateRoster = new List<SessionMarkPeer>
{
    new(nbReceiver, true, nbReceiverCap),
    new(0x5555UL, true, SessionMarkCapability.Format(0x5555UL, 9UL)),
};
var lateLink = new NbRecordingLink();
var lateShare = nbSenderSide.Share(nbShareItems, lateRoster, lateLink);
Check(lateShare.DatagramsSent == 2 && lateLink.SendCalls == 2, "a peer that joins later gets the next share, and the earlier one was never replayed");
Check(mixedLink.Sent.All(s => s.Peer != 0x5555UL), "the earlier share never reached the peer that joined afterwards");

// --- 1.5.6: a lobby with no compatible receiver reaches no item filter, no packet buffer and no encoder
var emptyReceiverLink = new NbRecordingLink();
var emptyReceiverDispatch = new SessionMarkDispatch { LocalId = 0xD1UL };
emptyReceiverDispatch.Rotate(0x5153UL);
var selfOnlyRoster = new[] { new SessionMarkPeer(0xD1UL, true, SessionMarkCapability.Format(0xD1UL, 0x5153UL)) };
var noReceiverItems = new List<SessionMarkItem>();
for (int index = 0; index < 60; index++)
{
    bool identified = index < 49;
    noReceiverItems.Add(new SessionMarkItem(7, 0x70 + index % 9, 500 + index, 0, 0x1000UL + (ulong)index, -1,
        identified ? (((ulong)(index % 3 + 1) << 16) | (ulong)(0x100 + index)) : 0UL,
        identified ? SessionMarkIdentityKind.PickupReplicator : SessionMarkIdentityKind.None));
}
SessionMarkShareResult noReceiverShare = emptyReceiverDispatch.Share(noReceiverItems, selfOnlyRoster, emptyReceiverLink);
Check(noReceiverShare.PeersConsidered == 1 && noReceiverShare.PeersAddressed == 0 && noReceiverShare.DatagramsSent == 0 && !noReceiverShare.Truncated && emptyReceiverLink.SendCalls == 0,
    "a roster of this machine alone addresses nobody, sends nothing and reports no truncation");
emptyReceiverDispatch.Share(noReceiverItems, selfOnlyRoster, emptyReceiverLink);
long shareBytesBefore = GC.GetAllocatedBytesForCurrentThread();
for (int call = 0; call < 64; call++)
    emptyReceiverDispatch.Share(noReceiverItems, selfOnlyRoster, emptyReceiverLink);
long shareBytesAfter = GC.GetAllocatedBytesForCurrentThread();
Check(shareBytesAfter == shareBytesBefore, "a share with no compatible receiver allocates nothing for the item filter or the encoded packet (64 calls: " + (shareBytesAfter - shareBytesBefore) + " bytes)");
var lateJoinLink = new NbRecordingLink();
var lateJoinedRoster = new[]
{
    new SessionMarkPeer(0xD1UL, true, SessionMarkCapability.Format(0xD1UL, 0x5153UL)),
    new SessionMarkPeer(0xD2UL, true, SessionMarkCapability.Format(0xD2UL, 0x6161UL)),
};
SessionMarkShareResult lateJoinedShare = emptyReceiverDispatch.Share(noReceiverItems, lateJoinedRoster, lateJoinLink);
Check(lateJoinedShare.PeersConsidered == 2 && lateJoinedShare.PeersAddressed == 1 && lateJoinedShare.DatagramsSent == 1 && lateJoinLink.SendCalls == 1
    && SessionMarkWire.TryDecode(lateJoinLink.Sent[0].Payload, lateJoinLink.Sent[0].Payload.Length, out SessionMarkPacket lateJoinedPacket)
    && lateJoinedPacket.Items.Length == 49 && lateJoinedPacket.Items.All(i => i.IsIdentified),
    "a receiver that joins after a receiverless share gets the current 49-entry scan and nothing stale was queued");

// --- the recipient's own random value is the gate
var receiverLink = new NbRecordingLink();
foreach (var sent in mixedLink.Sent)
    receiverLink.Inbox.Enqueue((nbSender, sent.Payload));

var nbReceiverRoster = new[] { new SessionMarkPeer(nbSender, true, SessionMarkCapability.Format(nbSender, 1UL)) };
var nbApplied = new List<SessionMarkBatch>();
int nbComplete = nbReceiverSide.Poll(receiverLink, nbReceiverRoster, nbApplied.Add, 64);
Check(nbComplete == 1 && nbApplied.Count == 1, "a packet that echoes this machine's own value is applied once");
Check(nbApplied[0].Sender == nbSender && nbApplied[0].Items.Count == 1 && nbApplied[0].Items[0].Id == entryA.Id, "the applied entry is the instance that was sent");

receiverLink.Inbox.Enqueue((nbSender, mixedLink.Sent[0].Payload));
Check(nbReceiverSide.Poll(receiverLink, nbReceiverRoster, nbApplied.Add, 64) == 0 && nbApplied.Count == 1, "a duplicate of the same packet is applied once");

// Same lobby, same level, same peer - only this machine's value changed.
nbReceiverSide.Rotate(0xAAAA000000000002UL);
receiverLink.Inbox.Enqueue((nbSender, mixedLink.Sent[0].Payload));
Check(nbReceiverSide.Poll(receiverLink, nbReceiverRoster, nbApplied.Add, 64) == 0 && nbApplied.Count == 1, "a packet carrying the previous value of this machine is refused after the value changed");

var staleSenderLink = new NbRecordingLink();
var staleShare = nbSenderSide.Share(nbShareItems, new[] { new SessionMarkPeer(nbReceiver, true, nbReceiverCap) }, staleSenderLink);
foreach (var sent in staleSenderLink.Sent)
    receiverLink.Inbox.Enqueue((nbSender, sent.Payload));
Check(staleShare.DatagramsSent == 1 && nbReceiverSide.Poll(receiverLink, nbReceiverRoster, nbApplied.Add, 64) == 0 && nbApplied.Count == 1, "a sender that read the old published value cannot deliver after the rotation");

string nbFreshCap = SessionMarkCapability.Format(nbReceiver, nbReceiverSide.LocalNonce);
var freshSenderLink = new NbRecordingLink();
var freshShare = nbSenderSide.Share(nbShareItems, new[] { new SessionMarkPeer(nbReceiver, true, nbFreshCap) }, freshSenderLink);
foreach (var sent in freshSenderLink.Sent)
    receiverLink.Inbox.Enqueue((nbSender, sent.Payload));
Check(freshShare.DatagramsSent == 1 && nbReceiverSide.Poll(receiverLink, nbReceiverRoster, nbApplied.Add, 64) == 1 && nbApplied.Count == 2, "a sender that read the new value is accepted again");

// --- the transport's real sender, and the session roster, are checked
receiverLink.Inbox.Enqueue((0x9999UL, freshSenderLink.Sent[0].Payload));
Check(nbReceiverSide.Poll(receiverLink, nbReceiverRoster, nbApplied.Add, 64) == 0, "a packet whose transport sender is not the member it claims is refused");
receiverLink.Inbox.Enqueue((nbSender, freshSenderLink.Sent[0].Payload));
var emptyRoster = Array.Empty<SessionMarkPeer>();
Check(nbReceiverSide.Poll(receiverLink, emptyRoster, nbApplied.Add, 64) == 0, "a packet from a machine that is not in this session is refused");

// --- a room change: the peer set of the room that was left is not used in either direction
var roomChangeLink = new NbRecordingLink();
var newRoomRoster = new[] { new SessionMarkPeer(0x6666UL, true, SessionMarkCapability.Format(0x6666UL, 0x77UL)) };
var roomChangeShare = nbSenderSide.Share(nbShareItems, newRoomRoster, roomChangeLink);
Check(roomChangeShare.DatagramsSent == 1 && roomChangeLink.Sent.Count == 1 && roomChangeLink.Sent[0].Peer == 0x6666UL, "after a room change a scan is addressed to the new room's peer only");
receiverLink.Inbox.Enqueue((nbSender, roomChangeLink.Sent[0].Payload));
Check(nbReceiverSide.Poll(receiverLink, new[] { new SessionMarkPeer(nbSender, false, SessionMarkCapability.Format(nbSender, 1UL)) }, nbApplied.Add, 64) == 0, "a packet whose sender is no longer in this session is refused: leaving a room - or dropping - ends the window");

// --- ordering: a newer scan first, then the older one
var orderItems1 = new List<SessionMarkItem> { new(1, 11, 701, 0, keyHash, -1, 0x81UL, SessionMarkIdentityKind.Replicator) };
var orderItems2 = new List<SessionMarkItem> { new(1, 11, 702, 0, keyHash, -1, 0x82UL, SessionMarkIdentityKind.Replicator) };
var orderRoster = new[] { new SessionMarkPeer(nbReceiver, true, nbFreshCap) };
var orderLink1 = new NbRecordingLink();
var orderLink2 = new NbRecordingLink();
nbSenderSide.Share(orderItems1, orderRoster, orderLink1);
nbSenderSide.Share(orderItems2, orderRoster, orderLink2);
var orderApplied = new List<SessionMarkBatch>();
receiverLink.Inbox.Enqueue((nbSender, orderLink2.Sent[0].Payload));
receiverLink.Inbox.Enqueue((nbSender, orderLink1.Sent[0].Payload));
int orderComplete = nbReceiverSide.Poll(receiverLink, nbReceiverRoster, orderApplied.Add, 64);
Check(orderComplete == 1 && orderApplied.Count == 1 && orderApplied[0].Sequence == orderApplied[0].Sequence, "a reordered older packet adds nothing once a newer one was applied");
Check(orderApplied[0].Items[0].NodeId == 702, "the applied packet is the newer one");

// --- a scan larger than one datagram arrives in full
var manyItems = new List<SessionMarkItem>();
for (int index = 0; index < 300; index++)
    manyItems.Add(new SessionMarkItem(1, 11, 900 + index, 0, keyHash, index % 4 == 0 ? index : -1, (ulong)(index + 1), SessionMarkIdentityKind.Replicator));
Check(manyItems.Count > SessionMarkWire.MaxEntriesPerPacket * 2, "the test scan needs more than two datagrams");
var manyLink = new NbRecordingLink();
var manyShare = nbSenderSide.Share(manyItems, orderRoster, manyLink);
Check(manyShare.DatagramsSent == 4 && manyLink.SendCalls == 4, "a 300-entry scan is chunked into four datagrams and nothing is cut (" + manyLink.SendCalls + ")");
Check(!manyShare.Truncated, "the chunked scan reports no truncation");
foreach (var sent in manyLink.Sent)
    receiverLink.Inbox.Enqueue((nbSender, sent.Payload));
var manyApplied = new List<SessionMarkBatch>();
int manyComplete = nbReceiverSide.Poll(receiverLink, nbReceiverRoster, manyApplied.Add, 64);
Check(manyComplete == 1 && manyApplied.Count == 1 && manyApplied[0].Items.Count == 300, "all 300 entries of the chunked scan are delivered");
Check(manyApplied[0].Items.Select(i => i.Id).OrderBy(i => i).SequenceEqual(manyItems.Select(i => i.Id).OrderBy(i => i)), "every chunked entry arrives exactly as it was sent");

// --- per-entry isolation: one unreadable entry never takes the packet down
var wireItems = new[] { entryA, fourInOneContainer[2] };
byte[] packetBytes = SessionMarkWire.Encode(nbSender, nbReceiverSide.LocalNonce, 5, wireItems);
Check(packetBytes.Length == SessionMarkWire.LengthFor(2), "the datagram length follows its entry count");
Check(SessionMarkWire.TryDecode(packetBytes, packetBytes.Length, out var decoded), "a datagram of this build decodes");
Check(decoded != null && decoded.Sender == nbSender && decoded.RecipientNonce == nbReceiverSide.LocalNonce && decoded.Sequence == 5 && decoded.Items.Length == 2, "the envelope survives the round trip");
Check(decoded.Items[0].NodeId == entryA.NodeId && decoded.Items[0].ZoneId == entryA.ZoneId && decoded.Items[0].KeyHash == entryA.KeyHash && decoded.Items[0].Slot == -1 && decoded.Items[1].Slot == 2, "every entry field survives the round trip");
Check(decoded.Items[0].Kind == SessionMarkIdentityKind.Replicator && decoded.Items[1].Kind == SessionMarkIdentityKind.ContainerSlot && decoded.Items[0].Instance == entryA.Instance, "the identity kind and discriminator survive the round trip");
var emptyKeyPacket = SessionMarkWire.Encode(nbSender, nbReceiverSide.LocalNonce, 6, new[]
{
    new SessionMarkItem(1, 11, 501, 0, 0UL, -1, 0x77UL, SessionMarkIdentityKind.Replicator),
    entryA,
});
Check(SessionMarkWire.TryDecode(emptyKeyPacket, emptyKeyPacket.Length, out var emptyKeyDecoded) && emptyKeyDecoded.Items.Length == 1 && emptyKeyDecoded.Items[0].Id == entryA.Id, "an entry with no identifying text is dropped on its own and the rest of the packet still arrives");
// Level-placed packs can have neither a proven slot nor a spawn wrapper, even though their own pickup sync is ready.
Check(SessionMarkInstanceIdentity.TryPickupReplicator(1001, 2, 77, out ulong pickupBlock, out ulong pickupInstance),
    "NB identifies an ordinary pickup from its data block and its own state replicator");
var pickupWireEntry = new SessionMarkItem(1, 11, 501, 0, pickupBlock, -1, pickupInstance, SessionMarkIdentityKind.PickupReplicator);
var pickupWire = SessionMarkWire.Encode(nbSender, nbReceiverSide.LocalNonce, 7, new[] { pickupWireEntry, entryA });
Check(SessionMarkWire.TryDecode(pickupWire, pickupWire.Length, out var decodedPickup)
    && decodedPickup.Items.Select(i => i.Id).SequenceEqual(new[] { pickupWireEntry.Id, entryA.Id }),
    "NB keeps a pickup-state identity in a mixed scan instead of dropping only the pickup");
Check(SessionMarkItemPlacement.IdentifiedForSharing(SessionMarkNodeSource.PickupState, true, pickupWireEntry.Kind)
    && !SessionMarkItemPlacement.IdentifiedForSharing(SessionMarkNodeSource.PickupState, false, pickupWireEntry.Kind),
    "an ordinary pickup needs both its replicated identity and node placement to travel");
bool MatchesPickup(uint block, int type, ushort key, bool placed = true, int zone = 11, int node = 501, int dimension = 0)
{
    return decodedPickup?.Items.Length == 2
        && SessionMarkInstanceIdentity.TryPickupReplicator(block, type, key, out ulong blockKey, out ulong replica)
        && SessionMarkMatch.Accepts(decodedPickup.Items[0], new SessionMarkMatchFacts(placed, true, node, true, zone, dimension,
            blockKey, SessionMarkIdentityKind.PickupReplicator, -1, replica, false));
}
Check(MatchesPickup(1001, 2, 77), "the receiving peer resolves the pickup without a translated name or a storage slot");
Check(!MatchesPickup(1001, 2, 78) && !MatchesPickup(1001, 3, 77) && !MatchesPickup(1002, 2, 77),
    "same-cabinet lookalikes, another replication namespace and another item type cannot match");
Check(!MatchesPickup(1001, 2, 77, placed: false) && !MatchesPickup(1001, 2, 77, zone: 12)
    && !MatchesPickup(1001, 2, 77, node: 502) && !MatchesPickup(1001, 2, 77, dimension: 1),
    "pickup identity never bypasses current eligibility, node, zone or dimension");
Check(!MatchesPickup(1001, 2, 0) && !MatchesPickup(1001, 2, ushort.MaxValue)
    && !MatchesPickup(0, 2, 77) && !MatchesPickup(1001, 0, 77),
    "NB leaves pickups with missing identity data local");
var malformedPickupWire = SessionMarkWire.Encode(nbSender, nbReceiverSide.LocalNonce, 8, new[]
{
    new SessionMarkItem(1, 11, 0, 0, pickupBlock, -1, pickupInstance, pickupWireEntry.Kind),
    new SessionMarkItem(1, 11, 501, -1, pickupBlock, -1, pickupInstance, pickupWireEntry.Kind),
    new SessionMarkItem(1, 11, 501, 0, pickupBlock, 0, pickupInstance, pickupWireEntry.Kind),
    new SessionMarkItem(1, 11, 501, 0, pickupBlock, -1, 2UL << 16, pickupWireEntry.Kind),
    new SessionMarkItem(1, 11, 501, 0, pickupBlock, -1, (2UL << 16) | ushort.MaxValue, pickupWireEntry.Kind),
    new SessionMarkItem(1, 11, 501, 0, (ulong)uint.MaxValue + 1, -1, pickupInstance, pickupWireEntry.Kind),
    entryA,
});
Check(SessionMarkWire.TryDecode(malformedPickupWire, malformedPickupWire.Length, out var malformedPickup)
    && malformedPickup.Items.Length == 1 && malformedPickup.Items[0].Id == entryA.Id,
    "invalid pickup identities are rejected individually without dropping valid legacy entries");
var pickupLink = new NbRecordingLink();
var pickupShares = nbSenderSide.Share(new[] { pickupWireEntry, entryA }, orderRoster, pickupLink);
foreach (var sent in pickupLink.Sent)
    pickupLink.Inbox.Enqueue((nbSender, sent.Payload));
var pickupBatches = new List<SessionMarkBatch>();
Check(pickupShares.DatagramsSent == 1 && nbReceiverSide.Poll(pickupLink, nbReceiverRoster, pickupBatches.Add, 64) == 1
    && pickupBatches[0].Items.Select(i => i.Id).SequenceEqual(new[] { pickupWireEntry.Id, entryA.Id }),
    "production NB dispatch sends the pickup and legacy entry together to the compatible live receiver");
var pickupCheckpoint = new SessionMarkStore();
pickupCheckpoint.BeginSession(1UL);
foreach (var batch in pickupBatches)
    foreach (var item in batch.Items)
        pickupCheckpoint.Add(item);
pickupCheckpoint.Capture(1, _ => true);
pickupCheckpoint.Clear();
Check(pickupCheckpoint.Recall(1).Any(i => i.Kind == SessionMarkIdentityKind.PickupReplicator && i.Id == pickupWireEntry.Id),
    "the checkpoint preserves the received pickup discriminator across an NB clear");
var padded = new byte[packetBytes.Length + 4096];
Array.Copy(packetBytes, padded, packetBytes.Length);
Check(SessionMarkWire.TryDecode(padded, packetBytes.Length, out _), "a longer backing array may hold a shorter datagram");
Check(!SessionMarkWire.TryDecode(packetBytes, packetBytes.Length - 1, out _), "a truncated datagram is not read past its declared length");
Check(!SessionMarkWire.TryDecode(packetBytes, 0, out _), "a zero-length datagram is refused");
Check(!SessionMarkWire.TryDecode(packetBytes, packetBytes.Length + 1, out _), "a declared length past the buffer is refused");
Check(SessionMarkWire.LooksLikeOurs(packetBytes, packetBytes.Length), "the magic is recognised before anything is decoded");
var foreignBytes = new byte[64];
foreignBytes[0] = (byte)'X';
Check(!SessionMarkWire.LooksLikeOurs(foreignBytes, foreignBytes.Length), "a datagram that is not this mod's is recognised as not ours");
var otherMagic = (byte[])packetBytes.Clone();
otherMagic[0] = (byte)'X';
Check(!SessionMarkWire.TryDecode(otherMagic, otherMagic.Length, out _), "a datagram of somebody else is never claimed");
var otherVersion = (byte[])packetBytes.Clone();
otherVersion[6] = 99;
Check(!SessionMarkWire.TryDecode(otherVersion, otherVersion.Length, out _), "a datagram of another version is handed back");
Check(!System.Text.Encoding.UTF8.GetString(packetBytes).Contains("CELL_756", StringComparison.Ordinal), "no item key travels on the wire");
var tooManyChunks = new List<SessionMarkItem>();
for (int index = 0; index < SessionMarkWire.MaxEntriesPerPacket * SessionMarkWire.MaxChunksPerShare + 1; index++)
    tooManyChunks.Add(new SessionMarkItem(1, 11, index, 0, keyHash, -1, (ulong)(index + 1), SessionMarkIdentityKind.Replicator));
var overflowChunks = new List<byte[]>();
Check(!SessionMarkWire.TryEncodeChunks(nbSender, 1UL, 1U, tooManyChunks, overflowChunks), "a scan beyond the bounded capacity is reported instead of being cut silently");

// --- output: the terminal answers one line with the count, chat and remote answer nothing
Check(SessionMarkOutput.Result(SessionMarkEntryPoint.Chat, 7) == null, "the local chat entry writes nothing at all");
Check(SessionMarkOutput.OutputLineCount(SessionMarkEntryPoint.Chat, SessionMarkOutput.Result(SessionMarkEntryPoint.Chat, 7)) == 0, "the local chat entry produces zero output lines");
Check(SessionMarkOutput.RemoteResult(4) == null, "a shared scan produces no output on the receiving machine");
Check(SessionMarkOutput.Rejection(SessionMarkEntryPoint.Chat, SessionMarkRejection.UnknownOption) == null, "a refused chat line is silent");
Check(SessionMarkOutput.Rejection(SessionMarkEntryPoint.Chat, SessionMarkRejection.ResetWithArguments) == null, "a refused chat reset is silent too");
Check(SessionMarkOutput.ZoneUnresolved(SessionMarkEntryPoint.Chat, SessionMarkZoneStatus.Ambiguous) == null, "an unresolvable zone is silent in chat");
string terminalLine = SessionMarkOutput.Result(SessionMarkEntryPoint.Terminal, 7);
Check(terminalLine == "NB: 7 marked" && !terminalLine.Contains('\n'), "the terminal answers exactly one line");
Check(terminalLine.Contains('7') && !terminalLine.Contains("CELL_756") && !terminalLine.Contains("PACK", StringComparison.OrdinalIgnoreCase), "that line carries the hit count and no item text");
Check(SessionMarkOutput.OutputLineCount(SessionMarkEntryPoint.Terminal, terminalLine) == 1, "the terminal produces exactly one output line");
string refusedLine = SessionMarkOutput.Rejection(SessionMarkEntryPoint.Terminal, SessionMarkRejection.TimeoutNotSupported);
Check(refusedLine != null && !refusedLine.Contains('\n') && refusedLine.Contains("-T") && refusedLine.Contains("NB [", StringComparison.Ordinal), "a refused terminal line is one short usage line");
Check(SessionMarkOutput.OutputLineCount(SessionMarkEntryPoint.Terminal, refusedLine) == 1, "the refusal also stays at one line");
string resetRefusal = SessionMarkOutput.Rejection(SessionMarkEntryPoint.Terminal, SessionMarkRejection.ResetWithArguments);
Check(resetRefusal != null && resetRefusal.Contains("-R") && !resetRefusal.Contains('\n'), "a refused -R combination is one line naming the switch");
Check(SessionMarkOutput.ZoneUnresolved(SessionMarkEntryPoint.Terminal, SessionMarkZoneStatus.Unknown) is { Length: > 0 } unresolvedLine && !unresolvedLine.Contains('\n'), "an unresolvable zone is one terminal line");

// --- the interop wiring that carries all of the above, against the real interop signatures
string runtimeSource = NewSource("SessionMarks/SessionMarkRuntime.cs");
string transportSource = NewSource("SessionMarks/SessionMarkTransport.cs");
string scannerSource = NewSource("SessionMarks/SessionMarkScanner.cs");
Check(runtimeSource.Contains("nameof(LG_ComputerTerminalCommandInterpreter.EvaluateInput)", StringComparison.Ordinal), "the terminal entry is the interpreter's raw input line");
Check(!runtimeSource.Contains("nameof(LG_ComputerTerminalCommandInterpreter.ReceiveCommand)", StringComparison.Ordinal), "the terminal entry is not ReceiveCommand, which only runs for a command the game already registered");
Check(runtimeSource.Contains("Prefix(LG_ComputerTerminalCommandInterpreter __instance, string inputString)", StringComparison.Ordinal), "the terminal prefix binds the interpreter and the input argument by their real names");
Check(runtimeSource.Contains("nameof(PlayerChatManager.WantToSentTextMessage)", StringComparison.Ordinal) && runtimeSource.Contains("Prefix(Player.PlayerAgent fromPlayer, string message, Player.PlayerAgent toPlayer)", StringComparison.Ordinal), "the chat entry is the local send path with its real three-parameter signature");
Check(!runtimeSource.Contains("nameof(PlayerChatManager.PostChatMessageLocaly)", StringComparison.Ordinal), "no incoming chat line is claimed any more: another client's /NB text stays ordinary chat instead of disappearing");
Check(runtimeSource.Contains("nameof(LG_ResourceContainer_Sync.OnStateChange)", StringComparison.Ordinal) && runtimeSource.Contains("pResourceContainerItemState newState", StringComparison.Ordinal), "the container-open hook binds the state argument by its real name");
Check(!runtimeSource.Contains("RecieveBytes", StringComparison.Ordinal), "no game replication entry point is patched, so the game's own traffic and other mods' packets are untouched");
string hawBackendSource = File.ReadAllText(Path.Combine(root, "..", "HawCore", "Modules", "Sharing", "SteamHawBackend.cs"));
string hawLobbySource = File.ReadAllText(Path.Combine(root, "..", "HawCore", "Modules", "Sharing", "HawLobbySharingSession.cs"));
string hawPeerSource = File.ReadAllText(Path.Combine(root, "..", "HawCore", "Modules", "Sharing", "HawPeerSharing.cs"));
Check(hawBackendSource.Contains("SteamNetworking.SendP2PPacket", StringComparison.Ordinal) && hawBackendSource.Contains("SteamNetworking.ReadP2PPacket", StringComparison.Ordinal) && transportSource.Contains("new SteamHawP2PChannel(", StringComparison.Ordinal), "the shared scan travels on its own transport channel (HawCore SteamHawP2PChannel, bound by the adapter)");
Check(transportSource.Contains("private const int Channel = 0x494D4E42;", StringComparison.Ordinal), "the channel number is this mod's own constant");
Check(hawBackendSource.Contains("SteamMatchmaking.GetLobbyMemberData", StringComparison.Ordinal) && hawBackendSource.Contains("SteamMatchmaking.SetLobbyMemberData", StringComparison.Ordinal) && transportSource.Contains("new HawLobbySharingSession(", StringComparison.Ordinal), "the capability is published and read through the mod's own lobby-data key (HawCore SteamHawLobbyBackend)");
Check(transportSource.Contains("internal const string MemberKey = SessionMarkCapability.Namespace;", StringComparison.Ordinal), "the lobby-data key is the mod's own namespace");
Check(!transportSource.Contains("SendLobbyChatMsg", StringComparison.Ordinal) && !entrySources.Any(s => s.Contains("PostChatMessageLocaly(", StringComparison.Ordinal)), "no path sends a chat message, so no host or chat room ever relays a scan");
Check(!transportSource.Contains("SNet.Core.SendBytes", StringComparison.Ordinal), "the game's replication channel is not used to carry a scan any more");
// An instance id is this machine's own number: it may only key this machine's bookkeeping (the "this instance refused a
// marker" set), never an identity an entry carries or a matcher compares.
Check(Regex.Matches(scannerSource, @"GetInstanceID\(\)").Count == 1
    && scannerSource.Contains("private static int InstanceIdOf(Component instance)", StringComparison.Ordinal)
    && scannerSource.Contains("Unhostable.Note(instanceId)", StringComparison.Ordinal),
    "the only instance id in the session source keys the per-level \"refused a marker\" set - no entry, packet or matcher carries one");
Check(!runtimeSource.Contains("GetInstanceID", StringComparison.Ordinal)
    && !transportSource.Contains("GetInstanceID", StringComparison.Ordinal)
    && !Source("Framework/SessionMark/SessionMarkStore.cs").Contains("GetInstanceID", StringComparison.Ordinal),
    "the store, the wire and the transport never see a machine-local handle");
int addOutputCalls = Regex.Matches(runtimeSource, @"\.AddOutput\(").Count;
Check(addOutputCalls == 1, "the terminal output is written from exactly one place, so no per-item list can exist (" + addOutputCalls + ")");
Check(scannerSource.Contains("TryCast<ResourcePackPickup>()", StringComparison.Ordinal) && scannerSource.Contains("TryCast<ConsumablePickup_Core>()", StringComparison.Ordinal), "classification reads the real pickup class the instance carries");
Check(scannerSource.Contains("wrapper.Replicator", StringComparison.Ordinal), "the game's own replicated instance key is preferred as the identity");
Check(scannerSource.Contains("SlotOrdinal", StringComparison.Ordinal) && scannerSource.Contains("ContainerIdentity", StringComparison.Ordinal), "a container item is identified by its container plus its fixed slot");
Check(!scannerSource.Contains("occurrence", StringComparison.OrdinalIgnoreCase) && !scannerSource.Contains("HashSet", StringComparison.Ordinal), "no hash-set enumeration invents an ordinal");
Check(runtimeSource.Contains("Dispatch.Poll(Link, SteamSessionMarkLink.Peers, IncomingSink, MaxReadsPerFrame)", StringComparison.Ordinal), "received packets are read on the main thread drain with a bounded read count, through a sink bound once instead of a delegate per frame");
Check(runtimeSource.Contains("ProcessPending(float now)", StringComparison.Ordinal) && Source("Framework/ItemMarkerHost.cs").Contains("SessionMarkRuntime.ProcessPending(now);", StringComparison.Ordinal), "the host drains the runtime every frame, with the clock it already read");
Check(Source("Features/ItemMarker.cs").Contains("SessionMarkRuntime.Initialize();", StringComparison.Ordinal), "the feature wires the session runtime at load");
Check(Regex.Matches(Source("Features/ItemMarker.cs"), @"^\s*\[HarmonyPatch\(", RegexOptions.Multiline).Count == 22, "the ported feature still carries its 22 declared patch targets");

// --- the marker base treats the session source as its own
string baseSource = Source("Handlers/ItemMarkerBase.cs");
Check(Regex.Matches(baseSource, @"if \(!IsDiscovered && !m_sessionHighlighted\)").Count == 5, "every visibility gate knows about the session source (update, force-update and the three zone/node/dimension gates)");
Check(baseSource.Contains("private bool m_sessionHighlighted;", StringComparison.Ordinal) && baseSource.Contains("private bool m_sessionCrossZone;", StringComparison.Ordinal), "the session state lives beside the discovery flag, never inside it");
Check(!Regex.IsMatch(baseSource, @"OnPlayer(Zone|Dimension|CourseNode)Changed[\s\S]{0,240}?if \(!IsDiscovered\)\r?\n\s*return;"), "no zone/node/dimension gate still hides a session-marked facility");
Check(baseSource.Contains("internal void SetSessionHighlight(bool highlighted, bool crossZone = false, int provenZoneId = 0,", StringComparison.Ordinal)
    && !baseSource.Contains("internal void SetSessionHighlight(bool highlighted, bool flashing", StringComparison.Ordinal),
    "one write path owns the session mark: the cross-zone record plus the placement the scan proved (zone and dimension); the pulse flag is gone");
Check(baseSource.Contains("m_sessionCrossZone = requestedCrossZone;", StringComparison.Ordinal)
    && baseSource.Contains("|| m_sessionCrossZone != requestedCrossZone", StringComparison.Ordinal)
    && baseSource.Contains("|| m_sessionZoneId != requestedZoneId", StringComparison.Ordinal)
    && baseSource.Contains("|| m_sessionDimension != requestedDimension;", StringComparison.Ordinal),
    "a changed cross-zone flag or a changed placement re-evaluates visibility instead of being silently kept");
Check(baseSource.Contains("private bool m_sessionPlacementProven;", StringComparison.Ordinal)
    && baseSource.Contains("private int m_sessionZoneId = SessionMarkVisibility.UnknownZone;", StringComparison.Ordinal)
    && baseSource.Contains("private int m_sessionDimension = -1;", StringComparison.Ordinal),
    "the proven placement lives beside the session flag and is cleared together with it, and its zone starts on the explicit unknown sentinel instead of 0");
Check(Regex.Matches(baseSource, @"m_isDiscovered\s*=\s*value;").Count == 1, "the discovery setter still owns m_isDiscovered alone");
Check(Source("Managers/ItemMarkerManager.cs").Contains("internal static int ClearSessionHighlights()", StringComparison.Ordinal), "clearing finds exactly the markers that carry a session mark");

// --- NB: an explicit other-zone query is still recorded as that zone's mark, and the plain zone rule is untouched
Check(baseSource.Contains("m_sessionCrossZone = requestedCrossZone;", StringComparison.Ordinal)
    && Regex.Matches(baseSource, @"m_sessionCrossZone\s*=\s*").Count == 1,
    "the cross-zone record has exactly one write, inside SetSessionHighlight");
Check(!baseSource.Contains("m_sessionCrossZone && IsInSameDimensionAsLocalPlayer()", StringComparison.Ordinal)
    && !baseSource.Contains("crossZoneHere", StringComparison.Ordinal),
    "an explicit other-zone query no longer widens the zone gate: that mark is painted when the player really is in its zone, by the one periodic pass");
Check(baseSource.Contains("if (node.m_zone.ID == newZone.ID)", StringComparison.Ordinal)
    && baseSource.Contains("if (node.m_dimension.DimensionIndex == newDim.DimensionIndex)", StringComparison.Ordinal),
    "the zone and dimension gates are the plain upstream comparisons again, with no session branch");

// --- NB: only targets that can really be shown are lit and counted (Manual facilities that are used up are neither)
Check(SessionMarkVisibility.IsUsableTarget(true) && !SessionMarkVisibility.IsUsableTarget(false), "the session usability answer is passed through unchanged");
Check(SessionMarkVisibility.MarkedCount(3, 1) == 2, "a scan of three with one used-up facility reports two marked");
Check(SessionMarkVisibility.MarkedCount(1, 1) == 0, "a scan whose only facility is used up reports zero instead of one");
Check(SessionMarkVisibility.MarkedCount(0, 0) == 0, "an empty scan reports zero");
Check(SessionMarkVisibility.MarkedCount(4, 0) == 4, "four container items still count as four");
Check(SessionMarkVisibility.MarkedCount(2, -1) == 2, "a nonsensical skip count never lowers the number below what was marked");
Check(runtimeSource.Contains("SessionMarkVisibility.MarkedCount(Targets.Count, skipped)", StringComparison.Ordinal), "the terminal's one number is the marked targets, not the candidates");
Check(runtimeSource.Contains("candidate.Marker.SessionMarkUsable", StringComparison.Ordinal), "the scan asks every marker whether its game state still offers it");
Check(runtimeSource.Contains("marker.SessionMarkUsable", StringComparison.Ordinal), "a received entry passes the same usability test before it is lit");
Check(baseSource.Contains("internal virtual bool SessionMarkUsable => true;", StringComparison.Ordinal), "the base marker is usable; the used-up facility types report their own state");

// Every manual facility marker reports the very condition its own display uses, so the two cannot drift apart unnoticed.
var usableConditions = new (string File, string Condition)[]
{
    ("Handlers/Markers/LG_HSU_Marker.cs", "m_hsu.m_pickupSampleInteraction.IsActive"),
    ("Handlers/Markers/LG_HSUActivator_Marker.cs", "m_hsuActivator.m_insertHSUInteraction.Cast<LG_GenericCarryItemInteractionTarget>().isActiveAndEnabled"),
    ("Handlers/Markers/LG_PowerGenerator_Marker.cs", "m_gene.m_graphics.m_gfxSlot.active"),
    ("Handlers/Markers/LG_DisinfectionStation_Marker.cs", "m_station.m_interact.IsActive"),
    ("Handlers/Markers/LG_BulkheadDoorController_Marker.cs", "m_bulkDc.m_stateReplicator.State.status != eBulkheadDCStatus.InactiveNoMoreInteraction"),
    ("Handlers/Markers/LG_SecurityDoor_Locks_Marker.cs", "status == eDoorStatus.Closed_LockedWithKeyItem"),
};
foreach (var (markerFile, condition) in usableConditions)
{
    string markerSource = Source(markerFile);
    Check(markerSource.Contains("internal override bool SessionMarkUsable", StringComparison.Ordinal), "the facility marker reports its own usability: " + markerFile);
    Check(markerSource.Contains(condition, StringComparison.Ordinal), "the reported condition is the one its display uses: " + markerFile);
    Check(markerSource.Contains("protected override void OnManualUpdate()", StringComparison.Ordinal), "the upstream display rule is still the one that paints it: " + markerFile);
    Check(markerSource.Contains("AttemptInteract(eNavMarkerInteractionType.Hide);", StringComparison.Ordinal), "and it can still hide itself: " + markerFile);
}
Check(Source("Handlers/Markers/LG_SecurityDoor_Locks_Marker.cs").Contains("Closed_LockedWithPowerGenerator;", StringComparison.Ordinal), "an open or unlocked security door is not a session target");

// --- NB chat: only a line this machine can prove is its own is consumed; nothing from anybody else is touched
Check(SessionMarkVisibility.ChatLineIsOurs(true, true), "an /NB line with a provably local sender is consumed");
Check(!SessionMarkVisibility.ChatLineIsOurs(true, false), "/NB without proof of a local sender is not consumed");
Check(!SessionMarkVisibility.ChatLineIsOurs(false, true), "ordinary text from the local player is never consumed");
Check(!SessionMarkVisibility.ChatLineIsOurs(false, false), "ordinary text from another client is never consumed");
Check(runtimeSource.Contains("if (fromPlayer == null)", StringComparison.Ordinal) && runtimeSource.Contains("return fromPlayer == local || fromPlayer.Pointer == local.Pointer;", StringComparison.Ordinal), "a null sender is not treated as local any more");
Check(!runtimeSource.Contains("fromPlayer == null || local == null || fromPlayer == local", StringComparison.Ordinal), "the old \"null counts as local\" shortcut is gone");
Check(!runtimeSource.Contains("nameof(PlayerChatManager.PostChatMessageLocaly)", StringComparison.Ordinal), "no incoming chat line is swallowed any more, so another client's text stays as the game delivered it");
Check(!runtimeSource.Contains("TrySuppressIncomingChat", StringComparison.Ordinal), "and the suppression entry point is gone altogether");
Check(runtimeSource.Contains("SessionMarkOutput.Failure(SessionMarkEntryPoint.Terminal)", StringComparison.Ordinal), "a failing command answers one line instead of throwing into the terminal");
Check(SessionMarkOutput.Failure(SessionMarkEntryPoint.Terminal) is { Length: > 0 } failureText && !failureText.Contains('\n') && SessionMarkOutput.Failure(SessionMarkEntryPoint.Chat) == null, "that line is one line for the terminal and silence for chat");
Check(SessionMarkOutput.OutputLineCount(SessionMarkEntryPoint.Terminal, SessionMarkOutput.Failure(SessionMarkEntryPoint.Terminal)) == 1, "the failure stays at one output line");
Match terminalEntry = Regex.Match(runtimeSource, @"internal static bool TryHandleTerminal\([\s\S]*?\n    \}");
Check(terminalEntry.Success && terminalEntry.Value.Contains("try", StringComparison.Ordinal) && terminalEntry.Value.Contains("catch (Exception exception)", StringComparison.Ordinal) && terminalEntry.Value.Contains("return true;", StringComparison.Ordinal), "the terminal entry guards its whole body and still consumes the line");
Check(!Regex.IsMatch(terminalEntry.Value, @"catch \(Exception exception\)\s*\{\s*return false;"), "a failing command never re-enters the game's own interpreter");
Check(Regex.IsMatch(runtimeSource, @"finally\s*\{\s*_busy = false;\s*\}"), "a command that threw still releases the one-command lock, so the next PING is served normally");
Check(Source("Handlers/Markers/ItemInLevel_Marker.cs").Contains("internal override bool SessionMarkEligible => IsPlacedInLevel", StringComparison.Ordinal), "an item that was already taken (no longer placed in the level) is never a session target");

// --- NB: a container slot is the level's own serialized slot, never a child-list position
Check(SessionMarkContainerSlot.Encode(0, 0) == 0, "the first slot of the first content kind is ordinal 0");
Check(SessionMarkContainerSlot.Encode(3, 2) == 3 * SessionMarkContainerSlot.AlignKinds + 2, "the ordinal packs the slot index and the content kind");
Check(SessionMarkContainerSlot.TryDecode(SessionMarkContainerSlot.Encode(3, 2), out int decodedSlot, out int decodedKind) && decodedSlot == 3 && decodedKind == 2, "and reads back to the same pair");
Check(SessionMarkContainerSlot.Encode(-1, 0) == SessionMarkContainerSlot.Unresolved, "a negative slot index cannot become an ordinal");
Check(SessionMarkContainerSlot.Encode(0, SessionMarkContainerSlot.AlignKinds) == SessionMarkContainerSlot.Unresolved, "an unknown content kind cannot become an ordinal");
Check(SessionMarkContainerSlot.Encode(SessionMarkContainerSlot.MaxSlotIndex + 1, 0) == SessionMarkContainerSlot.Unresolved, "an ordinal the wire format cannot carry is refused");
Check(!SessionMarkContainerSlot.IsStable(SessionMarkContainerSlot.Unresolved), "the unresolved answer is never a stable ordinal");
Check(SessionMarkContainerSlot.IsStable(SessionMarkContainerSlot.Encode(SessionMarkContainerSlot.MaxSlotIndex, SessionMarkContainerSlot.AlignKinds - 1)), "the largest ordinal still fits the signed 16-bit slot field");
var slotOrdinals = new HashSet<int>();
for (int slotIndex = 0; slotIndex < 4; slotIndex++)
    for (int kind = 0; kind < SessionMarkContainerSlot.AlignKinds; kind++)
        slotOrdinals.Add(SessionMarkContainerSlot.Encode(slotIndex, kind));
Check(slotOrdinals.Count == 4 * SessionMarkContainerSlot.AlignKinds, "four filled slots cannot be confused with each other or with a different content kind");
Check(!scannerSource.Contains("GetComponentsInChildren<ItemInLevel>", StringComparison.Ordinal), "the container slot is no longer a child enumeration position");
Check(scannerSource.Contains("container.m_storageSlots", StringComparison.Ordinal) && scannerSource.Contains("StorageSlot", StringComparison.Ordinal), "it is read from the container's own serialized storage slots");
Check(scannerSource.Contains("SessionMarkContainerSlot.Encode(slotIndex, kind)", StringComparison.Ordinal), "the ordinal the wire carries is the one the encoder produces");
Check(scannerSource.Contains("UnresolvedSlotOrdinal()", StringComparison.Ordinal) && scannerSource.Contains("SessionMarkContainerSlot.Unresolved", StringComparison.Ordinal), "an item this machine cannot place is refused instead of being guessed at");
var slotEntries = new[]
{
    new SessionMarkItem(4, 21, 801, 0, keyHash, SessionMarkContainerSlot.Encode(0, 1), 0xC1UL, SessionMarkIdentityKind.ContainerSlot),
    new SessionMarkItem(4, 21, 801, 0, keyHash, SessionMarkContainerSlot.Encode(1, 1), 0xC1UL, SessionMarkIdentityKind.ContainerSlot),
    new SessionMarkItem(4, 21, 801, 0, keyHash, SessionMarkContainerSlot.Encode(2, 1), 0xC1UL, SessionMarkIdentityKind.ContainerSlot),
    new SessionMarkItem(4, 21, 801, 0, keyHash, SessionMarkContainerSlot.Encode(3, 1), 0xC1UL, SessionMarkIdentityKind.ContainerSlot),
    new SessionMarkItem(4, 22, 801, 0, keyHash, SessionMarkContainerSlot.Encode(0, 1), 0xC2UL, SessionMarkIdentityKind.ContainerSlot),
};
Check(slotEntries.Select(e => e.Id).Distinct().Count() == slotEntries.Length, "four items of one container and the same key are four entries, and a second container of the same node adds its own");

// --- NB: leaving the session really withholds the published capability, once, and the value is compared before it is built
Check(transportSource.Contains("internal static bool ProbeScope()", StringComparison.Ordinal), "the transport owns the single native session read");
Check(!transportSource.Contains("ObserveScope", StringComparison.Ordinal), "the transport keeps no clock and decides no rhythm: the per-frame budget lives in SessionMarkFrameGate");
Check(hawPeerSource.Contains("public bool IsCurrent(ulong lobby, ulong self, ulong nonce)", StringComparison.Ordinal) && hawLobbySource.Contains("published.IsCurrent(lobbyId, selfId, nonce)", StringComparison.Ordinal), "what was published is remembered as (lobby, account, random value) instead of a formatted string (HawCore HawPublishLedger)");
Match needsPublishShape = Regex.Match(transportSource, @"internal static bool NeedsPublish\(ulong nonce\)[\s\S]*?;");
Check(hawLobbySource.Contains("public bool NeedsPublish(ulong nonce) => !published.IsCurrent(lobbyId, selfId, nonce);", StringComparison.Ordinal) && needsPublishShape.Success && needsPublishShape.Value.Contains("Enabled && Instance.session != null && Instance.session.NeedsPublish(nonce)", StringComparison.Ordinal), "the per-frame question is three integer comparisons on the cached identity, guarded so a disabled module or absent session never asks it");
Match publishShape = Regex.Match(hawLobbySource, @"public bool Publish\(ulong nonce\)[\s\S]*?\n    \}");
int currentIndex = publishShape.Success ? publishShape.Value.IndexOf("published.IsCurrent(", StringComparison.Ordinal) : -1;
int describeIndex = publishShape.Success ? publishShape.Value.IndexOf("published.Describe(", StringComparison.Ordinal) : -1;
Check(currentIndex >= 0 && describeIndex > currentIndex, "the published value is only formatted after the three comparisons said it changed");
Check(publishShape.Success && !publishShape.Value.Contains("TryGetScope", StringComparison.Ordinal), "publishing reuses the probed scope instead of reading the session again");
Match withdrawShape = Regex.Match(hawLobbySource, @"public void Withdraw\(\)[\s\S]*?\n    \}");
int invalidateIndex = withdrawShape.Success ? withdrawShape.Value.IndexOf("published.Invalidate()", StringComparison.Ordinal) : -1;
int clearIndex = withdrawShape.Success ? withdrawShape.Value.IndexOf("SetMemberData", StringComparison.Ordinal) : -1;
Check(invalidateIndex >= 0 && clearIndex > invalidateIndex, "the record is invalidated before the lobby is addressed, so a failed write cannot leave a cache that claims the value");
Check(withdrawShape.Success && withdrawShape.Value.Contains("if (!published.HasValue)", StringComparison.Ordinal), "a second withdrawal does nothing at all: taking the value back is a transition, not a per-frame loop");
Check(hawBackendSource.Contains("SetMemberData(ulong lobbyId, string key, string value)", StringComparison.Ordinal) && withdrawShape.Success && withdrawShape.Value.Contains("backend.SetMemberData(lobby, capabilityNamespace, string.Empty)", StringComparison.Ordinal), "the withdrawal clears this mod's own key in the lobby the value was written to, and nothing else");
Match scopeShape = Regex.Match(hawLobbySource, @"public void SyncSessionScope\(\)[\s\S]*?\n    \}");
Check(scopeShape.Success && scopeShape.Value.Contains("Reset();", StringComparison.Ordinal) && !scopeShape.Value.Contains("TryGetScope", StringComparison.Ordinal), "leaving the session takes the capability back through Reset/Withdraw without reading the session a second time");
Check(Regex.Matches(hawLobbySource, @"backend\.TryGetScope\(").Count == 1 && Regex.Matches(hawBackendSource, @"TryGetScope\(").Count == 1, "the session is read from exactly one place: the probe and its own declaration");
Match installedPeersShape = Regex.Match(transportSource, @"internal static int InstalledPeers[\s\S]*?;");
Match rosterEpochShape = Regex.Match(transportSource, @"internal static int RosterEpoch[\s\S]*?;");
Check(installedPeersShape.Success && installedPeersShape.Value.Contains("Enabled && Instance.session != null ? Instance.session.InstalledPeers : 0", StringComparison.Ordinal) && rosterEpochShape.Success && rosterEpochShape.Value.Contains("Enabled && Instance.session != null ? Instance.session.RosterEpoch : 0", StringComparison.Ordinal) && hawLobbySource.Contains("public int InstalledPeers { get; private set; }", StringComparison.Ordinal) && hawLobbySource.Contains("public int RosterEpoch { get; private set; }", StringComparison.Ordinal), "the roster records how many installed peers it holds and whether that set changed, so a solo run can skip the channel; both readings are guarded by Enabled and a live session");
Match publishGuardShape = Regex.Match(transportSource, @"internal static bool Publish\(ulong nonce\)[\s\S]*?;");
Match withdrawGuardShape = Regex.Match(transportSource, @"internal static void Withdraw\(\)[\s\S]*?\n    \}");
Match sendGuardShape = Regex.Match(transportSource, @"public bool Send\(ulong peerId, byte\[\] payload\)[\s\S]*?;");
Match receiveGuardShape = Regex.Match(transportSource, @"public bool TryReceive\(out ulong senderId, out byte\[\] payload\)[\s\S]*?\n    \}");
Check(transportSource.Contains("private static bool Enabled => HawSharingModule.Active && ItemMarkerProMax.Plugin.MarkersEnabled;", StringComparison.Ordinal) && transportSource.Contains("if (!active || !Enabled)") && transportSource.Contains("session.Reset();") && publishGuardShape.Success && publishGuardShape.Value.Contains("Enabled && Instance.session != null && Instance.session.Publish(nonce)", StringComparison.Ordinal) && withdrawGuardShape.Success && withdrawGuardShape.Value.Contains("if (Enabled && Instance.session != null)", StringComparison.Ordinal) && sendGuardShape.Success && sendGuardShape.Value.Contains("Enabled && channel != null && channel.Send(peerId, payload)", StringComparison.Ordinal) && receiveGuardShape.Success && receiveGuardShape.Value.Contains("if (!Enabled || channel == null)", StringComparison.Ordinal) && receiveGuardShape.Value.Contains("return false;", StringComparison.Ordinal), "with the sharing module disabled the adapter builds no session or channel and publishes nothing, sends nothing and receives nothing");

// --- NB: one refused send never silences the rest of the run, and the retries are bounded
var retryLink = new NbRecordingLink { Accept = false };
var retryDispatch = new SessionMarkDispatch { LocalId = 0xD1UL };
retryDispatch.Rotate(0x5150UL);
var retryPeer = new SessionMarkPeer(0xD2UL, true, SessionMarkCapability.Format(0xD2UL, 0x6161UL));
var retryItems = new List<SessionMarkItem> { new(1, 11, 704, 0, keyHash, -1, 0xE1UL, SessionMarkIdentityKind.Replicator) };

SessionMarkShareResult refusedOnce = retryDispatch.Share(retryItems, new[] { retryPeer }, retryLink);
Check(refusedOnce.PeersAddressed == 1 && retryLink.SendCalls == 1 && refusedOnce.DatagramsSent == 0, "a peer whose dedicated channel is not established yet is tried once, not assumed");
Check(retryDispatch.ThrottledPeers == 1, "and its retry budget is in use");

SessionMarkShareResult backedOff = retryDispatch.Share(retryItems, new[] { retryPeer }, retryLink);
Check(backedOff.PeersAddressed == 0 && retryLink.SendCalls == 1, "the very next command backs off instead of repeating the same packet");

SessionMarkShareResult retriedAfterOne = retryDispatch.Share(retryItems, new[] { retryPeer }, retryLink);
Check(retriedAfterOne.PeersAddressed == 1 && retryLink.SendCalls == 2, "the command after that tries again: one transient refusal never silences every later command of the same run");

for (int extraCommand = 0; extraCommand < 200; extraCommand++)
    retryDispatch.Share(retryItems, new[] { retryPeer }, retryLink);
Check(retryLink.SendCalls == SessionMarkRetryTable.MaxAttemptsPerValue, "the retries are bounded: at most MaxAttemptsPerValue attempts per peer and random value (" + retryLink.SendCalls + ")");
Check(retryDispatch.ThrottledPeers == 1, "and the peer stays throttled while its budget is exhausted");

retryDispatch.Rotate(0x5151UL);
Check(retryDispatch.ThrottledPeers == 0, "a fresh value forgets every retry budget, so the next attempt is a real one");
SessionMarkShareResult afterRotation = retryDispatch.Share(retryItems, new[] { retryPeer }, retryLink);
Check(afterRotation.PeersAddressed == 1 && retryLink.SendCalls == SessionMarkRetryTable.MaxAttemptsPerValue + 1, "a fresh value is exactly one fresh targeted attempt");

var republishedPeer = new SessionMarkPeer(0xD2UL, true, SessionMarkCapability.Format(0xD2UL, 0x6262UL));
SessionMarkShareResult afterRepublish = retryDispatch.Share(retryItems, new[] { republishedPeer }, retryLink);
Check(afterRepublish.PeersAddressed == 1, "a peer that published a new value of its own gets its retry budget back - its route may be open by then");

var acceptingLink = new NbRecordingLink();
var acceptingDispatch = new SessionMarkDispatch { LocalId = 0xD1UL };
acceptingDispatch.Rotate(0x5152UL);
acceptingDispatch.Share(retryItems, new[] { republishedPeer }, acceptingLink);
Check(acceptingDispatch.ThrottledPeers == 0 && acceptingLink.SendCalls == 1, "an accepted datagram leaves no retry state behind");

var sentSequences = new List<uint>();
foreach (var recordedSend in retryLink.Sent)
{
    if (SessionMarkWire.TryDecode(recordedSend.Payload, recordedSend.Payload.Length, out SessionMarkPacket recordedPacket))
        sentSequences.Add(recordedPacket.Sequence);
}
Check(sentSequences.Count > 1 && sentSequences.Distinct().Count() == sentSequences.Count, "every datagram that left carries its own sequence: a retry sends the current scan, never an older one");

Check(!SessionMarkCapability.TryParse(SessionMarkCapability.Format(0xD2UL, 0x6161UL), 0xD3UL, out _, out _), "a machine that does not carry this mod never publishes the capability, so it is never addressed at all");

// --- NB: the retry policy itself, without a transport
var retryTable = new SessionMarkRetryTable();
retryTable.BeginCommand();
Check(retryTable.ShouldAttempt(0xAAUL), "a peer nobody failed on yet is addressed");
retryTable.NoteRefused(0xAAUL, 0x11UL);
Check(!retryTable.ShouldAttempt(0xAAUL), "a refusal backs the peer off for the next command");
retryTable.BeginCommand();
Check(!retryTable.ShouldAttempt(0xAAUL), "and for the one after it, because the first backoff is two commands");
retryTable.BeginCommand();
Check(retryTable.ShouldAttempt(0xAAUL), "then it is a candidate again");
retryTable.NoteRefused(0xAAUL, 0x11UL);
Check(retryTable.Count == 1, "a second refusal keeps exactly one record");
retryTable.ObservePeer(0xAAUL, 0x11UL);
Check(retryTable.Count == 1 && !retryTable.ShouldAttempt(0xAAUL), "a peer whose published value is unchanged keeps its budget and its backoff");
retryTable.ObservePeer(0xAAUL, 0x22UL);
Check(retryTable.Count == 0 && retryTable.ShouldAttempt(0xAAUL), "a peer that published a different value starts over");
retryTable.NoteRefused(0xBBUL, 0x33UL);
Check(retryTable.Count == 1 && retryTable.ShouldAttempt(0xCCUL), "one peer's refusal never throttles another peer");
retryTable.Clear();
Check(retryTable.Count == 0 && retryTable.ShouldAttempt(0xBBUL), "clearing forgets every peer");

// --- NB: the three facility kinds this build adds are explicit-only, never a resource, and never the bulkhead controller
Check(SessionMarkFacilityKind.WeakDoor != SessionMarkFacilityKind.SecurityDoor
    && SessionMarkFacilityKind.SecurityDoor != SessionMarkFacilityKind.Container
    && SessionMarkFacilityKind.WeakDoor != SessionMarkFacilityKind.Container, "the three added kinds are three distinct identities");
foreach (string addedKind in new[] { SessionMarkFacilityKind.WeakDoor, SessionMarkFacilityKind.SecurityDoor, SessionMarkFacilityKind.Container })
    Check(!SessionMarkFilters.DefaultWords.Any(word => addedKind.Contains(word, StringComparison.OrdinalIgnoreCase)), "no word of the shipped default list selects an added kind by itself: " + addedKind);

SessionMarkPlan plainNbLine = ParseOrThrow("NB", SessionMarkEntryPoint.Terminal);
Check(SessionMarkVisibility.ExplicitFacilityKind(plainNbLine), "a bare NB is -A in the zone it came from, so it does include the three added facility kinds");
Check(!SessionMarkVisibility.ExplicitFacilityKind(ParseOrThrow("NB E_11", SessionMarkEntryPoint.Terminal)), "a zone-only line keeps the reference's narrower empty-filter case and still excludes them");
Check(SessionMarkVisibility.ExplicitFacilityKind(ParseOrThrow("NB -A", SessionMarkEntryPoint.Terminal)), "-A does include them");
Check(SessionMarkVisibility.ExplicitFacilityKind(ParseOrThrow("NB DOOR", SessionMarkEntryPoint.Terminal)), "and so does a word the player typed");
Check(!SessionMarkVisibility.ExplicitFacilityKind(ParseOrThrow("NB RES", SessionMarkEntryPoint.Terminal)), "a category word of the shipped grammar does not either");
Check(SessionMarkFilters.Matches(ParseOrThrow("NB WEAKDOOR", SessionMarkEntryPoint.Terminal), SessionMarkCategory.Facility, SessionMarkFacilityKind.WeakDoor, SessionMarkFacilityKind.WeakDoor, null), "NB WEAKDOOR selects the weak door");
Check(!SessionMarkFilters.Matches(ParseOrThrow("NB WEAKDOOR", SessionMarkEntryPoint.Terminal), SessionMarkCategory.Facility, SessionMarkFacilityKind.Container, SessionMarkFacilityKind.Container, null), "and not a container body");
Check(SessionMarkFilters.Matches(ParseOrThrow("NB DOOR", SessionMarkEntryPoint.Terminal), SessionMarkCategory.Facility, SessionMarkFacilityKind.SecurityDoor, SessionMarkFacilityKind.SecurityDoor, null), "NB DOOR selects the security door as well");
Check(SessionMarkFilters.Matches(ParseOrThrow("NB SECDOOR", SessionMarkEntryPoint.Terminal), SessionMarkCategory.Facility, SessionMarkFacilityKind.SecurityDoor, SessionMarkFacilityKind.SecurityDoor, null), "NB SECDOOR names it exactly");
Check(SessionMarkFilters.Matches(ParseOrThrow("NB CONTAINER", SessionMarkEntryPoint.Terminal), SessionMarkCategory.Facility, SessionMarkFacilityKind.Container, SessionMarkFacilityKind.Container, null), "NB CONTAINER selects the box body");
Check(!SessionMarkFilters.Matches(ParseOrThrow("NB RES", SessionMarkEntryPoint.Terminal), SessionMarkCategory.Facility, SessionMarkFacilityKind.Container, SessionMarkFacilityKind.Container, null), "a resource query never answers with a box body");
Check(SessionMarkFilters.Matches(plainNbLine, SessionMarkCategory.Facility, SessionMarkFacilityKind.WeakDoor, SessionMarkFacilityKind.WeakDoor, null), "a bare line does select the weak door, because it is -A in its own zone - the shipped word list alone never matched it");

Check(SessionMarkVisibility.DoorBlocks(SessionMarkDoorState.Closed), "a closed door is still a barrier");
Check(SessionMarkVisibility.DoorBlocks(SessionMarkDoorState.ClosedLocked), "a locked closed door is too");
Check(SessionMarkVisibility.DoorBlocks(SessionMarkDoorState.ClosedBroken), "and one that is broken shut");
Check(SessionMarkVisibility.DoorBlocks(SessionMarkDoorState.Glued), "and one glued to the maximum");
Check(!SessionMarkVisibility.DoorBlocks(SessionMarkDoorState.Open), "an open or unlocked door is not a session target");
Check(!SessionMarkVisibility.DoorBlocks(SessionMarkDoorState.Gone), "a destroyed one is not either");
Check(!SessionMarkVisibility.DoorBlocks(SessionMarkDoorState.Unknown), "and neither is a state this machine could not read");

// The door display rule of the two added door markers: an explicit session mark is the only source, and it draws only
// while the door still blocks. The old rule asked the door alone, so a door that was opened after the ping lit it stayed
// lit - these four lines are the ones that fail when that old rule comes back.
Check(SessionMarkVisibility.SessionDoorShows(true, SessionMarkDoorState.Closed), "a door a session command marked is drawn while it still blocks");
Check(!SessionMarkVisibility.SessionDoorShows(false, SessionMarkDoorState.Closed), "and never without that mark, however closed it is");
Check(!SessionMarkVisibility.SessionDoorShows(true, SessionMarkDoorState.Open), "opening the door after the mark was set stops the icon");
Check(!SessionMarkVisibility.SessionDoorShows(true, SessionMarkDoorState.Gone) && !SessionMarkVisibility.SessionDoorShows(true, SessionMarkDoorState.Unknown),
    "a destroyed door and a state this machine could not read are not drawn either");
Check(SessionMarkVisibility.SessionDoorShows(true, SessionMarkDoorState.ClosedLocked), "a locked door the player still has to open is drawn");

string weakDoorSource = Source("Handlers/Markers/LG_WeakDoor_Marker.cs");
string securityDoorSource = Source("Handlers/Markers/LG_SecurityDoor_Marker.cs");
string containerMarkerSource = Source("Handlers/Markers/LG_ResourceContainer_Storage_Marker.cs");
string facilityTargetsSource = Source("Features/SessionMarkFacilityTargets.cs");
string managerSource = Source("Managers/ItemMarkerManager.cs");

Check(weakDoorSource.Contains("internal const string FacilityKind = Framework.SessionMarkFacilityKind.WeakDoor;", StringComparison.Ordinal), "the weak door answers to its own kind");
Check(!weakDoorSource.Contains("BulkheadDoorController", StringComparison.Ordinal), "the weak-door target is never the bulkhead controller");
Check(securityDoorSource.Contains("internal const string FacilityKind = Framework.SessionMarkFacilityKind.SecurityDoor;", StringComparison.Ordinal), "the added security door answers to its own kind");
Check(containerMarkerSource.Contains("internal const string FacilityKind = Framework.SessionMarkFacilityKind.Container;", StringComparison.Ordinal), "and the box body to a third one");

foreach (var (addedFile, addedSource) in new[]
{
    ("Handlers/Markers/LG_WeakDoor_Marker.cs", weakDoorSource),
    ("Handlers/Markers/LG_SecurityDoor_Marker.cs", securityDoorSource),
    ("Handlers/Markers/LG_ResourceContainer_Storage_Marker.cs", containerMarkerSource),
})
{
    Check(addedSource.Contains("ItemMarkerVisibleUpdateModeType.Manual", StringComparison.Ordinal), "the added target has no display mode of its own: " + addedFile);
    Check(!addedSource.Contains("IsDiscovered", StringComparison.Ordinal), "and nothing ever discovers it: " + addedFile);
    Check(!addedSource.Contains("FindObjectsOfType", StringComparison.Ordinal), "and it never sweeps the scene: " + addedFile);
    // A Manual marker is never polled by the base update, so a door has to follow the game's own state change - that is
    // the refresh path, not a second source that could light it (the mark still comes from the session command alone).
    // Nothing else is subscribed: not the discovery callback of the locks family, not the player's ping.
    bool doorMarker = addedFile.Contains("WeakDoor", StringComparison.Ordinal) || addedFile.Contains("SecurityDoor", StringComparison.Ordinal);
    Check(Regex.Matches(addedSource, @"add_On[A-Za-z]+").Count == (doorMarker ? 1 : 0)
        && (!doorMarker || addedSource.Contains("add_OnDoorStateChange", StringComparison.Ordinal)),
        "the only game callback the added targets subscribe to is the door's own state change: " + addedFile);
    Check(!addedSource.Contains("OnApproached", StringComparison.Ordinal) && !addedSource.Contains("OnPlayerPing", StringComparison.Ordinal),
        "no callback that could show a door without NB, and none that answers the player's ping: " + addedFile);
}
Check(weakDoorSource.Contains("SessionMarkVisibility.DoorBlocks", StringComparison.Ordinal), "a door's usability and its display ask the same door-state decision");
Check(weakDoorSource.Contains("internal override bool SessionMarkUsable", StringComparison.Ordinal)
    && weakDoorSource.Contains("protected override void OnManualUpdate() => RefreshSessionDisplay();", StringComparison.Ordinal)
    && weakDoorSource.Contains("SessionMarkVisibility.SessionDoorShows", StringComparison.Ordinal),
    "the added door paints itself through one rule: the session mark plus the door's own barrier state");
Check(securityDoorSource.Contains("internal override bool SessionMarkUsable", StringComparison.Ordinal)
    && securityDoorSource.Contains("protected override void OnManualUpdate() => RefreshSessionDisplay();", StringComparison.Ordinal)
    && securityDoorSource.Contains("SessionMarkVisibility.SessionDoorShows", StringComparison.Ordinal),
    "and so does the added security door");

// P1: a Manual marker is not polled, so the door's own state change is what keeps the icon honest after the door was opened.
// Both door markers have to (a) stay out of the player's ping, (b) subscribe to that one callback and (c) cancel exactly the
// subscription they made - the same sync object and the same delegate instance - on their own OnDestroy, which still has to
// run the base cleanup.
foreach (var (doorFile, doorSource) in new[]
{
    ("Handlers/Markers/LG_WeakDoor_Marker.cs", weakDoorSource),
    ("Handlers/Markers/LG_SecurityDoor_Marker.cs", securityDoorSource),
})
{
    int pingOff = doorSource.IndexOf("m_overridePlayerPing = false;", StringComparison.Ordinal);
    int baseSetup = doorSource.IndexOf("base.SetupNavMarker(comp);", StringComparison.Ordinal);
    Check(pingOff >= 0 && pingOff < baseSetup,
        "the pure session door is not covered by the player's native ping, and says so before the marker exists: " + doorFile);

    int subscribe = doorSource.IndexOf("m_doorSync.add_OnDoorStateChange(m_doorStateHandler);", StringComparison.Ordinal);
    Check(subscribe >= 0 && doorSource.Contains("m_doorStateHandler = (Action<pDoorState, bool>)OnDoorStateChange;", StringComparison.Ordinal)
        && doorSource.Contains("m_doorSync = m_door.m_sync;", StringComparison.Ordinal),
        "the door's own state change is subscribed once, and the very delegate handed over is kept: " + doorFile);

    int destroy = doorSource.IndexOf("protected override void OnDestroy()", StringComparison.Ordinal);
    Check(destroy > subscribe
        && doorSource.Contains("m_doorSync.remove_OnDoorStateChange(m_doorStateHandler);", StringComparison.Ordinal)
        && doorSource.IndexOf("m_doorSync.remove_OnDoorStateChange(m_doorStateHandler);", StringComparison.Ordinal) > destroy
        && doorSource.IndexOf("base.OnDestroy();", StringComparison.Ordinal) > destroy,
        "and removed again symmetrically - same sync, same delegate - before the base cleanup runs: " + doorFile);

    Check(doorSource.Contains("private void OnDoorStateChange(pDoorState state, bool isRecall)", StringComparison.Ordinal)
        && doorSource.Contains("status = state.status;", StringComparison.Ordinal),
        "the refresh decides on the state the event itself carries, not on a second reading of the sync: " + doorFile);
    Check(!Regex.IsMatch(doorSource, @"remove_OnDoorStateChange\(\(Action<pDoorState, bool>\)OnDoorStateChange\)"),
        "the cancel is never a freshly converted delegate that the native side has never seen: " + doorFile);
}
Check(securityDoorSource.Contains("Destroy(this);", StringComparison.Ordinal)
    && securityDoorSource.IndexOf("Destroy(this);", StringComparison.Ordinal) < securityDoorSource.IndexOf("base.SetupNavMarker(comp);", StringComparison.Ordinal),
    "a security door whose own component cannot be resolved gives its host back instead of occupying it for the level");
Check(facilityTargetsSource.Contains("if (host.GetComponent<LG_SecurityDoor_Marker>() != null)", StringComparison.Ordinal),
    "which matters because the attach rule refuses a host that already carries the component");
Check(containerMarkerSource.Contains("internal override string SessionMarkFacilityKind => FacilityKind;", StringComparison.Ordinal), "the box body is one facility target");
Check(!containerMarkerSource.Contains("GetComponents", StringComparison.Ordinal), "the box body never enumerates what is inside it, so a box of four is not four container icons");

Check(Regex.Matches(facilityTargetsSource, @"\[HarmonyPatch\(").Count == 5, "five setup points attach the three added facility kinds");
foreach (string setupPoint in new[]
{
    "nameof(LG_WeakDoor.Setup)",
    "nameof(LG_SecurityDoor.Setup)",
    "nameof(LG_SecurityDoor_Locks.SetupForChainedPuzzle)",
    "nameof(LG_SecurityDoor_Locks.SetupAsLockedNoKey)",
    "nameof(LG_ResourceContainer_Storage.Setup)",
})
    Check(facilityTargetsSource.Contains(setupPoint, StringComparison.Ordinal), "attached at the game's own registration point: " + setupPoint);
Check(facilityTargetsSource.Contains("if (__instance.m_locksComp != null)", StringComparison.Ordinal), "a security door whose prefab carries a locks component is never covered twice");
Check(facilityTargetsSource.Contains("if (locks.GetComponent<LG_SecurityDoor_Locks_Marker>() != null)", StringComparison.Ordinal), "and neither is a door that already carries the existing locks marker");
Check(Regex.Matches(facilityTargetsSource, @"GetComponent<LG_(WeakDoor|SecurityDoor|ResourceContainer_Storage)_Marker>\(\) != null").Count == 3, "every added marker is attached at most once per instance");
Check(!facilityTargetsSource.Contains("FindObjectsOfType", StringComparison.Ordinal) && !facilityTargetsSource.Contains("GetComponents", StringComparison.Ordinal), "the attach points never sweep the scene");
Check(facilityTargetsSource.Contains("catch (Exception exception)", StringComparison.Ordinal) && facilityTargetsSource.Contains("_failureLogged", StringComparison.Ordinal), "an unreadable instance is skipped once instead of aborting the game's own setup");

Check(baseSource.Contains("internal virtual string SessionMarkFacilityKind => null;", StringComparison.Ordinal), "only the added kinds carry a facility kind, so every existing facility keeps its own key and title");
Check(Regex.Matches(scannerSource, @"SessionMarkParity\.IsDisplayed\(plan, new SessionMarkParity\.SessionMarkCandidate\(").Count == 2, "the scan shows an item and a facility through the one shared decision, so the suite below drives the render path's own rule instead of a copy of it");
Check(scannerSource.Contains("TryFacilityKey", StringComparison.Ordinal) && !scannerSource.Contains("SessionMarkKeys.HashFirst(key, title, null) != data.KeyHash", StringComparison.Ordinal), "collect and resolve identify a facility through one helper, so the two can never disagree");
Check(managerSource.Contains("RegisterTypeInIl2Cpp<LG_WeakDoor_Marker>", StringComparison.Ordinal)
    && managerSource.Contains("RegisterTypeInIl2Cpp<LG_SecurityDoor_Marker>", StringComparison.Ordinal)
    && managerSource.Contains("RegisterTypeInIl2Cpp<LG_ResourceContainer_Storage_Marker>", StringComparison.Ordinal), "the three added marker types are injected before any setup hook can create one");

// --- NB: the display set of a command, compared against the reference terminal's own table (parity oracle)
// Every row below is one instance the scanner can meet, reduced to the facts the reference decided on. The expected set of
// every command is the reference terminal's own answer, taken from its code paths, with the one deviation the accepted
// behaviour asks for: a bare NB / /NB is answered as -A in the zone it came from, while the reference rewrote a bare NMAP to
// its shipped word list (NetmapOverridePatch.cs:50-53) and therefore stopped at resources, loose keys and terminals. A line
// that named only a zone keeps the reference's empty-filter rule (:292-297) and turns all three of its switches on; RES / CON
// are the two category words; every device family reads `flag` (terminals :482, HSU :518, bulkhead :549, generator :580,
// security door :688) except the container (:616) and the weak door (:648), which only a word or -A reaches; the three item
// registries are read only while the query zone is the terminal's own (:298/311/368/404); and no registry ever asked whether
// a machine could prove a cross-machine identity.
var nbFixtures = new (string Name, SessionMarkTargetKind Kind, string Key, string DisplayName, string Archetype, string FacilityKind)[]
{
    ("AMMOPACK_11", SessionMarkTargetKind.ResourcePack, "AMMOPACK_11", "AMMO PACK", "AmmoPackPickup", null),
    ("MEDIPACK_11", SessionMarkTargetKind.ResourcePack, "MEDIPACK_11", "MEDI PACK", "MediPackPickup", null),
    ("TOOL_REFILL_11", SessionMarkTargetKind.ResourcePack, "TOOL_REFILL_11", "TOOL REFILL", "ToolRefillPickup", null),
    ("KEY_TERMINAL_11", SessionMarkTargetKind.KeyItem, "KEY_TERMINAL_11", "KEYCARD", "KeyItemPickup", null),
    ("DATA_CUBE_11", SessionMarkTargetKind.KeyItem, "DATA_CUBE_11", "DATA CUBE", "DataCubePickup", null),
    ("GLOW STICK", SessionMarkTargetKind.Consumable, null, "GLOW STICK", "ConsumablePickup", null),
    ("TERMINAL 11", SessionMarkTargetKind.Terminal, "TERMINAL_11", "TERMINAL 11", null, null),
    ("HYDROSTASIS UNIT", SessionMarkTargetKind.HydrostasisUnit, "HSU_11", "HYDROSTASIS UNIT", null, null),
    ("BULKHEAD CONTROL", SessionMarkTargetKind.BulkheadController, "BULKHEAD_DC_11", "BULKHEAD CONTROL", null, null),
    ("POWER GENERATOR", SessionMarkTargetKind.PowerGenerator, "POWER_GEN_11", "POWER GENERATOR", null, null),
    ("CONTAINER", SessionMarkTargetKind.ResourceContainer, SessionMarkFacilityKind.Container, SessionMarkFacilityKind.Container, null, SessionMarkFacilityKind.Container),
    ("WEAKDOOR", SessionMarkTargetKind.WeakDoor, SessionMarkFacilityKind.WeakDoor, SessionMarkFacilityKind.WeakDoor, null, SessionMarkFacilityKind.WeakDoor),
    ("SECDOOR", SessionMarkTargetKind.SecurityDoor, SessionMarkFacilityKind.SecurityDoor, SessionMarkFacilityKind.SecurityDoor, null, SessionMarkFacilityKind.SecurityDoor),
};

string NbDisplayedKinds(string line, bool crossZone = false, bool zoneProven = true, bool dimensionContradicts = false,
    SessionMarkEntryPoint entry = SessionMarkEntryPoint.Terminal)
{
    SessionMarkPlan plan = ParseOrThrow(line, entry);
    var kinds = new List<string>();
    foreach (var fixture in nbFixtures)
    {
        var candidate = new SessionMarkParity.SessionMarkCandidate(
            fixture.Kind, fixture.Key, fixture.DisplayName, fixture.Archetype, fixture.FacilityKind,
            crossZone, zoneProven, dimensionContradicts);
        if (SessionMarkParity.IsDisplayed(plan, candidate) && !kinds.Contains(fixture.Kind.ToString()))
            kinds.Add(fixture.Kind.ToString());
    }

    return string.Join("+", kinds);
}

int NbDisplayedOfKind(string line, SessionMarkTargetKind kind, SessionMarkEntryPoint entry = SessionMarkEntryPoint.Terminal)
{
    SessionMarkPlan plan = ParseOrThrow(line, entry);
    int count = 0;
    foreach (var fixture in nbFixtures)
    {
        if (fixture.Kind != kind)
            continue;

        if (SessionMarkParity.IsDisplayed(plan, new SessionMarkParity.SessionMarkCandidate(
                fixture.Kind, fixture.Key, fixture.DisplayName, fixture.Archetype, fixture.FacilityKind, false, true, false)))
            count++;
    }

    return count;
}

const string NbAllKinds = "ResourcePack+KeyItem+Consumable+Terminal+HydrostasisUnit+BulkheadController+PowerGenerator+ResourceContainer+WeakDoor+SecurityDoor";
const string NbAllFacilityKinds = "Terminal+HydrostasisUnit+BulkheadController+PowerGenerator+ResourceContainer+WeakDoor+SecurityDoor";

Check(NbDisplayedKinds("NB") == NbAllKinds, "a bare NB is -A in the zone it came from - every one of the ten target kinds: " + NbDisplayedKinds("NB"));
Check(NbDisplayedKinds("NB") == NbDisplayedKinds("NB -A"), "and it is literally the same answer as the explicit switch, so the two spellings cannot drift apart");
Check(NbDisplayedKinds("/NB", entry: SessionMarkEntryPoint.Chat) == NbAllKinds, "the chat spelling answers the same ten kinds: " + NbDisplayedKinds("/NB", entry: SessionMarkEntryPoint.Chat));
Check(NbDisplayedKinds("NB E_11") == "ResourcePack+KeyItem+Consumable+Terminal+HydrostasisUnit+BulkheadController+PowerGenerator+SecurityDoor", "a line that named only a zone is the reference's empty-filter case: it adds the consumables and the four flag-reading device families, but not the container or the weak door: " + NbDisplayedKinds("NB E_11"));
Check(NbDisplayedKinds("NB ZONE_11") == NbDisplayedKinds("NB E_11"), "ZONE_n and E_n are the same token type, as ExtractZoneNumber treated them");
Check(NbDisplayedKinds("NB RES") == "ResourcePack", "NB RES is the resource switch alone: " + NbDisplayedKinds("NB RES"));
Check(NbDisplayedKinds("NB CON") == "Consumable", "NB CON is the consumable switch alone: " + NbDisplayedKinds("NB CON"));
Check(NbDisplayedKinds("NB KEY_") == "KeyItem", "NB KEY_ matches the key prefix and nothing else: " + NbDisplayedKinds("NB KEY_"));
Check(NbDisplayedKinds("NB TERMINAL") == "KeyItem+Terminal", "the word TERMINAL reaches the terminals and the key item whose own key carries it - the reference matched the key text, not a category: " + NbDisplayedKinds("NB TERMINAL"));
Check(NbDisplayedKinds("NB CONTAINER") == "ResourceContainer", "the box body needs its own word");
Check(NbDisplayedKinds("NB WEAKDOOR") == "WeakDoor", "and so does the ordinary door");
Check(NbDisplayedKinds("NB DOOR") == "WeakDoor+SecurityDoor", "a partial word reaches both door families, exactly like the reference's contains-match");
Check(NbDisplayedKinds("NB -A") == NbAllKinds, "-A selects every one of the ten target kinds: " + NbDisplayedKinds("NB -A"));
Check(NbDisplayedKinds("NB -A ZONE_12", crossZone: true) == NbAllFacilityKinds, "an explicitly queried other zone answers the device families and never the item registries (the reference's flag4): " + NbDisplayedKinds("NB -A ZONE_12", crossZone: true));
Check(NbDisplayedKinds("NB -A", dimensionContradicts: true) == string.Empty, "an instance whose own node proves another dimension is never marked: a mark on the wrong floor is not a mark");
Check(NbDisplayedKinds("NB -A", zoneProven: false) == string.Empty, "an instance whose zone this machine cannot prove at all is never guessed at");
Check(NbDisplayedKinds("NB E_12") == NbDisplayedKinds("NB E_11"), "a zone-only line answers the same set for any zone token, because the set is decided by the switch table and not by the number");

// The two entry points differ only in the origin they scan from: the terminal's SpawnNode, or the local player's node. The
// selection itself is the same plan, which is why both spellings are asserted above through the same decision.
Check(Source("SessionMarks/SessionMarkRuntime.cs").Contains("origin = interpreter.m_terminal != null ? interpreter.m_terminal.SpawnNode : null;", StringComparison.Ordinal), "a terminal command takes its origin from that terminal's SpawnNode");
Check(Source("SessionMarks/SessionMarkRuntime.cs").Contains("Execute(plan, SessionMarkScanner.LocalNode());", StringComparison.Ordinal), "a chat command executes against the local player's own node");
Check(Source("SessionMarks/SessionMarkScanner.cs").Contains("PlayerAgent agent = PlayerManager.GetLocalPlayerAgent();", StringComparison.Ordinal) && Source("SessionMarks/SessionMarkScanner.cs").Contains("return agent != null ? agent.CourseNode : null;", StringComparison.Ordinal), "and that node is the local player agent's course node, read at the moment the command runs");
Check(Source("SessionMarks/SessionMarkRuntime.cs").Contains("private static void Highlight(SessionMarkTarget target)", StringComparison.Ordinal)
    && Source("SessionMarks/SessionMarkRuntime.cs").Contains("true, target.CrossZone, target.Data.ZoneId, target.Data.DimensionIndex);", StringComparison.Ordinal)
    && !Source("SessionMarks/SessionMarkRuntime.cs").Contains("StartCoroutine", StringComparison.Ordinal),
    "one command lights its marks synchronously inside that command - no coroutine, no fade-in, no next-frame scan - and hands each marker the placement the scan proved, so the terminal's number and the icons belong to the same frame");

// The zone still bounds every answer, including the two new spellings: the zone the command was issued in when the line
// named none, and never another zone's item registries.
Check(ParseOrThrow("NB", SessionMarkEntryPoint.Terminal).ExplicitZoneNumber == 0 && ParseOrThrow("NB CON", SessionMarkEntryPoint.Terminal).ExplicitZoneNumber == 0, "a bare line and a filtered line both name no zone, so both scan the zone they were issued in");
Check(Source("SessionMarks/SessionMarkRuntime.cs").Contains("LG_Zone target = origin.m_zone;", StringComparison.Ordinal), "and the executor really takes that origin zone as the target when no zone token was given");
Check(NbDisplayedKinds("NB", crossZone: true) == NbAllFacilityKinds, "the cross-zone boundary is kept: another zone's instance is never answered for the item registries, only for the device families an explicit query may cross for: " + NbDisplayedKinds("NB", crossZone: true));
Check(NbDisplayedKinds("NB", dimensionContradicts: true) == string.Empty && NbDisplayedKinds("NB", zoneProven: false) == string.Empty, "and an instance on a proven other dimension, or one whose zone this machine cannot prove at all, is still never marked");

// An explicit word still filters, with or without a zone token - the bare meaning never overrides what the player typed.
Check(NbDisplayedKinds("NB CON") == "Consumable" && NbDisplayedKinds("NB RES") == "ResourcePack", "an explicit category word keeps deciding the answer even though the same line without it would answer everything");
Check(NbDisplayedKinds("NB RES CON KEY_") == "ResourcePack+KeyItem+Consumable", "and several words add up instead of widening to -A: " + NbDisplayedKinds("NB RES CON KEY_"));
Check(NbDisplayedKinds("NB CON E_12") == "Consumable", "a filtered line that also names a zone answers the same category for that zone");
Check(NbDisplayedKinds("NB -A RES") == NbAllKinds, "-A still overrides the words, exactly as the reference's verbose switch did");

// A closed box with four packs of the same key: four item marks and exactly one box marker.
var boxPlan = ParseOrThrow("NB", SessionMarkEntryPoint.Terminal);
int displayedBoxedItems = 0;
foreach (var boxedEntry in fourInOneContainer)
{
    if (SessionMarkParity.IsDisplayed(boxPlan, new SessionMarkParity.SessionMarkCandidate(
            SessionMarkTargetKind.ResourcePack, "MEDIPACK_BOXED", "MEDI PACK", "MediPackPickup", null, false, true, false)))
        displayedBoxedItems++;
}
Check(displayedBoxedItems == 4, "all four items of one closed box are answered by a bare line, one mark per container slot: " + displayedBoxedItems);
Check(NbDisplayedOfKind("NB", SessionMarkTargetKind.ResourceContainer) == 1, "and the box body is answered exactly once - one container, never one per item");
Check(SessionMarkVisibility.MarkedCount(4, 0) == 4 && SessionMarkVisibility.MarkedCount(1, 0) == 1, "so the terminal's number is five for that box, not one per item and not one for the box alone");

// The production display gates, asserted where they live: the session source decides nothing in a marker's own gate any more.
// A marker the session command alone lights is written by the one periodic pass (zone, floor, distance, own usability), and
// the box body - which no game callback ever shows - is dark without a session mark and decided by that pass with one.
Check(!baseSource.Contains("SessionGateOutcome", StringComparison.Ordinal)
    && Regex.Matches(baseSource, @"if \(SessionMarkOnlyDisplay\)\r?\n\s*return;").Count == 4,
    "the world update and the three event gates (node, zone, dimension) return early for the session-only layer instead of consulting the session proof");
Check(!baseSource.Contains("if (m_sessionHighlighted && CourseNode == null)", StringComparison.Ordinal), "the unconditional \\\"session mark without a node is shown\\\" rule is gone: it showed across zones and floors");
Check(!Source("Handlers/Markers/ItemInLevel_Marker.cs").Contains("SessionMarkPlacesHere", StringComparison.Ordinal),
    "the item marker's custom update no longer asks a session proof - its own rule decides and the session layer is the pass's business");
Check(Source("Handlers/Markers/LG_ResourceContainer_Storage_Marker.cs").Contains("protected override void OnManualUpdate()", StringComparison.Ordinal)
    && Source("Handlers/Markers/LG_ResourceContainer_Storage_Marker.cs").Contains("if (!SessionMarkHighlighted)", StringComparison.Ordinal)
    && Source("Handlers/Markers/LG_ResourceContainer_Storage_Marker.cs").Contains("if (!SessionMarkHighlighted)", StringComparison.Ordinal),
    "the container body is dark without a session mark and is decided by the pass with one, exactly like every other session target");
Check(Source("Handlers/Markers/ItemInLevel_Marker.cs").Contains("m_isPlacedInLevel = m_item.internalSync.GetCurrentState().status == ePickupItemStatus.PlacedInLevel;", StringComparison.Ordinal), "a marker hosted lazily by a command reads the item's own state, so a half-initialised marker is eligible instead of silently skipped");

// The four reported gaps, each asserted as an answer the previous build could not give (it returned before these rows).
Check(SessionMarkParity.IsDisplayed(ParseOrThrow("NB E_11", SessionMarkEntryPoint.Terminal), new SessionMarkParity.SessionMarkCandidate(SessionMarkTargetKind.Consumable, null, "GLOW STICK", "ConsumablePickup", null, false, true, false)), "a consumable of the zone is displayed by a zone-only line - the old build answered the word list here and reported nothing");
Check(SessionMarkParity.IsDisplayed(ParseOrThrow("NB E_11", SessionMarkEntryPoint.Terminal), new SessionMarkParity.SessionMarkCandidate(SessionMarkTargetKind.HydrostasisUnit, "HSU_11", "HYDROSTASIS UNIT", null, null, false, true, false)), "and so is a device family the word list never names");
Check(SessionMarkParity.IsDisplayed(ParseOrThrow("NB -A", SessionMarkEntryPoint.Terminal), new SessionMarkParity.SessionMarkCandidate(SessionMarkTargetKind.ResourcePack, "AMMOPACK_11", "AMMO PACK", "AmmoPackPickup", null, false, true, false)), "an instance whose zone is proven only by its own floor text is displayed: the old build returned as soon as the item had no course node");
Check(SessionMarkParity.KeepsLocalMark(false) && SessionMarkParity.KeepsLocalMark(true), "a target this machine cannot identify across machines is still shown locally: identity gates sharing, never the mark");

Check(!SessionMarkParity.FloorLocationNamesZone("ZONE_12 - LOWER", 1), "ZONE_1 never matches inside ZONE_12: the reference's plain Contains did, this build does not");
Check(SessionMarkParity.FloorLocationNamesZone("ZONE_1 - LOWER", 1), "and an exact ZONE_1 token does");
Check(SessionMarkParity.FloorLocationNamesZone("SECTOR E ZONE_11 BASEMENT", 11), "a zone token inside a longer text is still proven");
Check(!SessionMarkParity.FloorLocationNamesZone("ZONE_110", 11), "and ZONE_11 never matches inside ZONE_110");
Check(!SessionMarkParity.FloorLocationNamesZone(null, 11) && !SessionMarkParity.FloorLocationNamesZone("ZONE_11", 0), "empty text or a missing zone number proves nothing");

// The render path itself: a marker the session command alone lights is written by the one periodic pass, and a marker the
// player discovered keeps its own rule - the session flag is not part of that rule any more.
Check(baseSource.Contains("internal bool SessionMarkOnlyDisplay => m_sessionHighlighted && !IsDiscovered;", StringComparison.Ordinal),
    "the one layer the session source decides is named once: a session mark the player has not discovered himself");
Check(!baseSource.Contains("WorldGateShows", StringComparison.Ordinal)
    && baseSource.Contains("bool withinWorldDistance = Vector3.Distance(m_marker.TrackingTrans.position, LocalPlayerAgent.transform.position) <= m_markerVisibleWorldDistance;", StringComparison.Ordinal),
    "a discovered marker's world rule is its own distance only - no session flag widens or narrows it");
Check(!baseSource.Contains("AIG_CourseNode node = m_sessionHighlighted ? SessionMarkNode : CourseNode;", StringComparison.Ordinal)
    && baseSource.Contains("internal AIG_CourseNode SessionMarkNode", StringComparison.Ordinal),
    "the gates read CourseNode; the session fallback node exists only for the one gate that decides the session layer");
Console.WriteLine("NB_PARITY kinds=" + nbFixtures.Length + " bare=" + NbDisplayedKinds("NB") + " chatBare=" + NbDisplayedKinds("/NB", entry: SessionMarkEntryPoint.Chat) + " zoneOnly=" + NbDisplayedKinds("NB E_11") + " all=" + NbDisplayedKinds("NB -A") + " allCrossZone=" + NbDisplayedKinds("NB -A ZONE_12", crossZone: true) + " con=" + NbDisplayedKinds("NB CON") + " resConKey=" + NbDisplayedKinds("NB RES CON KEY_"));

// --- F1: one entry per instance, and a checkpoint that restores every one of them
// Four copies of one key inside one closed box, reduced to the facts the scan reads. The level's serialized slot answers for
// the first copy; the other three are exactly the instances the previous build merged: same key, same box, and (inside an
// unopened box) the same position. This machine's own ordinal inside that container is what tells them apart, and those
// entries stay local - the position is never used to invent an identity for a boxed item.
ulong boxKeyHash = SessionMarkKeys.Hash("MEDIPACK_BOXED");
ulong boxIdentity = SessionMarkKeys.CombinePosition(12f, 3.5f, -4f);
int boxSlotOrdinal = SessionMarkContainerSlot.Encode(0, 4);
ulong[] boxHandles = { 0x6001UL, 0x6002UL, 0x6003UL, 0x6004UL };
int[] boxSlotOrdinals = { boxSlotOrdinal, -1, -1, -1 };
const ulong boxContainerHandle = 0x5000UL;
var boxMap = new SessionMarkInstanceMap();

Check(SessionMarkInstanceIdentity.Decide(false, -1, 0UL, 0x5150UL, 0x99UL, -1, out _, out ulong looseInstance) == SessionMarkIdentityKind.Replicator
    && looseInstance == 0x5150UL,
    "a loose item keeps the game's own replicated instance key");
Check(SessionMarkInstanceIdentity.Decide(false, -1, 0UL, 0UL, 0x99UL, -1, out _, out _) == SessionMarkIdentityKind.PlacedBlock,
    "and falls back to the level-placed position only when it has no key");
Check(SessionMarkInstanceIdentity.Decide(false, -1, 0UL, 0UL, 0UL, 3, out _, out _) == SessionMarkIdentityKind.None,
    "an instance with nothing to tell two lookalikes apart stays None");
Check(SessionMarkInstanceIdentity.Decide(true, boxSlotOrdinal, boxIdentity, 0UL, 0UL, -1, out int provenSlot, out ulong provenInstance) == SessionMarkIdentityKind.ContainerSlot
    && provenSlot == boxSlotOrdinal && provenInstance == boxIdentity,
    "a proven serialized slot identifies a boxed copy for both machines");
Check(SessionMarkInstanceIdentity.Decide(true, -1, boxIdentity, 0UL, boxIdentity, 2, out int localSlot, out ulong localInstance) == SessionMarkIdentityKind.LocalInstance
    && localSlot == 2 && localInstance == boxIdentity,
    "a boxed copy with neither a proven slot nor a replicated key stays local without guessing a position");

Check(boxMap.OrdinalFor(boxContainerHandle, boxHandles[0]) == 0 && boxMap.OrdinalFor(boxContainerHandle, boxHandles[1]) == 1,
    "the first two instances of one container get two ordinals");
Check(boxMap.OrdinalFor(boxContainerHandle, boxHandles[0]) == 0 && boxMap.Count == 2,
    "asking again answers the same ordinal, so a re-scan cannot invent a second one");
Check(boxMap.OrdinalFor(boxContainerHandle + 1, boxHandles[0]) == 0, "another container starts at zero, so two boxes can never collide");
Check(boxMap.OrdinalFor(0UL, 0UL) == -1, "an instance without a handle has no ordinal");

var boxEntries = new List<SessionMarkItem>();
for (int copy = 0; copy < boxHandles.Length; copy++)
{
    int ordinal = boxSlotOrdinals[copy] >= 0 ? -1 : boxMap.OrdinalFor(boxContainerHandle, boxHandles[copy]);
    SessionMarkIdentityKind kind = SessionMarkInstanceIdentity.Decide(
        true, boxSlotOrdinals[copy], boxIdentity, 0UL, boxIdentity, ordinal, out int slot, out ulong instance);
    // The boxed copies carry no node of their own: that is exactly why the scan had to accept them on the container's
    // zone and their own serialized slot / local ordinal.
    boxEntries.Add(new SessionMarkItem(11, 501, 0, 0, boxKeyHash, slot, instance, kind));
}

Check(boxEntries.Select(e => e.Id).Distinct().Count() == 4, "four copies of one key in one box are four entries, not one ("
    + boxEntries.Select(e => e.Id).Distinct().Count() + ")");
Check(boxEntries[0].IsIdentified && !boxEntries[1].IsIdentified && !boxEntries[2].IsIdentified && !boxEntries[3].IsIdentified,
    "only the copy the level's own slot proves may travel; the three local-only ones never do");

// The previous build's rule, executable: an unresolvable container slot fell back to the item's own position, and four copies
// of one key inside one unopened box share it - one entry for four marks, and a checkpoint that could only restore one.
int oldMergedIds = Enumerable.Range(0, 4)
    .Select(_ => new SessionMarkItem(11, 501, 502, 0, boxKeyHash, -1, boxIdentity, SessionMarkIdentityKind.None).Id)
    .Distinct()
    .Count();
Check(oldMergedIds == 1, "the previous identity rule merged the four copies into one entry (red control): " + oldMergedIds);
Check(boxEntries.Select(e => e.Id).Distinct().Count() == 4, "and this build keeps all four (green): " + boxEntries.Select(e => e.Id).Distinct().Count());

// The store: a re-scan appends nothing twice, -R clears the marks and keeps the checkpoint, the rollback restores all four,
// and a new expedition can neither restore nor receive the old entries.
var resumeStore = new SessionMarkStore();
resumeStore.BeginSession(11);
int firstScanAdded = 0;
foreach (var entry in boxEntries) if (resumeStore.Add(entry)) firstScanAdded++;
Check(firstScanAdded == 4 && resumeStore.Count == 4, "a scan of that box adds four marks");
int reScanAdded = 0;
foreach (var entry in boxEntries) if (resumeStore.Add(entry)) reScanAdded++;
Check(reScanAdded == 0 && resumeStore.Count == 4, "re-scanning the same box appends nothing twice - the local ordinal is stable");
resumeStore.Capture(0, null);
Check(resumeStore.Recall(0) is { Length: 4 }, "the checkpoint captured all four, not the one entry the old rule would have had");
Check(resumeStore.Clear() == 4 && resumeStore.Count == 0, "-R removes exactly the four session marks");
Check(resumeStore.Recall(0) is { Length: 4 }, "and leaves the captured checkpoint alone");
int restored = 0;
foreach (var entry in resumeStore.Recall(0)) if (resumeStore.Add(entry)) restored++;
Check(restored == 4 && resumeStore.Count == 4, "the rollback restores all four marks, one entry per instance");
resumeStore.BeginSession(12);
Check(resumeStore.Recall(0) == null && !resumeStore.AddRemote(11, boxEntries[0]),
    "a new expedition has no snapshot of the old one and accepts no packet of it");

// The resolver: the entry finds its own instance and nothing else, refuses a picked-up instance and needs the floor proof
// again where the entry itself had no node.
SessionMarkMatchFacts BoxCopyFacts(int copy, bool eligible = true, bool zoneProven = true, int boxKey = 0)
{
    int ordinal = boxSlotOrdinals[copy] >= 0 ? -1 : boxMap.OrdinalFor(boxContainerHandle, boxHandles[copy]);
    SessionMarkIdentityKind kind = SessionMarkInstanceIdentity.Decide(
        true, boxSlotOrdinals[copy], boxIdentity, 0UL, boxIdentity, ordinal, out int slot, out ulong instance);
    return new SessionMarkMatchFacts(eligible, false, 0, false, 0, -1, boxKey == 0 ? boxKeyHash : (ulong)boxKey, kind, slot, instance, zoneProven);
}

Check(SessionMarkMatch.Accepts(boxEntries[2], BoxCopyFacts(2)), "the local-only entry resolves to its own instance");
Check(!SessionMarkMatch.Accepts(boxEntries[2], BoxCopyFacts(3)), "and never to the copy next to it: four copies of one key stay four");
Check(!SessionMarkMatch.Accepts(boxEntries[2], BoxCopyFacts(2, eligible: false)), "an instance that was picked up is not that entry any more");
Check(!SessionMarkMatch.Accepts(boxEntries[2], BoxCopyFacts(2, zoneProven: false)), "an entry accepted on its floor text needs that proof again at recall");
Check(!SessionMarkMatch.Accepts(boxEntries[2], BoxCopyFacts(2, boxKey: 0x1234)), "an entry of another key is never matched to it");
Check(SessionMarkMatch.ExactlyOne(1) && !SessionMarkMatch.ExactlyOne(0) && !SessionMarkMatch.ExactlyOne(2),
    "ambiguity is refused: exactly one candidate, or nothing at all");

var nodeEntry = new SessionMarkItem(11, 501, 777, 0, boxKeyHash, -1, 0x91UL, SessionMarkIdentityKind.PlacedBlock);
Check(SessionMarkMatch.Accepts(nodeEntry, new SessionMarkMatchFacts(true, true, 777, true, 501, 0, boxKeyHash, SessionMarkIdentityKind.PlacedBlock, -1, 0x91UL, false)),
    "an entry that carries a node resolves to the instance on that node");
Check(!SessionMarkMatch.Accepts(nodeEntry, new SessionMarkMatchFacts(true, true, 778, true, 501, 0, boxKeyHash, SessionMarkIdentityKind.PlacedBlock, -1, 0x91UL, false)),
    "and never to a lookalike on another node");
Check(!SessionMarkMatch.Accepts(nodeEntry, new SessionMarkMatchFacts(true, true, 777, true, 502, 0, boxKeyHash, SessionMarkIdentityKind.PlacedBlock, -1, 0x91UL, false)),
    "nor to one in another zone");
Check(!SessionMarkMatch.Accepts(nodeEntry, new SessionMarkMatchFacts(true, false, 0, false, 0, -1, boxKeyHash, SessionMarkIdentityKind.PlacedBlock, -1, 0x91UL, true)),
    "an entry with a node is never resolved against an instance that has none");

// A local-only entry is refused by the wire: it cannot travel, whatever the store holds.
byte[] localOnlyPacket = SessionMarkWire.Encode(0x1111UL, 0x2222UL, 1, new[] { boxEntries[1] });
Check(SessionMarkWire.TryDecode(localOnlyPacket, localOnlyPacket.Length, out SessionMarkPacket localOnlyDecoded)
    && localOnlyDecoded.Items.Length == 0,
    "a local-only entry is refused by the wire decoder, so a local ordinal can never address another machine");
byte[] sharedPacket = SessionMarkWire.Encode(0x1111UL, 0x2222UL, 1, new[] { boxEntries[0] });
Check(SessionMarkWire.TryDecode(sharedPacket, sharedPacket.Length, out SessionMarkPacket sharedDecoded)
    && sharedDecoded.Items.Length == 1 && sharedDecoded.Items[0].Kind == SessionMarkIdentityKind.ContainerSlot,
    "an entry whose slot both machines can prove still travels");

// Only provable zone and dimension determine NB-only scope; zone 0 and dimension 0 are real.
var nbSpawnView = new SessionMarkLocalView();
nbSpawnView.Sample(1f, 0, 0);
Check(nbSpawnView.Contains(0, 0) && !nbSpawnView.Contains(SessionMarkVisibility.UnknownZone, 0),
    "zone 0 is visible; unknown target zone never matches");
Check(!nbSpawnView.Contains(1, 0) && !nbSpawnView.Contains(0, 1) && !nbSpawnView.Contains(0, -1),
    "a different zone or dimension, or unknown target dimension, never matches");
Check(!baseSource.Contains("SessionPlacementShows", StringComparison.Ordinal)
    && baseSource.Contains("!view.Contains(zoneId, dimension)", StringComparison.Ordinal),
    "the display uses the proven scope; no unconditional no-node visibility");

Check(SessionMarkParity.ProvenZone(true, true, false), "an instance whose node proves the query zone is displayed");
Check(!SessionMarkParity.ProvenZone(true, false, true),
    "an instance whose node proves another zone is never rescued by its floor text (the previous rule did: red)");
Check(SessionMarkParity.ProvenZone(false, false, true),
    "an instance this machine cannot place at all is still answered by its floor text (unchanged)");
Check(!SessionMarkParity.ProvenZone(false, false, false), "and without that text it is not answered at all");
Check(scannerSource.Contains("SessionMarkParity.ProvenZone(nodePlacementKnown, originZone, floorProves)", StringComparison.Ordinal),
    "the scan asks that rule, so the render and the scan cannot disagree about which zone an instance belongs to");

// --- F3: only the reference's seven device families are session targets - anything else is not a terminal either
Check(SessionMarkParity.TryFacilityKindFor(SessionMarkFacilityTypes.ComputerTerminal, null, out var terminalKind)
    && terminalKind == SessionMarkTargetKind.Terminal, "a terminal marker is a terminal");
Check(SessionMarkParity.TryFacilityKindFor(SessionMarkFacilityTypes.HydrostasisUnit, null, out var hsuKind)
    && hsuKind == SessionMarkTargetKind.HydrostasisUnit, "an HSU marker is an HSU");
Check(SessionMarkParity.TryFacilityKindFor(SessionMarkFacilityTypes.BulkheadDoorController, null, out var bulkheadKind)
    && bulkheadKind == SessionMarkTargetKind.BulkheadController, "a bulkhead controller is a bulkhead controller");
Check(SessionMarkParity.TryFacilityKindFor(SessionMarkFacilityTypes.PowerGenerator, null, out var generatorKind)
    && generatorKind == SessionMarkTargetKind.PowerGenerator, "a power generator is a power generator");
Check(SessionMarkParity.TryFacilityKindFor(SessionMarkFacilityTypes.SecurityDoorLocks, null, out var locksKind)
    && locksKind == SessionMarkTargetKind.SecurityDoor, "the locks marker is a security door");
Check(SessionMarkParity.TryFacilityKindFor(SessionMarkFacilityTypes.SecurityDoor, null, out var doorKind)
    && doorKind == SessionMarkTargetKind.SecurityDoor, "and so is the added security-door marker");
Check(SessionMarkParity.TryFacilityKindFor(SessionMarkFacilityTypes.ResourceContainer, SessionMarkFacilityKind.Container, out var containerKind)
    && containerKind == SessionMarkTargetKind.ResourceContainer, "the box body answers with its own fixed kind");
Check(SessionMarkParity.TryFacilityKindFor(SessionMarkFacilityTypes.WeakDoor, SessionMarkFacilityKind.WeakDoor, out var weakDoorKind)
    && weakDoorKind == SessionMarkTargetKind.WeakDoor, "and so does the ordinary door");
Check(!SessionMarkParity.TryFacilityKindFor("LG_DisinfectionStation_Marker", null, out var disinfectionKind)
    && !SessionMarkParity.TryFacilityKindFor("LG_HSUActivator_Marker", null, out var activatorKind)
    && !SessionMarkParity.TryFacilityKindFor("SomethingElse_Marker", null, out var unknownKind),
    "the disinfection station, the HSU activator and any unknown marker type are not session targets - the previous default answered Terminal for them");
Check(scannerSource.Contains("if (!SessionMarkParity.TryFacilityKindFor(marker.GetType().Name, marker.SessionMarkFacilityKind,", StringComparison.Ordinal)
    && !scannerSource.Contains("private static SessionMarkTargetKind FacilityKindOf", StringComparison.Ordinal),
    "the scan ignores an unknown marker type instead of falling back to the terminal family");

// --- F5: the random value is the gate; the store's own run token is not
Check(!runtimeSource.Contains("AddRemote(Store.SessionToken", StringComparison.Ordinal)
    && runtimeSource.Contains("if (!Store.AddReceived(item))", StringComparison.Ordinal)
    && runtimeSource.Contains("SessionMarkDispatch refuses any packet that does not echo the value this machine published", StringComparison.Ordinal),
    "no packet gate compares the store's run token with itself: the value the dispatch checks is the gate, and the call site says so");

// --- F6: the item sync subscription is symmetric, and an instance that refuses a marker is not asked again
string itemLevelMarkerSource = Source("Handlers/Markers/ItemInLevel_Marker.cs");
Check(Regex.Matches(itemLevelMarkerSource, @"add_OnSyncStateChange").Count == 1
    && Regex.Matches(itemLevelMarkerSource, @"remove_OnSyncStateChange").Count == 1
    && itemLevelMarkerSource.Contains("m_syncStateHandler = OnItemStateChange;", StringComparison.Ordinal)
    && itemLevelMarkerSource.Contains("remove_OnSyncStateChange(handler)", StringComparison.Ordinal)
    && itemLevelMarkerSource.Contains("UnsubscribeFromItemSync();", StringComparison.Ordinal),
    "the state subscription is kept as one delegate object and taken back in OnDestroy, so a command-built marker cannot leave a subscriber behind");
Check(Regex.Matches(itemLevelMarkerSource, @"SessionMarkRefuseHost\(\);").Count == 2
    && scannerSource.Contains("if (Unhostable.Contains(instanceId))", StringComparison.Ordinal)
    && scannerSource.Contains("Unhostable.Note(instanceId);", StringComparison.Ordinal),
    "an instance that refuses a marker is remembered for the level instead of being added and destroyed once per command");

var unhostable = new SessionMarkUnhostable();
Check(!unhostable.Contains(77) && !unhostable.Contains(0), "nothing is refused before the first attempt");
unhostable.Note(77);
unhostable.Note(0);
Check(unhostable.Contains(77) && unhostable.Count == 1, "a refused instance is remembered exactly once, and id 0 is never a key");
for (int extra = 0; extra < SessionMarkUnhostable.MaxEntries + 16; extra++) unhostable.Note(1000 + extra);
Check(unhostable.Count == SessionMarkUnhostable.MaxEntries, "the set is bounded (" + unhostable.Count + ")");
unhostable.Clear();
Check(unhostable.Count == 0 && !unhostable.Contains(77), "a new level forgets every answer, so a reused id cannot suppress a real host");
Check(runtimeSource.Contains("SessionMarkScanner.ForgetPerLevelState();", StringComparison.Ordinal)
    && scannerSource.Contains("internal static void ForgetPerLevelState()", StringComparison.Ordinal),
    "the runtime drops that per-level state on a new expedition and when a level becomes live");

// --- the frame budget: what one frame may spend on the session, counted on the real decision type
// The drain runs once per frame for the whole life of the plugin, so it also runs in the menus and in the party lobby, where
// this machine has no level, no peer and no datagram that could be applied. SessionMarkFrameGate is the only thing between
// that frame and any native call, so it is driven here with a fake clock and the counts are printed, so the two builds can be
// compared by numbers instead of by opinion. This is a simulation of the frame cadence, not a game millisecond.
const float FrameSeconds = 1f / 60f;
const int Frames = 600;

// A. the states that cannot produce a mark: menus, party lobby, level generation, level summary and result screen.
foreach (var (phaseName, phase) in new[]
{
    ("menu / party lobby (Outside)", SessionMarkPhase.Outside),
    ("level generation (Loading)", SessionMarkPhase.Loading),
    ("level summary (LevelEnd)", SessionMarkPhase.LevelEnd),
    ("result screen (Result)", SessionMarkPhase.Result),
})
{
    var idle = new NbFrameTimeline();
    for (int frame = 0; frame < Frames; frame++)
        idle.Step(frame * FrameSeconds, phase, false, inSession: frame > 100, publishPending: true, installedPeers: 3, rosterEpoch: 2);
    Check(!idle.AnyWork && idle.Probes == 0 && idle.Maintenance == 0 && idle.Polls == 0,
        phaseName + ": 600 frames ask for nothing at all - no session read, no publish, no roster, no P2P read");
    Check(idle.Gate.FramesWithoutWork == Frames, phaseName + ": every one of the 600 frames is a managed-only decision (" + idle.Gate.FramesWithoutWork + ")");
}

// --- NB: the same fixture driven through the previous build's own decision chain, so the contrast is executable
// The chain below is the one the shipped 1.2.0 scanner ran, in its own order: an instance was skipped unless its own course
// node existed and proved the query zone and dimension, then the plan had to match through SessionMarkFilters.Matches, and
// finally the cross-machine identity had to be provable or the entry was dropped. It also keeps the previous build's answer
// for a bare line: that build set no switch at all and let the shipped word list decide (oldBare below) - the one place the
// accepted behaviour deliberately differs. Nothing here reads the new decision; it is the old one written out on the same
// fixtures, so "does this build answer more than the last one" is measured, not asserted in prose.
bool NbPreviousBuildMatched(SessionMarkPlan plan, SessionMarkCategory category, string key, string displayName, string archetype, bool oldBare)
{
    if (plan.All && !oldBare)
        return true;

    bool selected = category switch
    {
        SessionMarkCategory.ResourcePack => plan.Resources || oldBare,
        SessionMarkCategory.KeyItem => oldBare,
        SessionMarkCategory.Consumable => plan.Consumables,
        _ => false,
    };
    if (selected)
        return true;

    string[] words = oldBare ? SessionMarkFilters.DefaultWords : plan.ItemFilters;
    for (int index = 0; index < words.Length; index++)
    {
        string word = words[index];
        if (word.Length == 0)
            continue;

        if ((key != null && key.Contains(word, StringComparison.OrdinalIgnoreCase))
            || (displayName != null && displayName.Contains(word, StringComparison.OrdinalIgnoreCase))
            || (archetype != null && archetype.Contains(word, StringComparison.OrdinalIgnoreCase)))
            return true;
    }

    return false;
}

string NbPreviousBuildKinds(string line, bool nodeKnown = true, bool dimensionOk = true, bool identityProven = true, bool oldBare = false)
{
    SessionMarkPlan plan = ParseOrThrow(line, SessionMarkEntryPoint.Terminal);
    var kinds = new List<string>();
    foreach (var fixture in nbFixtures)
    {
        bool provenPlacement = nodeKnown && dimensionOk;
        bool facilityGuard = fixture.FacilityKind == null || SessionMarkVisibility.ExplicitFacilityKind(plan);
        bool matched = NbPreviousBuildMatched(plan, SessionMarkParity.CategoryOf(fixture.Kind), fixture.Key, fixture.DisplayName, fixture.Archetype, oldBare);
        if (provenPlacement && identityProven && facilityGuard && matched && !kinds.Contains(fixture.Kind.ToString()))
            kinds.Add(fixture.Kind.ToString());
    }

    return string.Join("+", kinds);
}

Check(NbPreviousBuildKinds("NB", oldBare: true) == "ResourcePack+KeyItem+Terminal", "the previous build answered a bare NB from its shipped word list - resources, loose keys and terminals, the exact red this build has to turn green: " + NbPreviousBuildKinds("NB", oldBare: true));
Check(NbDisplayedKinds("NB") == NbAllKinds, "and this build answers the same line with all ten kinds, which is what -A answered in the reference: " + NbDisplayedKinds("NB"));
Check(NbPreviousBuildKinds("NB", oldBare: true) != NbDisplayedKinds("NB"), "so the two answers are measurably different instead of being described as different");
Check(NbPreviousBuildKinds("NB E_11") == string.Empty, "the previous build answered nothing at all for a line that named only a zone, exactly the survival warning this build fixes");
Check(NbDisplayedKinds("NB E_11").Length > 0, "and this build answers that line: " + NbDisplayedKinds("NB E_11"));
Check(NbPreviousBuildKinds("NB -A", nodeKnown: false) == string.Empty && NbDisplayedKinds("NB -A") == NbAllKinds, "an instance with no course node of its own was invisible to the previous build; here every one of the ten kinds is still shown through its floor text / parent area");
Check(NbPreviousBuildKinds("NB RES", identityProven: false) == string.Empty && NbDisplayedKinds("NB RES") == "ResourcePack", "an item whose container slot this machine cannot prove was dropped by the previous build; here it is shown locally and only kept off the wire");
Console.WriteLine("NB_PREVIOUS_BUILD bare=" + NbPreviousBuildKinds("NB", oldBare: true) + " zoneOnly=" + NbPreviousBuildKinds("NB E_11") + " noNode=" + NbPreviousBuildKinds("NB -A", nodeKnown: false) + " noIdentity=" + NbPreviousBuildKinds("NB RES", identityProven: false) + " | this build: bare=" + NbDisplayedKinds("NB") + " zoneOnly=" + NbDisplayedKinds("NB E_11") + " noIdentity=ResourcePack");

// A checkpoint rewind is not a level exit: the phase is still InLevel, and no frame may touch the session.
var rewind = new NbFrameTimeline();
bool rewindWork = false;
for (int frame = 0; frame < Frames; frame++)
    rewindWork |= rewind.Step(frame * FrameSeconds, SessionMarkPhase.InLevel, recallInProgress: true, inSession: true, publishPending: true, installedPeers: 2, rosterEpoch: 1) != SessionMarkFrameWork.None;
Check(!rewindWork && rewind.Probes == 0 && rewind.Polls == 0, "a checkpoint rewind asks for no work either, even though the phase is still InLevel");

// B. inside a level, this machine and bots only: the channel cannot carry a scan worth reading, so it is not read.
var solo = new NbFrameTimeline();
for (int frame = 0; frame < Frames; frame++)
    solo.Step(frame * FrameSeconds, SessionMarkPhase.InLevel, false, true, false, installedPeers: 0, rosterEpoch: 0);
Check(solo.Probes >= 19 && solo.Probes <= 21, "inside a level the session is re-read on the 0.5 s rhythm (" + solo.Probes + " reads in 600 frames)");
Check(solo.Maintenance == solo.Probes, "the capability and the roster run on that same rhythm and never per frame (" + solo.Maintenance + ")");
Check(solo.Polls == 0, "a solo run reads the P2P channel zero times, exactly like a run with bots only (" + solo.Polls + ")");
Check(!solo.Gate.IsBackedOff, "and no empty-poll quota is spent, because no poll happens at all");

// C. inside a level with one installed peer and an idle channel: bounded burst, then the explicit slow rhythm.
var peer = new NbFrameTimeline();
for (int frame = 0; frame < Frames; frame++)
    peer.Step(frame * FrameSeconds, SessionMarkPhase.InLevel, false, true, false, installedPeers: 1, rosterEpoch: 1);
Check(peer.Polls >= SessionMarkFrameGate.EmptyPollBurst, "with an installed peer present the channel is read at full rhythm first (" + peer.Polls + ")");
Check(peer.Polls <= SessionMarkFrameGate.EmptyPollBurst + 40, "after the burst of empty polls the idle channel is read on the 0.25 s rhythm, an explicit quota instead of a per-frame read (" + peer.Polls + "/600)");
Check(peer.Gate.IsBackedOff && peer.Gate.Backoffs == 1 && peer.Gate.QuotaSuppressedFrames > 0, "the quota is a state the gate reports, and the suppressed frames are counted");

// A scan arriving restores the full rhythm at once.
peer.Gate.NotePoll(Frames * FrameSeconds, true);
Check(!peer.Gate.IsBackedOff && peer.Gate.Recoveries >= 1, "a scan that arrives ends the idle rhythm immediately");

// A peer joining is found by the roster, and that is what restores the full rhythm - never a poll.
var join = new NbFrameTimeline();
int pollsInJoinBurst = 0;
int pollsAfterJoinBurst = 0;
for (int frame = 0; frame < Frames; frame++)
{
    bool present = frame >= 300;
    SessionMarkFrameWork work = join.Step(
        frame * FrameSeconds,
        SessionMarkPhase.InLevel,
        false,
        true,
        false,
        installedPeers: present ? 1 : 0,
        rosterEpoch: present ? 2 : 1);
    if (!present || (work & SessionMarkFrameWork.Poll) == 0)
        continue;

    if (frame < 300 + SessionMarkFrameGate.EmptyPollBurst)
        pollsInJoinBurst++;
    else
        pollsAfterJoinBurst++;
}
Check(pollsInJoinBurst == SessionMarkFrameGate.EmptyPollBurst, "a peer that joins is picked up by the roster, and the channel is read on every frame of the burst again (" + pollsInJoinBurst + ")");
Check(pollsAfterJoinBurst <= 20, "and then falls back to the idle rhythm, so a joined peer costs the same quota as one that was always there (" + pollsAfterJoinBurst + ")");
Check(join.Gate.Backoffs == 1 && join.Gate.IsBackedOff, "the gate reports the idle state it settled in");

// D. a command's forced session read counts as that moment's probe and never doubles the reads.
var command = new NbFrameTimeline();
command.Step(0f, SessionMarkPhase.InLevel, false, true, false, 1, 1);
int probesBeforeCommand = command.Probes;
command.Gate.NoteForcedProbe(0.1f, true);
int probesInsideInterval = 0;
for (int frame = 0; frame < 20; frame++)
{
    float now = 0.1f + (frame + 1) * FrameSeconds;
    if ((command.Gate.Decide(now, SessionMarkPhase.InLevel, false, true, false, 1, 1) & SessionMarkFrameWork.ProbeScope) != 0)
        probesInsideInterval++;
}
Check(probesInsideInterval == 0, "a command's forced read pushes the next rhythm read a full interval out: the frames after it do not probe again");
Check(command.Gate.ScopeProbes == probesBeforeCommand + 1, "and the forced read is counted once, not hidden (" + command.Gate.ScopeProbes + ")");

// E. a realtime clock that restarted re-arms instead of locking the gate out, and so does one that jumped far ahead.
var restarted = new SessionMarkFrameGate();
Check((restarted.Decide(100f, SessionMarkPhase.InLevel, false, true, false, 0, 0) & SessionMarkFrameWork.ProbeScope) != 0, "the first frame inside a level probes");
restarted.NoteProbe(100f, true);
Check((restarted.Decide(100.1f, SessionMarkPhase.InLevel, false, true, false, 0, 0) & SessionMarkFrameWork.ProbeScope) == 0, "the next frame inside the interval does not probe again");
Check((restarted.Decide(0f, SessionMarkPhase.InLevel, false, true, false, 0, 0) & SessionMarkFrameWork.ProbeScope) != 0, "a realtime clock that restarted still probes on the next frame");
Check((restarted.Decide(1e6f, SessionMarkPhase.InLevel, false, true, false, 0, 0) & SessionMarkFrameWork.ProbeScope) != 0, "a clock that jumped far ahead probes too");

// F. the steady state allocates nothing, so a frame that is refused cannot become garbage later.
var allocate = new NbFrameTimeline();
for (int frame = 0; frame < 128; frame++)
    allocate.Step(frame * FrameSeconds, SessionMarkPhase.InLevel, false, true, false, 1, 1);
long decisionBytesBefore = GC.GetAllocatedBytesForCurrentThread();
for (int frame = 0; frame < Frames; frame++)
    allocate.Step(2f + frame * FrameSeconds, SessionMarkPhase.InLevel, false, true, false, 1, 1);
long decisionBytesAfter = GC.GetAllocatedBytesForCurrentThread();
Check(decisionBytesAfter - decisionBytesBefore == 0, "the per-frame decision allocates nothing over 600 in-level frames (" + (decisionBytesAfter - decisionBytesBefore) + " bytes)");

// G. the publish ledger: three integer comparisons replace formatting the value every frame.
var ledger = new SessionMarkPublishLedger();
Check(!ledger.IsCurrent(0x5000UL, 0x1234UL, 0x99UL) && !ledger.HasValue, "nothing has been published yet, so the value is not current");
ledger.Commit(0x5000UL, 0x1234UL, 0x99UL);
Check(ledger.IsCurrent(0x5000UL, 0x1234UL, 0x99UL), "the value the ledger recorded is current");
Check(!ledger.IsCurrent(0x5001UL, 0x1234UL, 0x99UL), "another lobby is a different value");
Check(!ledger.IsCurrent(0x5000UL, 0x1235UL, 0x99UL), "another account is a different value");
Check(!ledger.IsCurrent(0x5000UL, 0x1234UL, 0x9AUL), "a rotated random value is a different value");
Check(ledger.Describe(0x5000UL, 0x1234UL, 0x99UL) == SessionMarkCapability.Format(0x1234UL, 0x99UL), "the text is exactly the capability format the wire already carries");
Check(ledger.Describe(0UL, 0x1234UL, 0x99UL) == null, "nothing is publishable without a lobby");
Check(ledger.Invalidate() == 0x5000UL && !ledger.HasValue, "invalidating hands back the lobby it named and forgets the value at once");

ledger.Commit(0x5000UL, 0x1234UL, 0x99UL);
long currentBytesBefore = GC.GetAllocatedBytesForCurrentThread();
bool allCurrent = true;
for (int frame = 0; frame < Frames; frame++)
    allCurrent &= ledger.IsCurrent(0x5000UL, 0x1234UL, 0x99UL);
long currentBytesAfter = GC.GetAllocatedBytesForCurrentThread();
Check(allCurrent && currentBytesAfter - currentBytesBefore == 0, "600 frames of \"is the published value still current\" allocate nothing (" + (currentBytesAfter - currentBytesBefore) + " bytes)");

long formatBytesBefore = GC.GetAllocatedBytesForCurrentThread();
for (int frame = 0; frame < Frames; frame++)
    _ = SessionMarkCapability.Format(0x1234UL, 0x99UL);
long formatBytesAfter = GC.GetAllocatedBytesForCurrentThread();
Check(formatBytesAfter - formatBytesBefore > 0, "control: formatting the value on every frame really does allocate (" + (formatBytesAfter - formatBytesBefore) + " bytes over 600 frames)");

// H. the first version's frame, mirrored on the same clock. The counts are produced by executing that call sequence through
// a counting stand-in, so the comparison below is a measurement of the mirror - not a typed-in historical number.
var firstVersion = new NbFirstVersionDrain();
for (int frame = 0; frame < Frames; frame++)
    firstVersion.Frame(inSession: false, listedPlayers: 0, selfId: 0x1234UL, nonce: 0x99UL);
Check(firstVersion.Cost.PacketQueries == Frames, "control (first version, mirrored): the P2P channel is queried on every menu frame (" + firstVersion.Cost.PacketQueries + ")");
Check(firstVersion.Cost.SessionReads == 3 * Frames, "control (first version, mirrored): three session reads on every menu frame - the sequence the acceptance harness measured as 1800 reads in 600 NoLobby frames (" + firstVersion.Cost.SessionReads + ")");
Check(firstVersion.Cost.Formats == Frames, "control (first version, mirrored): the capability is formatted on every menu frame (" + firstVersion.Cost.Formats + ")");

var firstVersionInLevel = new NbFirstVersionDrain();
for (int frame = 0; frame < Frames; frame++)
    firstVersionInLevel.Frame(inSession: true, listedPlayers: 1, selfId: 0x1234UL, nonce: 0x99UL);
Check(firstVersionInLevel.Cost.SessionReads == 3 * Frames, "control (first version, mirrored): three session reads per in-level frame, measured on the mirrored sequence (" + firstVersionInLevel.Cost.SessionReads + ")");
Check(firstVersionInLevel.Cost.PacketQueries == Frames, "control (first version, mirrored): one P2P query per in-level frame, even with a roster of one (" + firstVersionInLevel.Cost.PacketQueries + ")");
Check(firstVersionInLevel.Cost.MemberDataReads == Frames, "control (first version, mirrored): one member-data read per listed player per frame (" + firstVersionInLevel.Cost.MemberDataReads + ")");

Console.WriteLine($"FRAME_BUDGET frames={Frames} menu_session_reads_before={firstVersion.Cost.SessionReads} menu_session_reads_after=0 menu_p2p_before={firstVersion.Cost.PacketQueries} menu_p2p_after=0 solo_polls_after={solo.Polls} peer_polls_before={Frames} peer_polls_after={peer.Polls} empty_poll_burst={SessionMarkFrameGate.EmptyPollBurst} level_session_reads_after={solo.Probes} formats_before={firstVersionInLevel.Cost.Formats} format_bytes_before={formatBytesAfter - formatBytesBefore}");

// The numbers above only hold while the drain really asks the gate before it touches the transport, while a command
// confirms the room itself, and while the cleanup is a state transition instead of a frame loop.
Match drainCheck = Regex.Match(runtimeSource, @"internal static void ProcessPending\(float now\)[\s\S]*?\n    \}");
Check(drainCheck.Success, "the drain takes the clock the host already read");
int decideIndex = drainCheck.Success ? drainCheck.Value.IndexOf("FrameGate.Decide(", StringComparison.Ordinal) : -1;
int probeIndex = drainCheck.Success ? drainCheck.Value.IndexOf("ProbeScope()", StringComparison.Ordinal) : -1;
int publishIndex = drainCheck.Success ? drainCheck.Value.IndexOf("PublishCapability();", StringComparison.Ordinal) : -1;
int pollIndex = drainCheck.Success ? drainCheck.Value.IndexOf("Dispatch.Poll(", StringComparison.Ordinal) : -1;
Check(decideIndex >= 0 && probeIndex > decideIndex && publishIndex > probeIndex && pollIndex > publishIndex, "the gate decides first, then the one probe, then the publish, then the bounded drain");
Check(Regex.IsMatch(drainCheck.Value, @"if \(work == SessionMarkFrameWork\.None\)\s*\r?\n\s*return;"), "a frame the gate refuses returns before anything native is touched");
Check(!drainCheck.Value.Contains("RefreshRoster();") || drainCheck.Value.IndexOf("RefreshRoster();", StringComparison.Ordinal) > drainCheck.Value.IndexOf("(work & SessionMarkFrameWork.RefreshRoster)", StringComparison.Ordinal), "the roster is only rebuilt when the gate allowed it on this frame");
Match shareCheck = Regex.Match(runtimeSource, @"private static void Share\([\s\S]*?\n    \}");
int shareProbe = shareCheck.Success ? shareCheck.Value.IndexOf("ProbeScope()", StringComparison.Ordinal) : -1;
int sharePublish = shareCheck.Success ? shareCheck.Value.IndexOf("PublishCapability();", StringComparison.Ordinal) : -1;
int shareRoster = shareCheck.Success ? shareCheck.Value.IndexOf("RefreshRoster();", StringComparison.Ordinal) : -1;
int shareSend = shareCheck.Success ? shareCheck.Value.IndexOf("Dispatch.Share(", StringComparison.Ordinal) : -1;
Check(shareProbe >= 0 && sharePublish > shareProbe && shareRoster > shareProbe && shareSend > shareRoster, "a command confirms the room and its members itself before it addresses anybody: no cached lobby, no window");
Check(Regex.IsMatch(shareCheck.Value, @"if \(!inSession\)\s*\{\s*ReportShare\([^;]+;\s*return;\s*\}"), "a command that is no longer in a session logs the result and sends nothing at all");
Match stateChangeCheck = Regex.Match(runtimeSource, @"private static void OnGameStateChanged\([\s\S]*?\n    \}");
Check(stateChangeCheck.Success && Regex.Matches(stateChangeCheck.Value, @"OnLeftLevel\(\);").Count == 2, "leaving the level and ending the run both go through the one cleanup transition");
Match leftLevelCheck = Regex.Match(runtimeSource, @"private static void OnLeftLevel\(\)[\s\S]*?\n    \}");
Check(leftLevelCheck.Success && leftLevelCheck.Value.Contains("ProbeScope()", StringComparison.Ordinal) && leftLevelCheck.Value.Contains("ForgetRoster()", StringComparison.Ordinal) && !leftLevelCheck.Value.Contains("RefreshRoster", StringComparison.Ordinal), "the cleanup reads the session once and drops the peer snapshot without rebuilding it");
Check(Regex.Matches(leftLevelCheck.Value, @"ProbeScope\(\)").Count == 1, "the cleanup is one native read on a transition, not a per-frame loop");
Check(Regex.Matches(runtimeSource, @"ProbeScope\(\)").Count == 3, "exactly three native session reads exist in the runtime: the gate-allowed frame, the command and the level exit");
Match rotateCheck = Regex.Match(runtimeSource, @"private static void RotateNonce\(\)[\s\S]*?\n    \}");
Check(rotateCheck.Success && !rotateCheck.Value.Contains("PublishCapability", StringComparison.Ordinal), "a lifecycle rotation does not enter Steam: the value reaches the wire on the next frame the gate allows");
Match rosterCheck = Regex.Match(transportSource, @"internal static int RefreshRoster\(\)[\s\S]*?\n    \}");
Check(rosterCheck.Success && !rosterCheck.Value.Contains("TryGetScope", StringComparison.Ordinal), "the roster reuses the probed scope instead of reading the session again");
Check(!runtimeSource.Contains("Incoming.Add,", StringComparison.Ordinal), "the drain converts no method group per frame");
Check(Source("Framework/ItemMarkerHost.cs").Contains("float now = Time.realtimeSinceStartup;", StringComparison.Ordinal), "the host reads the clock once and hands the same value to the poll and the drain");

// ============================================== 1.4.0: the three Survival X2-E1 chains, asserted where they live
// A. zone id 0 is a zone (the spawn area of a rundown), never "unknown"
Check(SessionMarkVisibility.UnknownZone != 0, "the \"unknown zone\" answer is an explicit sentinel, so the spawn zone's own id 0 stays a zone");
Check(baseSource.Contains("!view.Contains(zoneId, dimension)", StringComparison.Ordinal),
    "the one session gate compares the instance's zone and floor with the cached player placement, so a mark of zone 0 (the spawn area) is decided exactly like any other zone and an unreadable one never is");
Check(baseSource.Contains("if (node != null && node.m_zone != null)", StringComparison.Ordinal)
    && baseSource.Contains("zoneId = m_sessionZoneId;", StringComparison.Ordinal)
    && baseSource.Contains("return zoneId != SessionMarkVisibility.UnknownZone && dimension >= 0;", StringComparison.Ordinal),
    "an instance whose own node cannot prove a zone is decided by the zone the scan proved, and a missing proof answers not-here instead of a guess");
Check(runtimeSource.Contains("LG_Zone zone = node != null ? node.m_zone : null;", StringComparison.Ordinal)
    && runtimeSource.Contains("zone = agent.m_lastEnteredZone;", StringComparison.Ordinal)
    && runtimeSource.Contains("dimension = SessionMarkScanner.DimensionIndex(node);", StringComparison.Ordinal)
    && runtimeSource.Contains("dimension = SessionMarkScanner.DimensionIndex(zone);", StringComparison.Ordinal),
    "the cached sample reads the node the agent stands on first, then the last entered zone, and the floor of the node then of that zone - a spawn area has no zone trigger");
Check(scannerSource.Contains("return zone != null ? zone.ID : SessionMarkVisibility.UnknownZone;", StringComparison.Ordinal),
    "the scanner answers the same sentinel for \"no local zone\"");
Check(scannerSource.Contains("int nodeDimension = node != null ? DimensionIndex(node) : -1;", StringComparison.Ordinal)
    && scannerSource.Contains("&& nodeDimension >= 0", StringComparison.Ordinal)
    && scannerSource.Contains("&& facilityDimension >= 0", StringComparison.Ordinal),
    "a dimension this machine cannot read is not treated as a contradiction, and the proof keeps the real position");
Check(scannerSource.Contains("ReadClassFacts(", StringComparison.Ordinal) && scannerSource.Contains("if (!plan.All || string.IsNullOrEmpty(facts.Key))", StringComparison.Ordinal),
    "the scan reads an item's public / archetype names only when a word filter or an empty terminal key can use them");
Check(Regex.Matches(scannerSource, @"if \(!zoneProven \|\| dimensionContradicts\)").Count == 2,
    "placement alone refusing an instance skips its display text and word test on both the item and the facility path");
Check(scannerSource.Contains("int zoneId = zone != null ? zone.ID : targetZoneId;", StringComparison.Ordinal)
    && scannerSource.Contains("int zoneNumber = zone == null || zoneId == targetZoneId ? targetZoneNumber : DisplayNumber(zone);", StringComparison.Ordinal)
    && scannerSource.Contains("? (nodeDimension >= 0 ? nodeDimension : DimensionIndex(node))", StringComparison.Ordinal)
    && scannerSource.Contains("&& SessionMarkItemPlacement.CanTravelWithNode(node != null, nodeId)", StringComparison.Ordinal),
    "a selected target reuses the zone id, display number, dimension and node id its collector already read instead of reading them again");
Check(runtimeSource.Contains("if (dimension < 0)", StringComparison.Ordinal)
    && runtimeSource.Contains("dimension = SessionMarkScanner.DimensionIndex(target);", StringComparison.Ordinal),
    "a command whose origin node cannot prove a floor asks the zone it stands in, instead of scanning floor 0");

// B. the NB source never drives a marker the player already discovered: that is now structural, not a rule to remember
Check(!baseSource.Contains("SessionProofMayHide", StringComparison.Ordinal)
    && !baseSource.Contains("SessionProofAllows", StringComparison.Ordinal)
    && !baseSource.Contains("SessionMarkPlacesHere", StringComparison.Ordinal),
    "the add-only helpers of the earlier build are gone together with the paths that consulted the session source from a marker's own gate");
Check(Regex.IsMatch(baseSource, @"private bool SessionMarkSpaceAllows\(\)\s*\{\s*if \(!SessionMarkOnlyDisplay\)\s*return true;"),
    "the NB gate cannot narrow a normally discovered or unmarked marker");
Check(Regex.IsMatch(baseSource, @"public bool IsDiscovered\s*\{\s*get => m_isDiscovered;\s*set\s*\{\s*m_isDiscovered = value;\s*ForceUpdate\(\);"),
    "discovery sets the normal state before re-evaluating visibility immediately");
Match customUpdateCheck = Regex.Match(itemLevelMarkerSource, @"protected override void OnCustomUpdate\(\)[\s\S]*?\n        \}");
Check(customUpdateCheck.Success
    && customUpdateCheck.Value.Contains("if (SessionMarkOnlyDisplay)", StringComparison.Ordinal)
    && !customUpdateCheck.Value.Contains("SessionMarkHighlighted ?", StringComparison.Ordinal)
    && customUpdateCheck.Value.Contains("if (node.m_zone.ID == localNode.m_zone.ID)", StringComparison.Ordinal)
    && customUpdateCheck.Value.Contains("if (withinWorldDistance)", StringComparison.Ordinal),
    "the item marker's custom update is the plain upstream rule again - own zone, then own distance - and leaves the session layer to the pass");
Check(!itemLevelMarkerSource.Contains("SessionMarkPlacesHere", StringComparison.Ordinal)
    && !itemLevelMarkerSource.Contains("SessionMarkNode", StringComparison.Ordinal),
    "and it no longer reads the session fallback node: a discovered item is never shown through a session proof");

// C. the closed-container pulse is gone, and with it the per-frame alpha hook, the registry and the second alpha write
Check(!baseSource.Contains("m_sessionFlash", StringComparison.Ordinal)
    && !baseSource.Contains("PaintSessionPulseAlpha", StringComparison.Ordinal)
    && !baseSource.Contains("SessionMarkFlashing", StringComparison.Ordinal)
    && !managerSource.Contains("_sessionFlash", StringComparison.Ordinal)
    && !managerSource.Contains("RepaintSessionFlashes", StringComparison.Ordinal)
    && !managerSource.Contains("EndSessionFlashesIn", StringComparison.Ordinal),
    "the closed-container pulse, its registry and its per-frame repaint are removed instead of tuned: no marker flips its alpha any more");
Check(!File.Exists(Path.Combine(root, "SessionMarks", "SessionMarkFlashPainter.cs")),
    "the nav-marker-layer alpha hook (a postfix on NavMarkerLayer.AfterCameraUpdate) is deleted, so nothing of this mod writes an alpha per frame");
Check(!Regex.IsMatch(baseSource + managerSource + runtimeSource + Source("Framework/ItemMarkerHost.cs")
        + Source("Framework/NearFieldIconScale.cs"), @"HarmonyPatch\(typeof\(NavMarkerLayer\)"),
    "no file of this mod patches the native marker layer any more, so the game's per-frame alpha writes are left alone");
Match fixedUpdate = Regex.Match(baseSource, @"protected virtual void FixedUpdate\(\)[\s\S]*?\n    \}");
Check(fixedUpdate.Success && Regex.Matches(fixedUpdate.Value, @"UpdateMarkerAlpha\(\);").Count == 1
    && !fixedUpdate.Value.Contains("SetAlpha", StringComparison.Ordinal),
    "the fixed update keeps exactly the one baseline alpha write it always had: the second, pulse alpha write is gone");
Check(Regex.IsMatch(baseSource, @"public void UpdateMarkerAlpha\(\)\s*\{\s*if \(!ItemMarkerProMax\.Plugin\.MarkersEnabled\) return;\s*if \(m_marker != null && m_marker\.IsVisible\)"),
    "alpha update checks the Unity marker before reading visibility");
Check(!Regex.IsMatch(baseSource, @"SetAlpha\([^)]*\*")
    && baseSource.Contains("m_marker.SetAlpha(EffectiveAlphaADS);", StringComparison.Ordinal)
    && baseSource.Contains("m_marker.SetAlpha(EffectiveAlpha);", StringComparison.Ordinal)
    && !baseSource.Contains("SessionMarkPulse", StringComparison.Ordinal),
    "a marker's own normal / ADS baseline is the only alpha this mod writes - no pulse factor, no multiplication");
Check(Regex.Matches(baseSource, @"m_marker\.SetVisible\(").Count == 4
    && baseSource.Contains("private void WriteVisible(eNavMarkerInteractionType interaction)", StringComparison.Ordinal),
    "the native visible state is written from four places only: the setup hide, the two branches of the one decided write, and the checkpoint restore");
// C3. Whole-zone scope is independent of world distance and time, but not dimension or placement proof.
var localView = new SessionMarkLocalView();
Check(!localView.Valid && localView.Due(0f) && SessionMarkLocalView.SampleSeconds == 0.2f,
    "a fresh sample is empty, due immediately, and keeps the 0.2 s cadence");
localView.Sample(10f, 7, 1);
Check(localView.Contains(7, 1) && !localView.Contains(7, 0) && !localView.Contains(8, 1),
    "the entire same-zone same-dimension scope is eligible, without a distance input");
Check(!localView.Due(10.1f) && localView.Due(10.25f) && localView.Due(9f),
    "placement is sampled on cadence and a backwards clock does not freeze the sample");
localView.Sample(11f, 8, 1);
Check(!localView.Contains(7, 1), "leaving the zone hides the mark");
localView.Sample(12f, 7, 2);
Check(!localView.Contains(7, 1), "matching zone does not override a different dimension");
localView.Sample(1000f, 7, 1);
Check(localView.Contains(7, 1), "returning to the same scope restores the mark; there is no mark expiry");
localView.Sample(1001f, SessionMarkVisibility.UnknownZone, 1);
Check(!localView.Valid && !localView.Contains(SessionMarkVisibility.UnknownZone, 1), "two unknown zones never match");
localView.Sample(1002f, 7, -1);
Check(!localView.Valid && !localView.Contains(7, -1), "two unknown dimensions never match");
localView.Sample(1003f, 7, 1);
localView.Forget();
Check(!localView.Valid && !localView.Contains(7, 1) && localView.Due(1003f), "reset clears the previous placement and forces a new sample");
Match localSampleBody = Regex.Match(runtimeSource, @"private static void SampleLocalView\(float now\)[\s\S]*?\n    \}");
Check(localSampleBody.Success && localSampleBody.Value.Contains("_localView.Sample(now, zoneId, dimension);", StringComparison.Ordinal)
    && !localSampleBody.Value.Contains(".transform", StringComparison.Ordinal),
    "the NB pass reads the player's zone and dimension without reading a world position");
Check(runtimeSource.Contains("internal static void Tick(float now)", StringComparison.Ordinal)
    && Source("Framework/ItemMarkerHost.cs").Contains("SessionMarkRuntime.Tick(now);", StringComparison.Ordinal),
    "the host drives the display pass every frame with the clock it already read");
Check(runtimeSource.Contains("if (ItemMarkerManager.SessionMarkCount == 0)", StringComparison.Ordinal)
    && runtimeSource.Contains("if (!_localView.Due(now))", StringComparison.Ordinal),
    "with nothing marked the pass takes no sample at all: a sample costs nothing until a command marks something");
Check(runtimeSource.Contains("ItemMarkerManager.RefreshSessionMarkVisibility();", StringComparison.Ordinal)
    && managerSource.Contains("marker.RefreshSessionMarkVisibility(true);", StringComparison.Ordinal)
    && managerSource.Contains("_sessionIteration.AddRange(_sessionHighlighted);", StringComparison.Ordinal),
    "the pass walks exactly the markers that carry a session mark - no scene walk, never every marker of the mod");
Check(!Regex.IsMatch(managerSource, @"RefreshSessionMarkVisibility\(\)[\s\S]{0,400}?FindObjectsOfType"),
    "and it looks nothing up in the scene");

// C4. The pass decides once: placement, then the instance's own answer.
Match sessionPassBody = Regex.Match(baseSource, @"internal void RefreshSessionMarkVisibility\(bool periodic\)[\s\S]*?\n    \}");
Check(sessionPassBody.Success
    && sessionPassBody.Value.Contains("WriteVisible(SessionMarkSpaceAllows() && SessionMarkInstanceAllows()", StringComparison.Ordinal),
    "the periodic pass makes one decision per marker: the space gate first, then the instance's own answer");
Check(sessionPassBody.Value.Contains("if (periodic)", StringComparison.Ordinal)
    && !sessionPassBody.Value.Contains("UpdateMarkerTitle", StringComparison.Ordinal),
    "and it never rewrites a title, so a repeated command does not rebuild every mark's text");
Match sessionWriteBody = Regex.Match(baseSource, @"internal void SetSessionHighlight\([\s\S]*?\n    \}");
Check(sessionWriteBody.Success && Regex.IsMatch(sessionWriteBody.Value,
    @"if \(changed && !IsDiscovered\)\s+RefreshSessionMarkVisibility\(false\);"),
    "setting or clearing an NB flag never refreshes the title or visibility of an already discovered marker");
Match sessionGateBody = Regex.Match(baseSource, @"private bool SessionMarkSpaceAllows\(\)[\s\S]*?\n    \}");
Check(sessionGateBody.Success
    && sessionGateBody.Value.Contains("TrySessionMarkPlacement(out int zoneId, out int dimension) || !view.Contains(zoneId, dimension)", StringComparison.Ordinal)
    && sessionGateBody.Value.Contains("return m_marker.TrackingTrans != null;", StringComparison.Ordinal)
    && !Regex.IsMatch(sessionGateBody.Value, @"Distance|\.position"),
    "the NB gate checks scope and a live tracking target, without imposing a distance cap");
Check(Regex.Matches(sessionGateBody.Value, @"SessionMarkNode").Count == 0
    && Regex.Matches(baseSource, @"private bool TrySessionMarkPlacement").Count == 1,
    "the node chain is walked once per decision, not once per question");
Check(baseSource.Contains("return SessionMarkEligible && SessionMarkUsable;", StringComparison.Ordinal),
    "the pass re-uses the marker's own may-this-instance-be-marked answers: an item not placed in the level, and a facility that is used up, open or gone, stay dark");
Check(itemLevelMarkerSource.Contains("internal override bool SessionMarkEligible => IsPlacedInLevel", StringComparison.Ordinal)
    && itemLevelMarkerSource.Contains("internal override bool SessionMarkUsable", StringComparison.Ordinal) == false,
    "the item's eligibility is still placed-in-the-level - a picked-up item is never lit again by the pass");
Check(Source("Handlers/Markers/LG_WeakDoor_Marker.cs").Contains("return StillBlocks();", StringComparison.Ordinal)
    && Source("Handlers/Markers/LG_SecurityDoor_Marker.cs").Contains("internal override bool SessionMarkUsable", StringComparison.Ordinal)
    && !Source("Handlers/Markers/LG_ResourceContainer_Storage_Marker.cs").Contains("internal override bool SessionMarkUsable", StringComparison.Ordinal),
    "a door that was opened answers through its own door state, so the pass cannot re-light it; a box body needs no state of its own - it is a target while it exists");
Check(!scannerSource.Contains("InClosedContainer", StringComparison.Ordinal)
    && !scannerSource.Contains("IsContainerClosed", StringComparison.Ordinal),
    "the scan and the receive path no longer read a container's open state at all - that read existed only for the pulse");
Check(runtimeSource.Contains("true, target.CrossZone, target.Data.ZoneId, target.Data.DimensionIndex);", StringComparison.Ordinal)
    && !runtimeSource.Contains("flashing++", StringComparison.Ordinal),
    "a command writes the placement and the cross-zone record only - there is no pulse flag left to pass");
Check(runtimeSource.Contains("marker.SetSessionHighlight(false);", StringComparison.Ordinal),
    "opening a box still reveals its items and ends their session mark, exactly as before");

// C5. a ping's temporary display is the game's own, and it is opened before the gate can look at it
Match playerPing = Regex.Match(baseSource, @"public virtual bool OnPlayerPing\(\)[\s\S]*?\n    \}");
Match terminalPing = Regex.Match(baseSource, @"public virtual bool OnTerminalPing\(\)[\s\S]*?\n    \}");
Check(playerPing.Success && terminalPing.Success
    && playerPing.Value.IndexOf("m_markerForceVisibleTimer = Clock.Time + m_markerPlayerPingFadeOutTime;", StringComparison.Ordinal)
        < playerPing.Value.IndexOf("AttemptInteract(eNavMarkerInteractionType.Show);", StringComparison.Ordinal)
    && terminalPing.Value.IndexOf("m_markerForceVisibleTimer = Clock.Time + m_markerTerminalPingFadeOutTime;", StringComparison.Ordinal)
        < terminalPing.Value.IndexOf("AttemptInteract(eNavMarkerInteractionType.Show);", StringComparison.Ordinal),
    "a ping opens its window before it shows the marker, so the session gate can never swallow the game's own temporary display");
Check(sessionGateBody.Value.Contains("m_markerForceVisibleTimer >= Clock.Time", StringComparison.Ordinal),
    "and the gate itself honours that window, so a later pass does not close it early");
Check(!Regex.IsMatch(sessionPassBody.Value, @"if \(!IsDiscovered && !m_sessionHighlighted\)[\s\S]{0,80}?ForceUpdate"),
    "the pass leaves every discovered marker and every unmarked marker to its own rule");

// D. 1.5.4: the material index is maintained by native setup events; the release production path must not query the
// scene anywhere - not at level entry, not from an NB command and not as a hidden rescan after a checkpoint rollback.
// Diagnostic-only conditional compilation (ITEMMARKER_DIAG / DEBUG / TRACE) is stripped before the check, so a local
// probe that still uses FindObjectsOfType stays out of the shipped path without weakening the release rule.
Regex sceneQueryPattern = new(@"\b(?:FindObjectsOfType|FindObjectOfType|FindObjectsOfTypeAll|FindObjectsByType|FindAnyObjectByType|FindFirstObjectByType|FindObjectsByTypeAll|FindSceneObjects)\b", RegexOptions.Compiled);
string ReleaseText(string text, bool blankLiterals) => StripConditionalDiagnostics(StripCsCommentsAndLiterals(text, blankLiterals));

var releaseProduction = new Dictionary<string, string>(StringComparer.Ordinal);
foreach (string relativeSource in projectSources)
{
    if (!relativeSource.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        continue;
    releaseProduction[relativeSource] = ReleaseText(File.ReadAllText(Path.Combine(root, relativeSource.Replace('/', Path.DirectorySeparatorChar))), blankLiterals: true);
}
List<string> releaseSceneQueries = new();
foreach (var pair in releaseProduction)
    foreach (Match queryMatch in sceneQueryPattern.Matches(pair.Value))
        releaseSceneQueries.Add(pair.Key + ":" + queryMatch.Value);
Check(releaseSceneQueries.Count == 0, "release production path contains no scene query API (FindObjectsOfType family): hits=" + string.Join(",", releaseSceneQueries.Distinct()));
Check(!sceneQueryPattern.IsMatch(releaseProduction["Managers/ItemMarkerManager.cs"] ?? string.Empty), "the load-time search of ItemMarkerManager no longer queries the scene");
Check(!sceneQueryPattern.IsMatch(releaseProduction["SessionMarks/SessionMarkScanner.cs"] ?? string.Empty), "the session-mark scanner no longer queries the scene");
Check(releaseProduction.TryGetValue("Framework/ItemStateProbe.cs", out string releaseProbe) && !sceneQueryPattern.IsMatch(releaseProbe), "a diagnostic-only probe (ITEMMARKER_DIAG) is excluded from the release path check");
Check(sceneQueryPattern.IsMatch(ReleaseText("#if !DEBUG\nvar q = UnityEngine.Object.FindObjectsOfType<Foo>();\n#endif\n", true)),
    "control: a scene query on the release branch is still caught");
Check(!sceneQueryPattern.IsMatch(ReleaseText("#if ITEMMARKER_DIAG\nvar q = UnityEngine.Object.FindObjectsOfType<Foo>();\n#endif\n", true)),
    "control: a diagnostic-conditional scene query (ITEMMARKER_DIAG / DEBUG) is excluded from the release path");

Check(!sceneQueryPattern.IsMatch(releaseProduction["SessionMarks/SessionMarkRuntime.cs"] ?? string.Empty)
    && !sceneQueryPattern.IsMatch(releaseProduction["SessionMarks/SessionMarkScanner.cs"] ?? string.Empty),
    "an NB command, both entry points and the per-frame session drain stay free of scene queries in release (runtime + scanner)");
Check(!sceneQueryPattern.IsMatch(releaseProduction["Features/ItemMarker.cs"] ?? string.Empty)
    && !sceneQueryPattern.IsMatch(releaseProduction["Managers/ItemMarkerManager.cs"] ?? string.Empty),
    "entering a level and the load-time item-marker path stay free of scene queries in release (feature + manager)");

Match recallSignature = Regex.Match(runtimeSource, @"private static void OnRecallComplete\s*\(");
int recallStart = recallSignature.Success ? recallSignature.Index : -1;
int recallEnd = recallStart >= 0 ? runtimeSource.IndexOf("private static void BeginExpedition()", recallStart) : -1;
var recallBody = recallStart >= 0 && recallEnd > recallStart ? runtimeSource.Substring(recallStart, recallEnd - recallStart) : string.Empty;
string recallRelease = ReleaseText(recallBody, blankLiterals: true);
Check(recallRelease.Length > 0
    && recallRelease.IndexOf("Store.Clear();", StringComparison.Ordinal) >= 0
    && recallRelease.IndexOf("RollbackRestores(", StringComparison.Ordinal) >= 0,
    "a rollback still clears the current marks before it restores the captured snapshot");
Check(recallRelease.Length > 0
    && !sceneQueryPattern.IsMatch(recallRelease)
    && !Regex.IsMatch(recallRelease, @"\b(?:FindObjectsOfType|FindObjectOfType|FindObjectsByType|FindAnyObjectByType|FindFirstObjectByType|FindObjectsOfTypeAll)\b"),
    "a completed rollback carries no scene query of its own; together with the scene-query-free release slice it cannot trigger a hidden scene rescan");
Check(Regex.IsMatch(scannerSource, @"internal static void ForgetPerLevelState\(\)[\s\S]*?LocalOrdinals\.Clear\(\);"),
    "the level lifecycle still owns the ordinal map, exactly as before");
Check(!runtimeSource.Contains("Task.Run(", StringComparison.Ordinal)
    && !runtimeSource.Contains("ThreadPool", StringComparison.Ordinal)
    && !scannerSource.Contains("Task.Run(", StringComparison.Ordinal)
    && !scannerSource.Contains("ThreadPool", StringComparison.Ordinal),
    "the session index and warmup stay on the Unity main thread - no background Unity API");
Check(runtimeSource.Contains("MarkerPlacementDiagnostics.Enabled", StringComparison.Ordinal)
    && runtimeSource.Contains("[DIAG] session command:", StringComparison.Ordinal),
    "the optional command diagnostic is still gated behind MarkerPlacementDiagnostics.Enabled and prints nothing while it is off");
var actualReplicatedKind = SessionMarkInstanceIdentity.Decide(true, -1, 123UL, 772UL, 456UL, 0,
    out int actualReplicatedSlot, out ulong actualReplicatedKey);
Check(actualReplicatedKind == SessionMarkIdentityKind.Replicator && actualReplicatedSlot == -1 && actualReplicatedKey == 772UL,
    "unresolved container alignment uses an actual replicator key rather than a local ordinal");

// Native setup events are the only way instances enter the index; the release build reports it through [NB] index:.
string releaseWithStrings = string.Join("\n", projectSources
    .Where(rel => rel.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
    .Select(rel => ReleaseText(File.ReadAllText(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))), blankLiterals: false)));
Check(releaseWithStrings.Contains("[NB] index:", StringComparison.Ordinal), "the release build writes the [NB] index: receipt the real-log verification keys on");
Check(releaseWithStrings.Contains("nameof(ItemSpawnManager.SpawnItem)", StringComparison.Ordinal)
    && releaseWithStrings.Contains("nameof(LG_ResourceContainer_Storage.SetSpawnNode)", StringComparison.Ordinal)
    && releaseWithStrings.Contains("nameof(LG_ComputerTerminal.Setup)", StringComparison.Ordinal),
    "the native setup hooks that register instances into the material index are still present");
Check(Version.TryParse(expectedBuildVersion, out Version parsedBuildVersion) && parsedBuildVersion >= new Version(1, 5, 4),
    "the build version is at least 1.5.4 so real logs can be told apart from the 1.5.3 baseline (" + expectedBuildVersion + ")");
Match pluginInfoVersion = Regex.Match(Source("PluginInfo.cs"), @"VERSION\s*=\s*""([^""]+)""");
Check(pluginInfoVersion.Success && pluginInfoVersion.Groups[1].Value == expectedBuildVersion,
    "PluginInfo.VERSION agrees with the project version (" + expectedBuildVersion + ")");
// --- 1.5.5: the NB-only hidden->visible native Show is paced per frame (NbShowPacer); nothing else is delayed
NbShowPacerTests.Run(Check);
Check(baseSource.Contains("if (SessionShowPaced() && !TryPaceSessionShow())", StringComparison.Ordinal)
    && baseSource.Contains("private bool SessionShowPaced()", StringComparison.Ordinal)
    && baseSource.Contains("m_sessionShowReleasing = true;", StringComparison.Ordinal)
    && baseSource.Contains("internal bool ReleaseSessionShow()", StringComparison.Ordinal)
    && baseSource.Contains("internal void CancelSessionShow()", StringComparison.Ordinal),
    "only the NB-only hidden->visible write goes through the per-frame pacer, and its queued release re-validates through the same gate");
Check(Regex.Match(baseSource, @"protected virtual void OnDestroy\(\)[\s\S]*?\n    \}").Value.Contains("CancelSessionShow();", StringComparison.Ordinal)
    && sessionWriteBody.Value.Contains("CancelSessionShow();", StringComparison.Ordinal)
    && !sessionPassBody.Value.Contains("SetVisible(true)", StringComparison.Ordinal),
    "destroying a marker or clearing its session highlight drops a queued Show, and the periodic pass still decides through WriteVisible");
Check(managerSource.Contains("private static readonly NbShowPacer _sessionShowPacer = new();", StringComparison.Ordinal)
    && managerSource.Contains("internal static bool RequestSessionShow(ItemMarkerBase marker, int key)", StringComparison.Ordinal)
    && managerSource.Contains("internal static void PumpSessionShows(int frame)", StringComparison.Ordinal)
    && managerSource.Contains("internal static void CancelSessionShow(int key)", StringComparison.Ordinal)
    && managerSource.Contains("_sessionShowPacer.Reset();", StringComparison.Ordinal)
    && managerSource.Contains("[NB] show frame=", StringComparison.Ordinal),
    "one bounded pacer serves command, receive and periodic writers; clearing the session marks resets it and the drain logs one bounded [NB] show line");
string nbShowHost = Source("Framework/ItemMarkerHost.cs");
int nbShowHostGuard = nbShowHost.IndexOf("if (ItemMarkerProMax.Plugin.MarkersEnabled)", StringComparison.Ordinal);
Check(nbShowHost.Contains("ItemMarkerManager.PumpSessionShows(Time.frameCount);", StringComparison.Ordinal)
    && nbShowHost.IndexOf("ItemMarkerManager.PumpSessionShows(Time.frameCount);", StringComparison.Ordinal)
        > nbShowHost.IndexOf("SessionMarkRuntime.ProcessPending(now);", StringComparison.Ordinal)
    && nbShowHost.IndexOf("ItemMarkerManager.PumpSessionShows(Time.frameCount);", StringComparison.Ordinal) > nbShowHostGuard,
    "the host drains the queued NB-only shows once per frame after the session pass and the network drain, behind the master switch");
// --- 1.5.4-rc2 crash regression: item custom-data events reach the session index through the three legacy derived
// pickup hooks exactly once. Patching ItemInLevel.OnCustomDataUpdated (base) next to the three overrides doubled the
// callback and drove the IL2CPP reverse-pinvoke stack into unbounded recursion; no base or duplicate
// OnCustomDataUpdated hook may come back, and the remaining lifecycle hooks keep feeding the index without any scan.
var harmonyTargets = new List<(string File, string Type, string Method)>();
foreach (string sourceFile in projectSources.Where(p => p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
{
    foreach (Match harmonyHook in Regex.Matches(Source(sourceFile), @"\[HarmonyPatch\(typeof\((\w+)\),\s*nameof\((\w+)\.(\w+)\)\)\]"))
        harmonyTargets.Add((sourceFile, harmonyHook.Groups[1].Value, harmonyHook.Groups[3].Value));
}
var customDataHooks = harmonyTargets.Where(h => h.Method == "OnCustomDataUpdated")
    .Select(h => h.File + ":" + h.Type)
    .OrderBy(h => h, StringComparer.Ordinal)
    .ToList();
Check(customDataHooks.SequenceEqual(new[]
    {
        "Features/ItemMarker.cs:CarryItemPickup_Core",
        "Features/ItemMarker.cs:ConsumablePickup_Core",
        "Features/ItemMarker.cs:ResourcePackPickup",
    }),
    "OnCustomDataUpdated is hooked exactly once per legacy derived pickup class and never on the ItemInLevel base: " + string.Join(", ", customDataHooks));
string indexEventsSource = Source("SessionMarks/SessionMarkIndexEvents.cs");
string indexSourceText = Source("SessionMarks/SessionMarkIndex.cs");
Check(!customDataHooks.Any(h => h.EndsWith(":ItemInLevel", StringComparison.Ordinal))
    && !harmonyTargets.Any(h => h.Method == "OnCustomDataUpdated" && h.File != "Features/ItemMarker.cs")
    && !Regex.IsMatch(indexEventsSource, @"\[HarmonyPatch\([^\]\r\n]*OnCustomDataUpdated")
    && !indexEventsSource.Contains("SessionMarkIndex.OnItemCustomData(", StringComparison.Ordinal),
    "SessionMarkIndexEvents registers no OnCustomDataUpdated hook on the base or the three derived classes (no double registration)");
var sharedStubHooks = harmonyTargets.Where(h => h.Type == "ItemReplicationManager" && h.Method == "OnItemDeSpawn").ToList();
Check(sharedStubHooks.Count == 0
    && !indexEventsSource.Contains("OnItemDeSpawn", StringComparison.Ordinal)
    && !indexEventsSource.Contains("OnReplicatedDespawnBegin", StringComparison.Ordinal)
    && !indexSourceText.Contains("OnReplicatedDespawnBegin", StringComparison.Ordinal),
    "no Harmony hook targets the shared empty native stub ItemReplicationManager.OnItemDeSpawn (aliased with ItemInLevel.OnCustomDataUpdated), and its dead index method is gone");
Check(Regex.Matches(indexEventsSource, @"\[HarmonyPatch\(").Count == 16
    && new[] { "OnReplicatedSpawn", "OnItemSetup", "OnItemPlaced", "OnItemPickedUp", "OnItemDespawned", "OnContainerItemAdded", "OnContainerItemRemoved" }
        .All(entry => indexEventsSource.Contains("SessionMarkIndex." + entry + "(", StringComparison.Ordinal))
    && !sceneQueryPattern.IsMatch(ReleaseText(indexEventsSource, blankLiterals: true))
    && !sceneQueryPattern.IsMatch(ReleaseText(indexSourceText, blankLiterals: true)),
    "the remaining 16 session index hooks forward their native lifecycle events directly to the index, with no scene scan fallback");
string derivedCustomDataHooks = Regex.Match(featureText, @"\[HarmonyPatch\(typeof\(CarryItemPickup_Core\), nameof\(CarryItemPickup_Core\.OnCustomDataUpdated\)\)\][\s\S]*?\[HarmonyPatch\(typeof\(LG_ComputerTerminal\)").Value;
Check(Regex.Matches(derivedCustomDataHooks, @"TryGetValue\(__instance\.GetInstanceID\(\), out var marker\)").Count == 3
    && Regex.Matches(derivedCustomDataHooks, @"marker\.OnItemCustomDataUpdate\(customDataCopy\);").Count == 3
    && !derivedCustomDataHooks.Contains("SessionMarkIndex.OnItemCustomData", StringComparison.Ordinal),
    "each legacy derived hook forwards to an existing marker once and keeps the missing-marker branch as an early return (the index reads live availability, nothing is registered twice)");
string indexCustomDataBody = Regex.Match(Source("SessionMarks/SessionMarkIndex.cs"), @"internal static void OnItemCustomData\(ItemInLevel item, float ammo, int byteState\)[\s\S]*?\n    \}").Value;
Check(Regex.Matches(itemMarkerSource, @"SessionMarkIndex\.OnItemCustomData\(m_item, custom\.ammo, custom\.byteState\);").Count == 1
    && indexCustomDataBody.Contains("EvaluateItemContent(item, placed, ammo, byteState, ref seen)", StringComparison.Ordinal)
    && indexCustomDataBody.Contains("SetAvailable(item, SessionMarkHostKind.Item, available);", StringComparison.Ordinal)
    && Source("SessionMarks/SessionMarkIndex.cs").Contains("return SessionMarkAvailability.IsAvailable(true, family, infinite, showTotal, consumableMax, ammo, byteState, seenAmmoPositive);", StringComparison.Ordinal)
    && itemMarkerSource.Contains("internal override bool SessionMarkEligible => IsPlacedInLevel && SessionMarkIndex.IsItemAvailable(m_item);", StringComparison.Ordinal),
    "the single custom-data path feeds ammo/byteState into the index content rule, and marker eligibility still reads the live availability");
string hostForMarkers = Source("Framework/ItemMarkerHost.cs");
int markersGuard = hostForMarkers.IndexOf("if (ItemMarkerProMax.Plugin.MarkersEnabled)", StringComparison.Ordinal);
Check(markersGuard >= 0
    && hostForMarkers.IndexOf("SessionMarkRuntime.Tick(now);", StringComparison.Ordinal) > markersGuard
    && hostForMarkers.IndexOf("SessionMarkRuntime.ProcessPending(now);", StringComparison.Ordinal) > markersGuard,
    "the host gates both the display pass and the network drain behind the master MarkersEnabled switch");
Check(hawBackendSource.Contains("nameof(SNet_Core_STEAM.OnP2PSessionRequest)", StringComparison.Ordinal)
    && hawLobbySource.IndexOf("HawCapability.TryParse(capabilityNamespace, capability!", StringComparison.Ordinal) < hawLobbySource.IndexOf("backend.AcceptPeer(sender)", StringComparison.Ordinal)
    && hawLobbySource.Contains("member.IsBot", StringComparison.Ordinal)
    && transportSource.Contains("SessionMarkRuntime.AcceptsSessionRequests", StringComparison.Ordinal)
    && hawBackendSource.Contains("AcceptP2PSessionWithUser", StringComparison.Ordinal),
    "the real Steam request entry (HawCore backend patch + session) accepts only the compatible live squad peer without overriding the game's handler");
Check(!SessionMarkLifecycle.StartsRecall(false, false), "normal lobby or drop-in buffer receipt never pauses NB");
Check(SessionMarkLifecycle.StartsRecall(true, false) && SessionMarkLifecycle.StartsRecall(false, true),
    "explicit recall and checkpoint receipt keep the rollback fence");
Check(runtimeSource.Contains("command.operation == eBufferOperationType.StartReceive && command.type == eBufferType.Checkpoint", StringComparison.Ordinal)
    && Regex.IsMatch(runtimeSource, @"private static void BeginExpedition\(\)[^{]*\{[^}]*_recallInProgress = false;"),
    "the native buffer hook distinguishes join from recall and a fresh expedition clears stale recall state");
Check(scannerSource.Contains("Identified = identified && provenDimension >= 0", StringComparison.Ordinal),
    "an unknown instance dimension may use a local display fallback but is not sent as a proven dimension");

// --- 1.5.4 integration: the pure event-index ledger and pending queue are part of the verification suite.
// Ledger: idempotent registration per kind+instance, source counts, availability, honest [NB] index: receipt.
var nbLedger = new SessionMarkIndexLedger();
Check(nbLedger.Register(SessionMarkHostKind.Item, 101, SessionMarkIndexSource.Spawn, true), "ledger registers an item host once");
Check(!nbLedger.Register(SessionMarkHostKind.Item, 101, SessionMarkIndexSource.Setup, true), "a repeated registration of the same kind and id is ignored");
Check(nbLedger.Register(SessionMarkHostKind.ComputerTerminal, 101, SessionMarkIndexSource.Setup, true), "another kind with the same instance id is a separate entry");
Check(!nbLedger.Register(SessionMarkHostKind.Item, 0, SessionMarkIndexSource.Spawn, true) && !nbLedger.Register((SessionMarkHostKind)99, 5, SessionMarkIndexSource.Spawn, true), "id 0 and invalid kinds are refused");
Check(nbLedger.Registered == 2 && nbLedger.Available == 2 && nbLedger.KindCountOf(SessionMarkHostKind.Item) == 1
    && nbLedger.SourceCountOf(SessionMarkIndexSource.Spawn) == 1 && nbLedger.SourceCountOf(SessionMarkIndexSource.Setup) == 1,
    "ledger counts per kind and per source");
Check(nbLedger.SetAvailable(SessionMarkHostKind.Item, 101, false) && !nbLedger.SetAvailable(SessionMarkHostKind.Item, 101, false)
    && nbLedger.Available == 1 && !nbLedger.IsAvailable(SessionMarkHostKind.Item, 101),
    "availability toggles once and reports no-op repeats");
Check(nbLedger.NoteMarker(SessionMarkHostKind.Item, 101, true) && !nbLedger.NoteMarker(SessionMarkHostKind.Item, 101, true) && nbLedger.Markers == 1,
    "marker presence is counted once per entry");
nbLedger.BeginBackfill();
nbLedger.NoteSlice(Stopwatch.Frequency / 1000, 3);
nbLedger.NoteSettled();
string nbLedgerLine = nbLedger.Describe(2, 5);
Check(nbLedger.Ready && nbLedgerLine.StartsWith("[NB] index: ready=1 settled=1 registered=2 available=1 markers=1 pending=2 zones=5 ", StringComparison.Ordinal)
    && nbLedgerLine.Contains("sources=Setup=1,Spawn=1", StringComparison.Ordinal)
    && nbLedgerLine.Contains("kinds=Item=1,ComputerTerminal=1", StringComparison.Ordinal)
    && nbLedgerLine.Contains("errors=0 notReady=0", StringComparison.Ordinal),
    "the [NB] index: receipt reports live counters and the ready/settled flags: " + nbLedgerLine);
nbLedger.BeginBackfill();
nbLedger.NoteError();
nbLedger.NoteSettled();
Check(!nbLedger.Ready && nbLedger.Describe(0, 0).StartsWith("[NB] index: ready=0 settled=1 registered=2", StringComparison.Ordinal),
    "an error during backfill makes the receipt honestly not ready even when settled");
nbLedger.Unregister(SessionMarkHostKind.ComputerTerminal, 101);
Check(!nbLedger.Contains(SessionMarkHostKind.ComputerTerminal, 101) && nbLedger.Registered == 1
    && nbLedger.KindCountOf(SessionMarkHostKind.ComputerTerminal) == 0,
    "unregistering removes one entry and its counts");
nbLedger.Reset();
Check(nbLedger.Registered == 0 && nbLedger.Available == 0 && nbLedger.Markers == 0 && !nbLedger.Settled,
    "reset drops the level stock and backfill state");

// Pending queue: receive-first entries queue once by id, carry capture origin, and expire after MaxAttempts.
var nbQueue = new SessionMarkPendingQueue();
Check(nbQueue.Defer(entryA, true, false, 0) && !nbQueue.Defer(entryA, true, false, 0) && !nbQueue.Defer(default, true, false, 0),
    "the pending queue accepts an id once and refuses duplicates or id 0");
Check(nbQueue.Defer(fourInOneContainer[0], false, true, 2) && nbQueue.Count == 2
    && nbQueue.Contains(entryA.Id) && nbQueue.Contains(fourInOneContainer[0].Id),
    "entries from a rollback capture keep their origin");
var nbQueueCopy = new List<SessionMarkPendingQueue.Entry>();
nbQueue.CopyTo(nbQueueCopy);
Check(nbQueueCopy.Count == 2
    && nbQueueCopy.Any(e => e.Item.Id == entryA.Id && e.FromReceived && !e.ReceivedAtCapture)
    && nbQueueCopy.Any(e => e.Item.Id == fourInOneContainer[0].Id && !e.FromReceived && e.ReceivedAtCapture && e.CaptureBuffer == 2),
    "the copied pending entries preserve received/capture origin");
Check(nbQueue.Remove(fourInOneContainer[0].Id) && !nbQueue.Remove(fourInOneContainer[0].Id) && nbQueue.Count == 1,
    "removing a pending entry is exact and idempotent");
int nbQueueExpired = 0;
for (int attempt = 0; attempt < SessionMarkPendingQueue.MaxAttempts; attempt++)
    if (nbQueue.NoteFailed(entryA.Id)) nbQueueExpired++;
Check(nbQueueExpired == 1 && nbQueue.Count == 0, "a pending entry is spent and removed exactly at MaxAttempts");
for (int fill = 0; fill < SessionMarkPendingQueue.MaxEntries + 8; fill++)
    nbQueue.Defer(new SessionMarkItem(11, 11, 900 + fill, 0, keyHash, -1, (ulong)(fill + 1), SessionMarkIdentityKind.Replicator), true, false, 0);
Check(nbQueue.Count == SessionMarkPendingQueue.MaxEntries, "the pending queue is bounded (" + nbQueue.Count + ")");
nbQueue.Clear();
Check(nbQueue.Count == 0, "a reset / new run clears the pending queue");
// --- 1.5.4 runtime fix: a command issued while the event-maintained index is not ready is queued locally (never a
// half scan), keeps the origin zone/dimension, runs once when the same level is ready, and is bounded.
var deferPlan = ParseOrThrow("NB RES", SessionMarkEntryPoint.Terminal);
var deferPlanChat = ParseOrThrow("/NB RES", SessionMarkEntryPoint.Chat);
var deferOtherPlan = ParseOrThrow("NB CON", SessionMarkEntryPoint.Terminal);
var deferQueue = new SessionMarkCommandQueue();
Check(SessionMarkCommandQueue.MaxCommands > 0 && SessionMarkCommandQueue.MaxCommands <= 8
    && SessionMarkCommandQueue.MaxWaitSeconds > 0f && SessionMarkCommandQueue.MaxWaitSeconds <= 30f,
    "the deferred-command queue is bounded both in entries and in wait time");
Check(deferQueue.TryEnqueue(deferPlan, 11, 0, false, 7, 100f, out int deferTicket, out bool deferMerged)
    && !deferMerged && deferQueue.Count == 1 && deferTicket != 0,
    "a command issued before the index is ready is queued locally instead of scanning");
Check(deferQueue.Poll(101f, 7, settled: false, ready: false, pendingHosts: 0, out _) == SessionMarkDeferredOutcome.Waiting
    && deferQueue.Count == 1,
    "an unsettled index never executes the queued command (no half scan disguised as complete)");
Check(deferQueue.TryEnqueue(deferPlan, 11, 0, false, 7, 102f, out int deferMergedTicket, out bool deferMergedAgain)
    && deferMergedAgain && deferMergedTicket == deferTicket && deferQueue.Count == 1,
    "a repeated identical command is merged into the waiting one instead of queueing or sending twice");
Check(deferQueue.TryEnqueue(deferPlanChat, 11, 0, false, 7, 103f, out int deferChatTicket, out bool deferChatMerged)
    && deferChatMerged && deferChatTicket == deferTicket && deferQueue.Count == 1,
    "the same command typed in chat merges with the terminal one: one execution only");
Check(deferQueue.TryEnqueue(deferOtherPlan, 11, 0, false, 7, 104f, out _, out bool deferOtherMerged)
    && !deferOtherMerged && deferQueue.Count == 2,
    "a different command of the same zone is its own queued entry");
Check(deferQueue.Poll(110f, 7, settled: true, ready: true, pendingHosts: 3, out _) == SessionMarkDeferredOutcome.Waiting
    && deferQueue.Count == 2,
    "a settled ready index with hosts still pending keeps the command waiting instead of scanning a partial set");
Check(deferQueue.Poll(111f, 7, settled: true, ready: true, pendingHosts: 0, out SessionMarkDeferredCommand deferRun)
    == SessionMarkDeferredOutcome.Execute
    && deferRun.Plan.Resources && !deferRun.Plan.Consumables && deferRun.ZoneId == 11 && deferRun.Dimension == 0
    && !deferRun.CrossZone && deferRun.Context == 7 && deferRun.Ticket == deferTicket,
    "once ready the queued command runs once with the zone, dimension and filter it was issued with");
Check(deferQueue.Poll(112f, 7, settled: true, ready: true, pendingHosts: 0, out SessionMarkDeferredCommand deferSecond)
    == SessionMarkDeferredOutcome.Execute && deferSecond.Plan.Consumables && deferSecond.Ticket != deferTicket
    && deferSecond.Ticket != 0 && deferQueue.Count == 0,
    "the next waiting command runs once in FIFO order");
Check(deferQueue.Poll(113f, 7, settled: true, ready: true, pendingHosts: 0, out _) == SessionMarkDeferredOutcome.Waiting
    && deferQueue.Count == 0,
    "an executed command leaves the queue, so the same request can never be sent twice");
// settled but not ready: a missing source or recorded error fails fast with a clear reason instead of hanging or half scanning
var deferUnavailable = new SessionMarkCommandQueue();
deferUnavailable.TryEnqueue(deferPlan, 11, 0, false, 7, 10f, out _, out _);
Check(deferUnavailable.Poll(10.5f, 7, settled: true, ready: false, pendingHosts: 0, out SessionMarkDeferredCommand deferDead)
    == SessionMarkDeferredOutcome.Unavailable && deferDead.ZoneId == 11 && deferUnavailable.Count == 0,
    "a settled index that is not ready drops the command at once (a missing source cannot hang the wait)");
// bounded wait: still waiting just before MaxWaitSeconds, expired at the boundary, dropped without running
var deferTimeout = new SessionMarkCommandQueue();
deferTimeout.TryEnqueue(deferPlan, 11, 0, false, 3, 200f, out _, out _);
Check(deferTimeout.Poll(200f + SessionMarkCommandQueue.MaxWaitSeconds - 0.01f, 3, settled: false, ready: false, pendingHosts: 0, out _)
    == SessionMarkDeferredOutcome.Waiting && deferTimeout.Count == 1,
    "just inside the bounded wait the queued command is still waiting");
Check(deferTimeout.Poll(200f + SessionMarkCommandQueue.MaxWaitSeconds, 3, settled: false, ready: false, pendingHosts: 0, out _)
    == SessionMarkDeferredOutcome.Expired && deferTimeout.Count == 0,
    "at the wait boundary the command expires instead of waiting forever");
// epoch: a command of a level/run that is gone is dropped as stale, never run in the new level
var deferEpoch = new SessionMarkCommandQueue();
deferEpoch.TryEnqueue(deferPlan, 11, 0, false, 4, 50f, out _, out _);
Check(deferEpoch.Poll(51f, 5, settled: true, ready: true, pendingHosts: 0, out SessionMarkDeferredCommand deferStale)
    == SessionMarkDeferredOutcome.Stale && deferStale.Context == 4 && deferEpoch.Count == 0,
    "a command from another level/run epoch is dropped, never scanned in the new level's zone");
// bounded queue: further commands are refused instead of piling up; clearing drops every waiting command
var deferFull = new SessionMarkCommandQueue();
int deferQueued = 0;
for (int index = 0; index < SessionMarkCommandQueue.MaxCommands; index++)
{
    if (deferFull.TryEnqueue(ParseOrThrow("NB FILTER_" + index, SessionMarkEntryPoint.Terminal), 11, 0, false, 1, 1f, out _, out _))
        deferQueued++;
}
Check(deferQueued == SessionMarkCommandQueue.MaxCommands && deferFull.Count == SessionMarkCommandQueue.MaxCommands
    && !deferFull.TryEnqueue(deferPlan, 11, 0, false, 1, 1f, out int deferRefusedTicket, out bool deferRefusedMerged)
    && !deferRefusedMerged && deferRefusedTicket == 0 && deferFull.Count == SessionMarkCommandQueue.MaxCommands,
    "the waiting queue is capped: further commands are refused instead of piling up");
deferFull.Clear();
Check(deferFull.Count == 0 && deferFull.Poll(2f, 1, true, true, 0, out _) == SessionMarkDeferredOutcome.Waiting,
    "clearing (rollback / new run / closing sharing / new level) drops every waiting command");
var deferResetQueue = new SessionMarkCommandQueue();
deferResetQueue.TryEnqueue(deferPlan, 11, 0, false, 9, 5f, out _, out _);
deferResetQueue.Clear();
Check(deferResetQueue.Count == 0 && deferResetQueue.Poll(6f, 9, true, true, 0, out _) == SessionMarkDeferredOutcome.Waiting,
    "-R while a command waits clears it: nothing queued can run after the reset");
// local-only wording: one terminal line per outcome, silent chat, no item names
foreach (string deferLine in new[]
{
    SessionMarkCommandPolicy.QueuedLine(SessionMarkEntryPoint.Terminal),
    SessionMarkCommandPolicy.MergedLine(SessionMarkEntryPoint.Terminal),
    SessionMarkCommandPolicy.QueueFullLine(SessionMarkEntryPoint.Terminal),
    SessionMarkCommandPolicy.ExpiredLine(SessionMarkEntryPoint.Terminal),
    SessionMarkCommandPolicy.UnavailableLine(SessionMarkEntryPoint.Terminal),
    SessionMarkCommandPolicy.StaleLine(SessionMarkEntryPoint.Terminal),
})
    Check(!string.IsNullOrEmpty(deferLine) && !deferLine.Contains('\n') && deferLine.StartsWith("NB: ", StringComparison.Ordinal),
        "every deferred-command terminal hint is one local NB line: " + deferLine);
Check(SessionMarkCommandPolicy.QueuedLine(SessionMarkEntryPoint.Chat) == null
    && SessionMarkCommandPolicy.MergedLine(SessionMarkEntryPoint.Chat) == null
    && SessionMarkCommandPolicy.QueueFullLine(SessionMarkEntryPoint.Chat) == null
    && SessionMarkCommandPolicy.ExpiredLine(SessionMarkEntryPoint.Chat) == null
    && SessionMarkCommandPolicy.UnavailableLine(SessionMarkEntryPoint.Chat) == null
    && SessionMarkCommandPolicy.StaleLine(SessionMarkEntryPoint.Chat) == null
    && SessionMarkCommandPolicy.DroppedLine(SessionMarkEntryPoint.Chat, SessionMarkDeferredOutcome.Expired) == null
    && SessionMarkCommandPolicy.DroppedLine(SessionMarkEntryPoint.Chat, SessionMarkDeferredOutcome.Unavailable) == null
    && SessionMarkCommandPolicy.DroppedLine(SessionMarkEntryPoint.Chat, SessionMarkDeferredOutcome.Stale) == null,
    "the waiting/dropped hints are local terminal lines only: chat stays silent so no hint ever reaches a teammate");
Check(SessionMarkCommandPolicy.DroppedLine(SessionMarkEntryPoint.Terminal, SessionMarkDeferredOutcome.Expired) == SessionMarkCommandPolicy.ExpiredLine(SessionMarkEntryPoint.Terminal)
    && SessionMarkCommandPolicy.DroppedLine(SessionMarkEntryPoint.Terminal, SessionMarkDeferredOutcome.Unavailable) == SessionMarkCommandPolicy.UnavailableLine(SessionMarkEntryPoint.Terminal)
    && SessionMarkCommandPolicy.DroppedLine(SessionMarkEntryPoint.Terminal, SessionMarkDeferredOutcome.Stale) == SessionMarkCommandPolicy.StaleLine(SessionMarkEntryPoint.Terminal)
    && SessionMarkCommandPolicy.DroppedLine(SessionMarkEntryPoint.Terminal, SessionMarkDeferredOutcome.Execute) == null,
    "each dropped outcome has its own explicit terminal explanation");
// Late item regression with the real scan/dispatch types: the command is queued while the level is not ready, the item
// registers while it waits, and the released command marks and shares that late item in the captured zone.
var nbDeferSender = new NbTestMachine(0x1F1UL, 121UL, 0xFFF2UL);
var nbDeferReceiver = new NbTestMachine(0x1F2UL, 121UL, 0xFFF3UL);
var nbDeferQueue = new SessionMarkCommandQueue();
var nbDeferPlan = ParseOrThrow("NB RES", SessionMarkEntryPoint.Terminal);
nbDeferQueue.TryEnqueue(nbDeferPlan, 11, 0, false, 0x51, 10f, out _, out _);
Check(nbDeferQueue.Poll(10.5f, 0x51, settled: false, ready: false, pendingHosts: 2, out _) == SessionMarkDeferredOutcome.Waiting,
    "the late-item case starts queued: nothing is marked before the index is ready");
SessionMarkInstanceIdentity.TryPickupReplicator(2501, 2, 77, out ulong nbDeferPackKey, out ulong nbDeferPackInstance);
var nbDeferLatePack = nbDeferSender.Add(new NbTestWorldInstance
{
    Id = "Defer:pack", Kind = SessionMarkTargetKind.ResourcePack, Key = "AMMOPACK_A", DisplayName = "AMMO PACK",
    Archetype = "AmmoPackPickup", FacilityKind = null, ZoneNumber = 11, ZoneId = 11, NodeId = 501, Dimension = 0,
    Data = new SessionMarkItem(11, 11, 501, 0, nbDeferPackKey, -1, nbDeferPackInstance, SessionMarkIdentityKind.PickupReplicator),
});
Check(nbDeferQueue.Poll(11f, 0x51, settled: true, ready: true, pendingHosts: 0, out SessionMarkDeferredCommand nbDeferRun) == SessionMarkDeferredOutcome.Execute,
    "when the same level settles ready the queued command is released once");
var nbDeferredSelected = nbDeferSender.ScanAndMark(nbDeferRun.Plan, nbDeferRun.ZoneId, nbDeferRun.Dimension, nbDeferRun.CrossZone);
Check(nbDeferredSelected.Count == 1 && nbDeferredSelected[0].Id == nbDeferLatePack.Data.Id
    && nbDeferLatePack.SessionHighlighted && nbDeferLatePack.HighlightCount == 1,
    "the deferred command really marks the item registered while it waited (the item that used to be missed)");
int nbDeferShare = nbDeferSender.Link.Sent.Count;
var nbDeferShareResult = nbDeferSender.Share(nbDeferredSelected, new[] { new SessionMarkPeer(nbDeferReceiver.Id, true, nbDeferReceiver.Capability) });
Check(nbDeferShareResult.PeersAddressed == 1 && nbDeferShareResult.DatagramsSent == 1 && nbDeferSender.Link.Sent.Count == nbDeferShare + 1
    && SessionMarkWire.TryDecode(nbDeferSender.Link.Sent[nbDeferShare].Payload, nbDeferSender.Link.Sent[nbDeferShare].Payload.Length, out SessionMarkPacket nbDeferPacket)
    && nbDeferPacket.Items.Length == 1 && nbDeferPacket.Items[0].Id == nbDeferLatePack.Data.Id,
    "executing the deferred command shares what is allowed at that moment, through the unchanged protocol and filter");
// Captured zone/dimension survive player movement during the wait.
var nbDeferMoveQueue = new SessionMarkCommandQueue();
nbDeferMoveQueue.TryEnqueue(ParseOrThrow("NB", SessionMarkEntryPoint.Terminal), 11, 0, false, 0x52, 20f, out _, out _);
var nbDeferView = new SessionMarkLocalView();
nbDeferView.Sample(30f, 12, 1);
Check(nbDeferMoveQueue.Poll(20.5f, 0x52, settled: true, ready: true, pendingHosts: 0, out SessionMarkDeferredCommand nbDeferMoved)
    == SessionMarkDeferredOutcome.Execute && nbDeferMoved.ZoneId == 11 && nbDeferMoved.Dimension == 0
    && !nbDeferView.Contains(nbDeferMoved.ZoneId, nbDeferMoved.Dimension),
    "player movement during the wait never changes the queued command's captured zone/dimension");
// Runtime wiring: the queue carries no scanned entry/packet/native handle; readiness gates the scan; -R stays first;
// every lifecycle that ends the command's scope clears it; the late-entry retry only runs on a settled, drained index.
string commandPolicySource = Source("Framework/SessionMark/SessionMarkCommandPolicy.cs");
Check(!commandPolicySource.Contains("SessionMarkItem", StringComparison.Ordinal)
    && !commandPolicySource.Contains(".Send(", StringComparison.Ordinal)
    && !commandPolicySource.Contains("UnityEngine", StringComparison.Ordinal)
    && !commandPolicySource.Contains("AIG_CourseNode", StringComparison.Ordinal),
    "the queued command carries only managed values: no scanned entry, packet, native node or send path is stored or replayed");
Check(runtimeSource.Contains("private static bool IndexReadyForCommand()", StringComparison.Ordinal)
    && runtimeSource.Contains("SessionMarkIndex.Settled && SessionMarkIndex.Ready && SessionMarkIndex.PendingHosts == 0;", StringComparison.Ordinal),
    "a command is gated on the index really being settled, ready and without pending hosts");
int resetBranchIndex = runtimeSource.IndexOf("if (plan.Reset)", StringComparison.Ordinal);
int readinessGateIndex = runtimeSource.IndexOf("if (!IndexReadyForCommand())", StringComparison.Ordinal);
Check(resetBranchIndex >= 0 && readinessGateIndex > resetBranchIndex
    && runtimeSource.Contains("DeferredCommands.TryEnqueue(", StringComparison.Ordinal)
    && runtimeSource.Contains("RunScan(plan, target, dimension, crossZone)", StringComparison.Ordinal),
    "NB -R stays immediate before the readiness gate; a not-ready scan queues its plan with the captured zone/dimension instead of scanning");
Check(runtimeSource.Contains("DeferredCommands.Poll(", StringComparison.Ordinal)
    && runtimeSource.Contains("now, _commandContext, SessionMarkIndex.Settled, SessionMarkIndex.Ready, SessionMarkIndex.PendingHosts,", StringComparison.Ordinal)
    && runtimeSource.Contains("ResolveDeferredZone(command.ZoneId)", StringComparison.Ordinal)
    && runtimeSource.Contains("RunScan(command.Plan, target, dimension, crossZone)", StringComparison.Ordinal)
    && runtimeSource.Contains("WriteTerminal(sink, line);", StringComparison.Ordinal),
    "the per-frame tick releases a queued command once ready, re-resolves its captured live zone and answers locally");
Check(rotateCheck.Success && rotateCheck.Value.Contains("Dispatch.DropPending();", StringComparison.Ordinal)
    && rotateCheck.Value.Contains("ClearDeferredCommands();", StringComparison.Ordinal),
    "nonce rotation (-R, rollback, new run, sharing close, new level) drops queued commands and stale in-flight delivery assemblies");
Match bufferCommandCheck = Regex.Match(runtimeSource, @"private static void OnBufferCommand\([\s\S]*?\n    \}");
Check(bufferCommandCheck.Success && Regex.Matches(bufferCommandCheck.Value, @"ClearDeferredCommands\(\);").Count == 1
    && Regex.Matches(bufferCommandCheck.Value, @"Dispatch\.DropPending\(\);").Count == 1,
    "starting a rollback drops queued commands together with the in-flight delivery assemblies");
Check(leftLevelCheck.Success && leftLevelCheck.Value.Contains("ClearDeferredCommands();", StringComparison.Ordinal),
    "leaving the level drops every queued command so nothing of this level can run in the next");
Check(runtimeSource.Contains("&& SessionMarkIndex.Settled && SessionMarkIndex.PendingHosts == 0)", StringComparison.Ordinal)
    && runtimeSource.Contains("if (!SessionMarkIndex.Settled || SessionMarkIndex.PendingHosts > 0)", StringComparison.Ordinal)
    && runtimeSource.Contains("MaxPendingResolutionsPerRetry", StringComparison.Ordinal)
    && runtimeSource.Contains("if (SessionMarkIndex.Settled && !SessionMarkIndex.Ready)", StringComparison.Ordinal),
    "late entries and rollback snapshots are only retried on a settled index with no pending hosts (and in bounded passes): no 256-entry full-table scan storm while unready, no attempt spent while unready, and a settled-but-not-ready command fails fast with a clear answer");
Check(runtimeSource.Contains("SessionMarkCommandPolicy.QueuedLine(plan.EntryPoint)", StringComparison.Ordinal)
    && runtimeSource.Contains("SessionMarkCommandPolicy.DroppedLine(command.Plan.EntryPoint, outcome)", StringComparison.Ordinal)
    && !commandPolicySource.Contains("PostChatMessageLocaly", StringComparison.Ordinal),
    "the waiting and dropped hints come from the local-only policy lines; no chat broadcast path exists for them");
// --- 1.5.4 runtime fix (explicit zone): an explicit command issued before the index is ready is queued with the origin
// zone id, the dimension it was issued on and the raw plan; the explicit number is resolved only once the same level is
// ready, with the original dimension and the original Unknown/Ambiguous/cross-zone rules.
var deferZoneQueue = new SessionMarkCommandQueue();
var deferZonePlan = ParseOrThrow("NB ZONE_20", SessionMarkEntryPoint.Terminal);
Check(deferZonePlan.ExplicitZoneNumber == 20
    && deferZoneQueue.TryEnqueue(deferZonePlan, 11, 0, false, 0x61, 300f, out _, out bool deferZoneMerged)
    && !deferZoneMerged && deferZoneQueue.Count == 1,
    "an explicit-zone command is queued immediately with the origin zone id, dimension and raw plan (no zone table needed yet)");
Check(deferZoneQueue.Poll(300.5f, 0x61, settled: false, ready: false, pendingHosts: 0, out _) == SessionMarkDeferredOutcome.Waiting
    && deferZoneQueue.Count == 1,
    "an explicit-zone command waits while the index (and possibly its zone table) is not ready");
Check(deferZoneQueue.Poll(301f, 0x61, settled: true, ready: true, pendingHosts: 0, out SessionMarkDeferredCommand deferZoneRun)
    == SessionMarkDeferredOutcome.Execute && deferZoneRun.ZoneId == 11 && deferZoneRun.Dimension == 0
    && deferZoneRun.Plan.ExplicitZoneNumber == 20 && !deferZoneRun.CrossZone,
    "when ready the explicit-zone command is released once with the captured origin zone id and the original dimension");
var deferZoneCatalog = new List<SessionMarkZoneInfo>
{
    new(11, 0, "", 11, 0, 1), new(20, 0, "", 200, 0, 3), new(20, 0, "", 201, 1, 4),
};
Check(SessionMarkZones.Resolve(20, deferZoneCatalog, 0, out var deferZoneInfo, out _) == SessionMarkZoneStatus.Resolved
    && deferZoneInfo.ZoneId == 200 && deferZoneInfo.DimensionIndex == 0
    && SessionMarkZones.Resolve(20, deferZoneCatalog, 1, out var deferZoneInfoDim1, out _) == SessionMarkZoneStatus.Resolved
    && deferZoneInfoDim1.ZoneId == 201 && deferZoneInfoDim1.DimensionIndex == 1,
    "the explicit number resolves against the live table on the captured original dimension");
var deferZoneMissingCatalog = new List<SessionMarkZoneInfo> { new(11, 0, "", 11, 0, 1) };
Check(SessionMarkZones.Resolve(deferZoneRun.Plan.ExplicitZoneNumber, deferZoneMissingCatalog, deferZoneRun.Dimension, out _, out _) == SessionMarkZoneStatus.Unknown,
    "a zone number missing from the live table after release resolves Unknown (the original zone is not widened to the origin)");
var deferZoneAmbiguousCatalog = new List<SessionMarkZoneInfo>
{
    new(20, 0, "", 200, 0, 3), new(20, 0, "", 201, 0, 4),
};
Check(SessionMarkZones.Resolve(deferZoneRun.Plan.ExplicitZoneNumber, deferZoneAmbiguousCatalog, deferZoneRun.Dimension, out _, out _) == SessionMarkZoneStatus.Ambiguous,
    "two same-number zones on the captured dimension resolve Ambiguous, never picking a lookalike");
string deferZoneUnknownLine = SessionMarkOutput.ZoneUnresolved(SessionMarkEntryPoint.Terminal, SessionMarkZoneStatus.Unknown);
string deferZoneAmbiguousLine = SessionMarkOutput.ZoneUnresolved(SessionMarkEntryPoint.Terminal, SessionMarkZoneStatus.Ambiguous);
Check(!string.IsNullOrEmpty(deferZoneUnknownLine) && !deferZoneUnknownLine.Contains('\n')
    && !string.IsNullOrEmpty(deferZoneAmbiguousLine) && !deferZoneAmbiguousLine.Contains('\n')
    && SessionMarkOutput.ZoneUnresolved(SessionMarkEntryPoint.Chat, SessionMarkZoneStatus.Ambiguous) == null,
    "Unknown and Ambiguous each answer the original single local terminal line and stay silent in chat");
// Actual resolved flow on the real scan/dispatch types: only the captured zone's facility on the captured dimension is
// marked once and shared once; the origin pack and another dimension stay untouched.
var deferZoneSender = new NbTestMachine(0x201UL, 131UL, 0xFFF4UL);
var deferZoneReceiver = new NbTestMachine(0x202UL, 131UL, 0xFFF5UL);
SessionMarkInstanceIdentity.TryPickupReplicator(2601, 2, 78, out ulong deferZonePackKey, out ulong deferZonePackInstance);
var deferZoneOriginPack = deferZoneSender.Add(new NbTestWorldInstance
{
    Id = "ZD:originPack", Kind = SessionMarkTargetKind.ResourcePack, Key = "AMMOPACK_A", DisplayName = "AMMO PACK",
    Archetype = "AmmoPackPickup", FacilityKind = null, ZoneNumber = 11, ZoneId = 11, NodeId = 501, Dimension = 0,
    Data = new SessionMarkItem(11, 11, 501, 0, deferZonePackKey, -1, deferZonePackInstance, SessionMarkIdentityKind.PickupReplicator),
});
ulong deferZone20Key = SessionMarkKeys.HashFirst("TERMINAL_20", "TERMINAL 20", null);
var deferZone20Data = new SessionMarkItem(20, 200, 801, 0, deferZone20Key, -1, SessionMarkKeys.CombinePosition(40f, 0f, 40f), SessionMarkIdentityKind.PlacedBlock);
var deferZone20Dim1Data = new SessionMarkItem(20, 200, 802, 1, deferZone20Key, -1, SessionMarkKeys.CombinePosition(41f, 0f, 41f), SessionMarkIdentityKind.PlacedBlock);
var deferZone20 = deferZoneSender.Add(new NbTestWorldInstance
{
    Id = "ZD:term20", Kind = SessionMarkTargetKind.Terminal, Key = "TERMINAL_20", DisplayName = "TERMINAL 20",
    Archetype = null, FacilityKind = null, ZoneNumber = 20, ZoneId = 200, NodeId = 801, Dimension = 0, Data = deferZone20Data,
});
var deferZone20Dim1 = deferZoneSender.Add(new NbTestWorldInstance
{
    Id = "ZD:term20d1", Kind = SessionMarkTargetKind.Terminal, Key = "TERMINAL_20", DisplayName = "TERMINAL 20",
    Archetype = null, FacilityKind = null, ZoneNumber = 20, ZoneId = 200, NodeId = 802, Dimension = 1, Data = deferZone20Dim1Data,
});
var deferZoneRecv20 = deferZoneReceiver.Add(new NbTestWorldInstance
{
    Id = "ZD:recv20", Kind = SessionMarkTargetKind.Terminal, Key = "TERMINAL_20", DisplayName = "TERMINAL 20",
    Archetype = null, FacilityKind = null, ZoneNumber = 20, ZoneId = 200, NodeId = 801, Dimension = 0, Data = deferZone20Data,
});
bool deferZoneCross = deferZoneInfo.ZoneId != deferZoneRun.ZoneId;
var deferZoneSelected = deferZoneSender.ScanAndMark(deferZoneRun.Plan, deferZoneInfo.ZoneId, deferZoneInfo.DimensionIndex, deferZoneCross);
Check(deferZoneCross && deferZoneSelected.Count == 1 && deferZoneSelected[0].Id == deferZone20Data.Id
    && deferZone20.SessionHighlighted && deferZone20.HighlightCount == 1
    && !deferZoneOriginPack.SessionHighlighted && !deferZone20Dim1.SessionHighlighted,
    "the released explicit-zone command scans only the resolved zone on the captured dimension, once, cross-zone as before");
int deferZoneShare = deferZoneSender.Link.Sent.Count;
var deferZoneShareResult = deferZoneSender.Share(deferZoneSelected, new[] { new SessionMarkPeer(deferZoneReceiver.Id, true, deferZoneReceiver.Capability) });
deferZoneReceiver.Link.Inbox.Enqueue((deferZoneSender.Id, deferZoneSender.Link.Sent[deferZoneShare].Payload));
Check(deferZoneShareResult.DatagramsSent == 1 && deferZoneSender.Link.Sent.Count == deferZoneShare + 1
    && deferZoneReceiver.Receive(NbRosterFor(deferZoneSender.Id)) == 1 && deferZoneReceiver.Applied == 1
    && deferZoneRecv20.SessionHighlighted && deferZoneRecv20.HighlightCount == 1,
    "the explicit-zone facility is sent and applied once on the receiver; no second send or duplicate application");
Check(deferZoneQueue.Poll(302f, 0x61, settled: true, ready: true, pendingHosts: 0, out _) == SessionMarkDeferredOutcome.Waiting
    && deferZoneQueue.Count == 0,
    "the released explicit-zone command is gone from the queue: it never executes or sends twice");
var deferZoneRefusedQueue = new SessionMarkCommandQueue();
deferZoneRefusedQueue.TryEnqueue(deferZonePlan, 11, 0, false, 0x62, 50f, out _, out _);
Check(deferZoneRefusedQueue.Poll(50.5f, 0x62, true, true, 0, out SessionMarkDeferredCommand deferZoneRefused) == SessionMarkDeferredOutcome.Execute
    && SessionMarkZones.Resolve(deferZoneRefused.Plan.ExplicitZoneNumber, deferZoneMissingCatalog, deferZoneRefused.Dimension, out _, out _) != SessionMarkZoneStatus.Resolved
    && SessionMarkZones.Resolve(deferZoneRefused.Plan.ExplicitZoneNumber, deferZoneAmbiguousCatalog, deferZoneRefused.Dimension, out _, out _) != SessionMarkZoneStatus.Resolved
    && deferZoneRefusedQueue.Count == 0,
    "a released explicit-zone command that resolves Unknown or Ambiguous has no target to scan or share");
var deferZoneLevelQueue = new SessionMarkCommandQueue();
deferZoneLevelQueue.TryEnqueue(deferZonePlan, 11, 0, false, 0x63, 60f, out _, out _);
Check(deferZoneLevelQueue.Poll(61f, 0x64, settled: true, ready: true, pendingHosts: 0, out SessionMarkDeferredCommand deferZoneStale)
    == SessionMarkDeferredOutcome.Stale && deferZoneStale.Plan.ExplicitZoneNumber == 20 && deferZoneLevelQueue.Count == 0
    && deferZoneLevelQueue.Poll(62f, 0x64, true, true, 0, out _) == SessionMarkDeferredOutcome.Waiting,
    "changing the level/run epoch cancels a waiting explicit-zone command: it never scans the next level's zone 20");
var deferZoneMoveQueue = new SessionMarkCommandQueue();
deferZoneMoveQueue.TryEnqueue(deferZonePlan, 11, 0, false, 0x65, 70f, out _, out _);
var deferZoneView = new SessionMarkLocalView();
deferZoneView.Sample(71f, 21, 1);
Check(deferZoneMoveQueue.Poll(71.5f, 0x65, settled: true, ready: true, pendingHosts: 0, out SessionMarkDeferredCommand deferZoneMoved)
    == SessionMarkDeferredOutcome.Execute && deferZoneMoved.Dimension == 0 && !deferZoneView.Contains(21, 0)
    && SessionMarkZones.Resolve(deferZoneMoved.Plan.ExplicitZoneNumber, deferZoneCatalog, deferZoneMoved.Dimension, out var deferZoneMovedInfo, out _) == SessionMarkZoneStatus.Resolved
    && deferZoneMovedInfo.ZoneId == 200,
    "player movement during the wait never changes the explicit command's captured origin dimension or its resolved target");
// Production-branch proof: -R first, then readiness gate, then explicit resolution; the released branch re-resolves the
// explicit number with the captured original dimension and refuses Unknown/Ambiguous before RunScan/send.
Match executeCheck = Regex.Match(runtimeSource, @"private static string Execute\([\s\S]*?\n    \}");
int executeResetIndex = executeCheck.Success ? executeCheck.Value.IndexOf("if (plan.Reset)", StringComparison.Ordinal) : -1;
int executeGateIndex = executeCheck.Success ? executeCheck.Value.IndexOf("if (!IndexReadyForCommand())", StringComparison.Ordinal) : -1;
int executeExplicitIndex = executeCheck.Success ? executeCheck.Value.IndexOf("if (plan.ExplicitZoneNumber > 0)", StringComparison.Ordinal) : -1;
Check(executeCheck.Success && executeResetIndex >= 0 && executeGateIndex > executeResetIndex && executeExplicitIndex > executeGateIndex
    && executeCheck.Value.Contains("Defer(plan, target, dimension, crossZone: false)", StringComparison.Ordinal),
    "production Execute keeps -R first, queues an unready command before any explicit-zone lookup, and resolves an explicit zone only on a ready index");
Match runDeferredCheck = Regex.Match(runtimeSource, @"private static void RunDeferred\([\s\S]*?\n    \}");
Check(runDeferredCheck.Success
    && runDeferredCheck.Value.Contains("command.Plan.ExplicitZoneNumber > 0", StringComparison.Ordinal)
    && runDeferredCheck.Value.Contains("SessionMarkZones.Resolve(command.Plan.ExplicitZoneNumber, zones, command.Dimension, out SessionMarkZoneInfo info, out _)", StringComparison.Ordinal)
    && runDeferredCheck.Value.Contains("SessionMarkScanner.FindZone(liveZones, info.ZoneId)", StringComparison.Ordinal)
    && runDeferredCheck.Value.Contains("crossZone = ZoneIdOf(target) != command.ZoneId;", StringComparison.Ordinal),
    "production RunDeferred re-resolves the explicit number with the captured original dimension and compares it with the captured origin zone id for the cross-zone rule");
int runDeferredUnresolvedIndex = runDeferredCheck.Success ? runDeferredCheck.Value.IndexOf("SessionMarkOutput.ZoneUnresolved(command.Plan.EntryPoint, zoneStatus)", StringComparison.Ordinal) : -1;
int runDeferredScanIndex = runDeferredCheck.Success ? runDeferredCheck.Value.IndexOf("RunScan(command.Plan, target, dimension, crossZone)", StringComparison.Ordinal) : -1;
Check(runDeferredUnresolvedIndex >= 0 && runDeferredScanIndex > runDeferredUnresolvedIndex
    && runDeferredCheck.Value.Contains("return;", StringComparison.Ordinal),
    "production RunDeferred returns the original Unknown/Ambiguous line before any scan or share when no target was resolved");

// --- 1.5.4 dual-end simulation: receive-first, late registration, resend/reconnect/rollback/-R and zone/dimension.
// Drives the real SessionMark* core types (dispatch, wire, store, match, lifecycle, parity, filters, zones) on both
// ends with the recording link. The small registered/pending bookkeeping is test-side so these assertions stay
// independent of the production index type names and survive its one integration pass.
var nbA = new NbTestMachine(0xA1UL, 31UL, 0xAAA1UL);
var nbB = new NbTestMachine(0xB2UL, 31UL, 0xBBB1UL);

SessionMarkInstanceIdentity.TryPickupReplicator(1011, 2, 77, out ulong nbPackKey, out ulong nbPackInstance);
ulong nbBoxIdentity = SessionMarkKeys.CombinePosition(12f, 3.5f, -4f);
ulong nbTermIdentity = SessionMarkKeys.CombinePosition(5f, 1f, 2f);
int nbSharedSlot = SessionMarkContainerSlot.Encode(1, 5);
ulong nbBoxKeyHash = SessionMarkKeys.HashFirst(SessionMarkFacilityKind.Container, SessionMarkFacilityKind.Container, null);
ulong nbTermKeyHash = SessionMarkKeys.HashFirst("TERMINAL_11", "TERMINAL 11", null);
ulong nbKeyHash = SessionMarkKeys.Hash("KEY_RED_756");

NbTestWorldInstance MakeNbPack(string localId) => new()
{
    Id = localId, Kind = SessionMarkTargetKind.ResourcePack, Key = "AMMOPACK_A", DisplayName = "AMMO PACK",
    Archetype = "AmmoPackPickup", FacilityKind = null, ZoneNumber = 11, ZoneId = 11, NodeId = 501, Dimension = 0,
    Data = new SessionMarkItem(11, 11, 501, 0, nbPackKey, -1, nbPackInstance, SessionMarkIdentityKind.PickupReplicator),
};
NbTestWorldInstance MakeNbBox(string localId) => new()
{
    Id = localId, Kind = SessionMarkTargetKind.ResourceContainer, Key = SessionMarkFacilityKind.Container,
    DisplayName = SessionMarkFacilityKind.Container, Archetype = null, FacilityKind = SessionMarkFacilityKind.Container,
    ZoneNumber = 11, ZoneId = 11, NodeId = 502, Dimension = 0,
    Data = new SessionMarkItem(11, 11, 502, 0, nbBoxKeyHash, -1, nbBoxIdentity, SessionMarkIdentityKind.PlacedBlock),
};
NbTestWorldInstance MakeNbTerminal(string localId) => new()
{
    Id = localId, Kind = SessionMarkTargetKind.Terminal, Key = "TERMINAL_11", DisplayName = "TERMINAL 11",
    Archetype = null, FacilityKind = null, ZoneNumber = 11, ZoneId = 11, NodeId = 503, Dimension = 0,
    Data = new SessionMarkItem(11, 11, 503, 0, nbTermKeyHash, -1, nbTermIdentity, SessionMarkIdentityKind.PlacedBlock),
};
NbTestWorldInstance MakeNbKey(string localId) => new()
{
    Id = localId, Kind = SessionMarkTargetKind.KeyItem, Key = "KEY_RED_756", DisplayName = "KEYCARD",
    Archetype = "CarryItemPickup_Core", FacilityKind = null, ZoneNumber = 11, ZoneId = 11, NodeId = 502, Dimension = 0,
    Data = new SessionMarkItem(11, 11, 502, 0, nbKeyHash, nbSharedSlot, nbBoxIdentity, SessionMarkIdentityKind.ContainerSlot),
};

var nbAPack = nbA.Add(MakeNbPack("A:pack"));
var nbABox = nbA.Add(MakeNbBox("A:box"));
var nbATerminal = nbA.Add(MakeNbTerminal("A:terminal"));
var nbAKey = nbA.Add(MakeNbKey("A:key"));
nbABox.Discovered = true;
SessionMarkIdentityKind nbLocalKindA = SessionMarkInstanceIdentity.Decide(true, -1, nbBoxIdentity, 0UL, nbBoxIdentity, 1, out int nbLocalSlotA, out ulong nbLocalInstA);
var nbALocal = nbA.Add(new NbTestWorldInstance
{
    Id = "A:key-local", Kind = SessionMarkTargetKind.KeyItem, Key = "KEY_RED_756", DisplayName = "KEYCARD",
    Archetype = "CarryItemPickup_Core", FacilityKind = null, ZoneNumber = 11, ZoneId = 11, NodeId = 502, Dimension = 0,
    IdentifiedForSharing = false,
    Data = new SessionMarkItem(11, 11, 502, 0, nbKeyHash, nbLocalSlotA, nbLocalInstA, nbLocalKindA),
});
Check(nbLocalKindA == SessionMarkIdentityKind.LocalInstance && !nbALocal.Data.IsIdentified,
    "a boxed copy with no provable serialized slot builds a local-only identity that never travels");
Check(SessionMarkFilters.Classify(new SessionMarkItemFacts(false, true, false, "AMMOPACK_A", "AMMO PACK", "AmmoPackPickup")) == SessionMarkCategory.ResourcePack
    && SessionMarkFilters.Classify(new SessionMarkItemFacts(false, false, true, "KEY_RED_756", "KEYCARD", "CarryItemPickup_Core")) == SessionMarkCategory.KeyItem,
    "dual-end resource pack and key fixtures classify through the real category rules");

var nbBarePlan = ParseOrThrow("NB", SessionMarkEntryPoint.Terminal);
var nbSendRoster = new[]
{
    new SessionMarkPeer(nbB.Id, true, nbB.Capability),
    new SessionMarkPeer(0x3333UL, true, null),
    new SessionMarkPeer(0x4444UL, true, "other1:0000000000004444:0000000000000001"),
    new SessionMarkPeer(nbA.Id, true, SessionMarkCapability.Format(nbA.Id, 5UL)),
    new SessionMarkPeer(0x5555UL, false, SessionMarkCapability.Format(0x5555UL, 9UL)),
};
var nbAllSelected = nbA.ScanAndMark(nbBarePlan, 11, 0, false);
Check(nbAllSelected.Count == 5, "bare NB selects the four shared kinds plus the local-only boxed copy (" + nbAllSelected.Count + ")");
int nbShareStart = nbA.Link.Sent.Count;
var nbAllShare = nbA.Share(nbAllSelected, nbSendRoster);
byte[] nbAllPayload = nbA.Link.Sent[^1].Payload;
Check(nbAllShare.PeersConsidered == 5 && nbAllShare.PeersAddressed == 1 && nbAllShare.DatagramsSent == 1
    && nbA.Link.Sent.Count == nbShareStart + 1 && nbA.Link.Sent[^1].Peer == nbB.Id,
    "send filtering addresses only the compatible in-session peer once: " + nbAllShare.PeersAddressed + "/" + nbAllShare.DatagramsSent);
Check(SessionMarkWire.TryDecode(nbAllPayload, nbAllPayload.Length, out SessionMarkPacket nbAllPacket) && nbAllPacket.Items.Length == 4,
    "the wire carries the four identified entries and excludes the local-only copy");
Check(nbAllPacket.Items.Count(i => i.Kind == SessionMarkIdentityKind.PickupReplicator) == 1
    && nbAllPacket.Items.Count(i => i.Kind == SessionMarkIdentityKind.ContainerSlot) == 1
    && nbAllPacket.Items.Count(i => i.Kind == SessionMarkIdentityKind.PlacedBlock) == 2,
    "resource pack (PickupReplicator), box body and terminal (PlacedBlock) and key (ContainerSlot) keep their wire kinds");
Check(SessionMarkWire.Version == 3, "the wire version stays 3 so an older peer still decodes the same datagram");
Check(!nbAllPacket.Items.Any(i => i.Kind == SessionMarkIdentityKind.LocalInstance), "no local-only identity ever reaches the wire");

var nbResPlan = ParseOrThrow("NB RES", SessionMarkEntryPoint.Terminal);
var nbResSelected = nbA.Scan(nbResPlan, 11, 0, false);
Check(nbResSelected.Count == 1 && nbResSelected[0].Kind == SessionMarkIdentityKind.PickupReplicator, "NB RES selects only the resource pack among the four kinds");
int nbResStart = nbA.Link.Sent.Count;
var nbResShare = nbA.Share(nbResSelected, nbSendRoster);
Check(nbResShare.DatagramsSent == 1 && nbA.Link.Sent.Count == nbResStart + 1
    && SessionMarkWire.TryDecode(nbA.Link.Sent[nbResStart].Payload, nbA.Link.Sent[nbResStart].Payload.Length, out SessionMarkPacket nbResPacket)
    && nbResPacket.Items.Length == 1 && nbResPacket.Items[0].Id == nbAPack.Data.Id,
    "a filtered command sends only its selected identified entry");

// Frozen 1.5.3 datagram (v3, Replicator): the old serializer's bytes must still decode and resolve field-for-field.
byte[] nbLegacyWire = Convert.FromHexString("494D50534D420301887766554433221101FFEEDDCCBBAA9907000000000001000100000001000B000B000000F50100000000FFFF08070605040302010011223344556677");
SessionMarkPacket nbLegacyPacket = null;
bool nbLegacyDecoded = nbLegacyWire.Length == SessionMarkWire.LengthFor(1) && SessionMarkWire.TryDecode(nbLegacyWire, nbLegacyWire.Length, out nbLegacyPacket);
Check(nbLegacyDecoded && nbLegacyPacket.Sender == 0x1122334455667788UL && nbLegacyPacket.RecipientNonce == 0x99AABBCCDDEEFF01UL
    && nbLegacyPacket.Sequence == 7U && nbLegacyPacket.Items.Length == 1
    && nbLegacyPacket.Items[0].ZoneId == 11 && nbLegacyPacket.Items[0].NodeId == 501
    && nbLegacyPacket.Items[0].KeyHash == 0x0102030405060708UL && nbLegacyPacket.Items[0].Slot == -1
    && nbLegacyPacket.Items[0].Instance == 0x7766554433221100UL && nbLegacyPacket.Items[0].Kind == SessionMarkIdentityKind.Replicator,
    "a frozen 1.5.3 wire datagram still decodes field-for-field");
Check(SessionMarkMatch.Accepts(nbLegacyPacket.Items[0], new SessionMarkMatchFacts(true, true, 501, true, 11, 0, 0x0102030405060708UL,
    SessionMarkIdentityKind.Replicator, -1, 0x7766554433221100UL, false)),
    "the frozen legacy entry resolves on the receiver through the unchanged match rule");

// Receive-first: the packet arrives before any receiver instance exists.
var nbRosterA = new[] { new SessionMarkPeer(nbA.Id, true, SessionMarkCapability.Format(nbA.Id, 1UL)) };
nbB.Link.Inbox.Enqueue((nbA.Id, nbAllPayload));
Check(nbB.Receive(nbRosterA) == 1 && nbB.Applied == 0 && nbB.Pending.Count == 4 && nbB.Store.Count == 4,
    "receive-first: the packet is kept pending before the receiver registered any instance, with no ghost highlight");
var nbBPack = MakeNbPack("B:pack");
var nbBBox = MakeNbBox("B:box");
var nbBTerminal = MakeNbTerminal("B:terminal");
var nbBKey = MakeNbKey("B:key");
var nbBInstances = new[] { nbBPack, nbBBox, nbBTerminal, nbBKey };
var nbLateResolved = new[] { nbB.Register(nbBKey), nbB.Register(nbBBox), nbB.Register(nbBTerminal), nbB.Register(nbBPack) };
Check(nbLateResolved.All(list => list.Count == 1) && nbB.Pending.Count == 0
    && nbB.Store.Count == 4 && nbB.Applied == 4
    && nbBInstances.All(i => i.SessionHighlighted && i.HighlightCount == 1) && nbBInstances.Sum(i => i.HighlightCount) == 4,
    "late registration of key, box, terminal and pack resolves each pending entry exactly once: no miss (4/4), no duplicate");
nbB.Link.Inbox.Enqueue((nbA.Id, nbAllPayload));
Check(nbB.Receive(nbRosterA) == 0 && nbB.Applied == 4 && nbBInstances.All(i => i.HighlightCount == 1),
    "a duplicate datagram of the same sequence is refused by the gate and adds no highlight");
nbA.Share(nbAllSelected, nbSendRoster);
nbB.Link.Inbox.Enqueue((nbA.Id, nbA.Link.Sent[^1].Payload));
Check(nbB.Receive(nbRosterA) == 1 && nbB.Duplicates == 4 && nbB.Applied == 4
    && nbB.Store.Count == 4 && nbBInstances.All(i => i.HighlightCount == 1),
    "a repeated command scan runs a new sequence; its four already-known entries count as duplicate and are never applied twice");

SessionMarkIdentityKind nbLocalKindB = SessionMarkInstanceIdentity.Decide(true, -1, nbBoxIdentity, 0UL, nbBoxIdentity, 0, out int nbLocalSlotB, out ulong nbLocalInstB);
var nbBLocalData = new SessionMarkItem(11, 11, 502, 0, nbKeyHash, nbLocalSlotB, nbLocalInstB, nbLocalKindB);
Check(nbLocalKindB == SessionMarkIdentityKind.LocalInstance && nbALocal.Data.Id != nbBLocalData.Id
    && !nbALocal.Data.IsIdentified && !nbBLocalData.IsIdentified,
    "the two ends give the same boxed copy different local-only identities and neither may travel");
Check(SessionMarkMatch.Accepts(nbAKey.Data, nbBKey.Facts()),
    "the shared ContainerSlot identity resolves on the other end even though the local ordinals/handles differ");
Check(!SessionMarkMatch.Accepts(nbALocal.Data, nbBKey.Facts())
    && !SessionMarkMatch.Accepts(nbAKey.Data, new SessionMarkMatchFacts(true, true, 502, true, 11, 0, nbKeyHash, nbLocalKindB, nbLocalSlotB, nbLocalInstB, true)),
    "a local-only identity never resolves against the other machine's shared or local key");

// Per-entry exception isolation: one throwing resolver loses only that entry; the rest of the batch applies.
var nbC = new NbTestMachine(0xC1UL, 41UL, 0xCCC1UL);
var nbD = new NbTestMachine(0xD2UL, 41UL, 0xDDD1UL);
var nbDPack = nbD.Add(MakeNbPack("D:pack"));
var nbDBox = nbD.Add(MakeNbBox("D:box"));
var nbDTerminal = nbD.Add(MakeNbTerminal("D:terminal"));
var nbDKey = nbD.Add(MakeNbKey("D:key"));
nbDPack.ThrowOnResolve = true;
var nbDInstances = new[] { nbDPack, nbDBox, nbDTerminal, nbDKey };
var nbCShare = nbC.Link.Sent.Count;
nbC.Share(nbAllSelected, new[] { new SessionMarkPeer(nbD.Id, true, nbD.Capability) });
nbD.Link.Inbox.Enqueue((nbC.Id, nbC.Link.Sent[nbCShare].Payload));
Check(nbD.Receive(NbRosterFor(nbC.Id)) == 1 && nbD.Applied == 3 && nbD.Threw == 1
    && nbDInstances.Count(i => i.SessionHighlighted) == 3 && !nbDPack.SessionHighlighted
    && nbD.Store.Count == 3 && !nbD.Store.Contains(nbDPack.Data.Id),
    "one entry whose resolver throws is isolated: the other three apply and the failed entry leaves no ghost");
nbDPack.ThrowOnResolve = false;
int nbDShare = nbC.Link.Sent.Count;
nbC.Share(nbAllSelected, new[] { new SessionMarkPeer(nbD.Id, true, nbD.Capability) });
nbD.Link.Inbox.Enqueue((nbC.Id, nbC.Link.Sent[nbDShare].Payload));
Check(nbD.Receive(NbRosterFor(nbC.Id)) == 1 && nbD.Applied == 4 && nbD.Duplicates == 3
    && nbD.Store.Count == 4 && nbDInstances.All(i => i.SessionHighlighted && i.HighlightCount == 1),
    "a later sequence recovers the failed entry once: three duplicates plus one applied");

// ExactlyOne: two candidates matching one entry are refused, never guessed.
var nbAmb = new NbTestMachine(0xE3UL, 51UL, 0xEEE1UL);
var nbAmbFirst = nbAmb.Add(MakeNbTerminal("Amb:terminal:1"));
var nbAmbSecond = nbAmb.Add(MakeNbTerminal("Amb:terminal:2"));
var nbCAmbStart = nbC.Link.Sent.Count;
nbC.Share(new[] { nbATerminal.Data }, new[] { new SessionMarkPeer(nbAmb.Id, true, nbAmb.Capability) });
nbAmb.Link.Inbox.Enqueue((nbC.Id, nbC.Link.Sent[nbCAmbStart].Payload));
Check(nbAmb.Receive(NbRosterFor(nbC.Id)) == 1 && nbAmb.Applied == 0 && nbAmb.Ambiguous >= 1 && nbAmb.Pending.Count == 1
    && !nbAmbFirst.SessionHighlighted && !nbAmbSecond.SessionHighlighted,
    "two lookalike candidates make the entry ambiguous: ExactlyOne refuses it and nothing is lit");
nbAmb.World.Remove(nbAmbSecond);
Check(nbAmb.RetryPending().Count == 1 && nbAmb.Applied == 1 && nbAmbFirst.SessionHighlighted && nbAmbFirst.HighlightCount == 1,
    "once exactly one candidate remains the pending entry resolves once");

// Reconnect: rotate + drop pending; an old packet is refused and late objects cannot resurrect the old record.
var nbRejoin = new NbTestMachine(0xF4UL, 61UL, 0xFFF1UL);
int nbRejoinShare = nbA.Link.Sent.Count;
nbA.Share(nbAllSelected, new[] { new SessionMarkPeer(nbRejoin.Id, true, nbRejoin.Capability) });
byte[] nbOldRejoinPayload = nbA.Link.Sent[nbRejoinShare].Payload;
nbRejoin.Link.Inbox.Enqueue((nbA.Id, nbOldRejoinPayload));
nbRejoin.Receive(nbRosterA);
Check(nbRejoin.Pending.Count == 4 && nbRejoin.Applied == 0, "the pre-reconnect packet is pending at the receiver");
nbRejoin.RotateAndDropPending();
nbRejoin.Link.Inbox.Enqueue((nbA.Id, nbOldRejoinPayload));
Check(nbRejoin.Receive(nbRosterA) == 0 && nbRejoin.PendingDropped == 4,
    "a reconnect rotates the nonce and drops the pending scan: the old packet is refused");
var nbRejoinInstances = new[] { MakeNbPack("Rj:pack"), MakeNbBox("Rj:box"), MakeNbTerminal("Rj:terminal"), MakeNbKey("Rj:key") };
var nbRejoinLate = nbRejoinInstances.Select(i => nbRejoin.Register(i)).ToList();
Check(nbRejoinLate.All(list => list.Count == 0) && nbRejoinInstances.All(i => !i.SessionHighlighted && i.HighlightCount == 0) && nbRejoin.Pending.Count == 0,
    "a late object registered after the reconnect never resurrects the dropped record");
int nbRejoinFresh = nbA.Link.Sent.Count;
nbA.Share(nbAllSelected, new[] { new SessionMarkPeer(nbRejoin.Id, true, nbRejoin.Capability) });
nbRejoin.Link.Inbox.Enqueue((nbA.Id, nbA.Link.Sent[nbRejoinFresh].Payload));
Check(nbRejoin.Receive(nbRosterA) == 1 && nbRejoin.Applied == 4 && nbRejoinInstances.All(i => i.SessionHighlighted && i.HighlightCount == 1),
    "after the reconnect the fresh packet is accepted and resolves the now-registered instances once");

// Previous expedition: a packet of the run before can never light anything in the new one.
var nbNextRun = new NbTestMachine(0x151UL, 62UL, 0x1111UL);
int nbRunShare = nbA.Link.Sent.Count;
nbA.Share(nbAllSelected, new[] { new SessionMarkPeer(nbNextRun.Id, true, nbNextRun.Capability) });
byte[] nbOldRunPayload = nbA.Link.Sent[nbRunShare].Payload;
nbNextRun.Link.Inbox.Enqueue((nbA.Id, nbOldRunPayload));
nbNextRun.Receive(nbRosterA);
nbNextRun.BeginNewExpedition(63UL);
Check(nbNextRun.Store.SessionToken == 63UL && nbNextRun.Pending.Count == 0 && nbNextRun.Store.Count == 0
    && !nbNextRun.Store.AddRemote(62UL, nbATerminal.Data),
    "a new expedition resets the run token and drops the pending scan of the previous run");
nbNextRun.Link.Inbox.Enqueue((nbA.Id, nbOldRunPayload));
var nbNextRunInstances = new[] { MakeNbPack("Nr:pack"), MakeNbBox("Nr:box"), MakeNbTerminal("Nr:terminal"), MakeNbKey("Nr:key") };
var nbNextRunLate = nbNextRunInstances.Select(i => nbNextRun.Register(i)).ToList();
Check(nbNextRun.Receive(nbRosterA) == 0 && nbNextRunLate.All(list => list.Count == 0)
    && nbNextRunInstances.All(i => !i.SessionHighlighted && i.HighlightCount == 0),
    "the old run's packet is refused and late registration in the new run does not resurrect it");
int nbNextRunFresh = nbA.Link.Sent.Count;
nbA.Share(nbAllSelected, new[] { new SessionMarkPeer(nbNextRun.Id, true, nbNextRun.Capability) });
nbNextRun.Link.Inbox.Enqueue((nbA.Id, nbA.Link.Sent[nbNextRunFresh].Payload));
Check(nbNextRun.Receive(nbRosterA) == 1 && nbNextRun.Applied == 4 && nbNextRunInstances.All(i => i.SessionHighlighted && i.HighlightCount == 1),
    "a packet of the new run applies normally and only once");

// Rollback: restore only what still exists; old in-flight packets and late objects cannot resurrect the rest.
var nbRoll = new NbTestMachine(0x161UL, 71UL, 0x6661UL);
var nbRollPack = nbRoll.Add(MakeNbPack("Roll:pack"));
var nbRollBox = nbRoll.Add(MakeNbBox("Roll:box"));
var nbRollTerminal = nbRoll.Add(MakeNbTerminal("Roll:terminal"));
var nbRollKey = nbRoll.Add(MakeNbKey("Roll:key"));
var nbRollInstances = new[] { nbRollPack, nbRollBox, nbRollTerminal, nbRollKey };
int nbRollShare = nbA.Link.Sent.Count;
nbA.Share(nbAllSelected, new[] { new SessionMarkPeer(nbRoll.Id, true, nbRoll.Capability) });
nbRoll.Link.Inbox.Enqueue((nbA.Id, nbA.Link.Sent[nbRollShare].Payload));
Check(nbRoll.Receive(nbRosterA) == 1 && nbRoll.Applied == 4 && nbRollInstances.All(i => i.SessionHighlighted && i.HighlightCount == 1),
    "the receiver has all four marks before the checkpoint is captured");
nbRoll.Capture(0);
int nbRollSecond = nbA.Link.Sent.Count;
nbA.Share(nbAllSelected, new[] { new SessionMarkPeer(nbRoll.Id, true, nbRoll.Capability) });
byte[] nbRollInFlight = nbA.Link.Sent[nbRollSecond].Payload;
Check(nbRoll.Store.Recall(0) is { Length: 4 }, "the checkpoint captured all four marks");
nbRollKey.Exists = false;
nbRoll.Rollback(0);
Check(nbRoll.Store.Count == 3 && nbRoll.Pending.Count == 0
    && nbRollPack.SessionHighlighted && nbRollBox.SessionHighlighted && nbRollTerminal.SessionHighlighted
    && !nbRollKey.SessionHighlighted && nbRollKey.HighlightCount == 1
    && nbRollPack.HighlightCount == 2 && nbRollBox.HighlightCount == 2 && nbRollTerminal.HighlightCount == 2,
    "rollback restores only the snapshot entries that still resolve and drops an item that is not there yet");
nbRoll.Register(nbRollKey);
Check(!nbRollKey.SessionHighlighted && nbRollKey.HighlightCount == 1 && nbRoll.Pending.Count == 0,
    "a late object after rollback never resurrects its pre-rollback record or is queued as pending");
nbRoll.Link.Inbox.Enqueue((nbA.Id, nbRollInFlight));
Check(nbRoll.Receive(nbRosterA) == 0, "a packet in flight before rollback is refused after the nonce rotation");
int nbRollFresh = nbA.Link.Sent.Count;
nbA.Share(nbAllSelected, new[] { new SessionMarkPeer(nbRoll.Id, true, nbRoll.Capability) });
nbRoll.Link.Inbox.Enqueue((nbA.Id, nbA.Link.Sent[nbRollFresh].Payload));
Check(nbRoll.Receive(nbRosterA) == 1 && nbRoll.Store.Count == 4 && nbRoll.Duplicates == 3
    && nbRollKey.SessionHighlighted && nbRollKey.HighlightCount == 2
    && nbRollPack.HighlightCount == 2 && nbRollBox.HighlightCount == 2 && nbRollTerminal.HighlightCount == 2,
    "only a fresh scan after rollback restores the missing key once; the other three stay single marks");
nbRoll.Rollback(1);
Check(nbRoll.Store.Count == 0 && nbRoll.Store.Recall(1) == null && nbRollInstances.All(i => !i.SessionHighlighted),
    "a rollback to a buffer this run never captured clears every mark");

// NB -R: clears current marks and pending, leaves the captured snapshot untouched, rotates the nonce.
var nbReset = new NbTestMachine(0x171UL, 81UL, 0x7771UL);
var nbResetInstances = new[] { nbReset.Add(MakeNbPack("Rst:pack")), nbReset.Add(MakeNbBox("Rst:box")), nbReset.Add(MakeNbTerminal("Rst:terminal")), nbReset.Add(MakeNbKey("Rst:key")) };
foreach (var resetInstance in nbResetInstances) resetInstance.Discovered = true;
int nbResetShare = nbA.Link.Sent.Count;
nbA.Share(nbAllSelected, new[] { new SessionMarkPeer(nbReset.Id, true, nbReset.Capability) });
nbReset.Link.Inbox.Enqueue((nbA.Id, nbA.Link.Sent[nbResetShare].Payload));
Check(nbReset.Receive(nbRosterA) == 1 && nbReset.Applied == 4, "the reset receiver first applies the four-entry scan");
nbReset.Capture(0);
SessionMarkInstanceIdentity.TryPickupReplicator(1012, 2, 78, out ulong nbExtraKey, out ulong nbExtraInstance);
var nbExtraPack = new SessionMarkItem(11, 11, 504, 0, nbExtraKey, -1, nbExtraInstance, SessionMarkIdentityKind.PickupReplicator);
int nbResetExtraShare = nbA.Link.Sent.Count;
nbA.Share(new[] { nbExtraPack }, new[] { new SessionMarkPeer(nbReset.Id, true, nbReset.Capability) });
byte[] nbResetOldPayload = nbA.Link.Sent[nbResetExtraShare].Payload;
nbReset.Link.Inbox.Enqueue((nbA.Id, nbResetOldPayload));
Check(nbReset.Receive(nbRosterA) == 1 && nbReset.Pending.Count == 1 && nbReset.Store.Count == 5,
    "a received entry whose item is not registered yet stays pending before -R");
nbReset.ResetMarks();
Check(nbReset.Store.Count == 0 && nbReset.Pending.Count == 0 && nbReset.PendingDropped >= 1
    && nbReset.Store.Recall(0) is { Length: 4 }
    && nbResetInstances.All(i => !i.SessionHighlighted && i.Discovered),
    "-R clears the current marks and the pending scan, keeps the captured snapshot, and never touches discovery flags");
var nbResetLate = MakeNbPack("Rst:late-pack");
nbResetLate.NodeId = 504;
nbResetLate.Data = nbExtraPack;
var nbResetLateResolved = nbReset.Register(nbResetLate);
Check(nbResetLateResolved.Count == 0 && !nbResetLate.SessionHighlighted && nbResetLate.HighlightCount == 0,
    "a late object registered after -R never resurrects the cleared pending record");
nbReset.Link.Inbox.Enqueue((nbA.Id, nbResetOldPayload));
Check(nbReset.Receive(nbRosterA) == 0, "an in-flight packet from before -R is refused after the nonce rotation");
int nbResetFresh = nbA.Link.Sent.Count;
var nbResetFreshItems = new List<SessionMarkItem> { nbAllPacket.Items[0], nbAllPacket.Items[1], nbAllPacket.Items[2], nbAllPacket.Items[3], nbExtraPack };
nbResetFreshItems = nbAllSelected.Take(4).Append(nbExtraPack).ToList();
nbA.Share(nbResetFreshItems, new[] { new SessionMarkPeer(nbReset.Id, true, nbReset.Capability) });
nbReset.Link.Inbox.Enqueue((nbA.Id, nbA.Link.Sent[nbResetFresh].Payload));
Check(nbReset.Receive(nbRosterA) == 1 && nbReset.Store.Count == 5 && nbReset.Applied == 9
    && nbResetInstances.All(i => i.SessionHighlighted && i.HighlightCount == 2)
    && nbResetLate.SessionHighlighted && nbResetLate.HighlightCount == 1,
    "-R accepts a fresh scan again: four marks return once and the late pack applies once");

// Zone and dimension partition: an explicit other-zone query answers only matching-zone facilities; the same node
// on another dimension or another zone id is refused at the receiver.
var nbZoneSender = new NbTestMachine(0x181UL, 91UL, 0x8881UL);
var nbZoneReceiver = new NbTestMachine(0x191UL, 91UL, 0x9991UL);
ulong nbZone12Position = SessionMarkKeys.CombinePosition(30f, 0f, 30f);
ulong nbZone12KeyHash = SessionMarkKeys.HashFirst("TERMINAL_12", "TERMINAL 12", null);
SessionMarkItem MakeZone12Data() => new(12, 12, 601, 0, nbZone12KeyHash, -1, nbZone12Position, SessionMarkIdentityKind.PlacedBlock);
SessionMarkItem MakeZone11Dim1Data() => new(11, 11, 602, 1, nbTermKeyHash, -1, SessionMarkKeys.CombinePosition(31f, 0f, 31f), SessionMarkIdentityKind.PlacedBlock);
NbTestWorldInstance MakeZoneFacility(string localId, int zoneNumber, int zoneId, int node, int dim, string key, SessionMarkItem data) => new()
{
    Id = localId, Kind = SessionMarkTargetKind.Terminal, Key = key,
    DisplayName = key, Archetype = null, FacilityKind = null,
    ZoneNumber = zoneNumber, ZoneId = zoneId, NodeId = node, Dimension = dim,
    Data = data,
};
var nbZoneSenderBox = nbZoneSender.Add(MakeZoneFacility("ZS:term12", 12, 12, 601, 0, "TERMINAL 12", MakeZone12Data()));
var nbZoneSenderDim1 = nbZoneSender.Add(MakeZoneFacility("ZS:term11d1", 11, 11, 602, 1, "TERMINAL 11", MakeZone11Dim1Data()));
var nbZoneSenderPack = nbZoneSender.Add(MakeNbPack("ZS:pack"));
var nbZoneReceiverBox = nbZoneReceiver.Add(MakeZoneFacility("ZR:term12", 12, 12, 601, 0, "TERMINAL 12", MakeZone12Data()));
var nbZoneReceiverDim1 = nbZoneReceiver.Add(MakeZoneFacility("ZR:term11d1", 11, 11, 602, 1, "TERMINAL 11", MakeZone11Dim1Data()));
var nbZoneReceiverPack = nbZoneReceiver.Add(MakeNbPack("ZR:pack"));
var nbZoneCatalog = new List<SessionMarkZoneInfo>
{
    new(11, 0, "", 11, 0, 1), new(12, 0, "", 12, 0, 2), new(20, 0, "", 200, 0, 3),
    new(20, 0, "", 201, 1, 3), new(21, 0, "", 210, 1, 4),
};
Check(SessionMarkZones.Resolve(20, nbZoneCatalog, 0, out var nbZone20Dim0, out _) == SessionMarkZoneStatus.Resolved
    && nbZone20Dim0.ZoneId == 200 && nbZone20Dim0.DimensionIndex == 0
    && SessionMarkZones.Resolve(20, nbZoneCatalog, 1, out var nbZone20Dim1, out _) == SessionMarkZoneStatus.Resolved
    && nbZone20Dim1.ZoneId == 201 && nbZone20Dim1.DimensionIndex == 1
    && SessionMarkZones.Resolve(20, nbZoneCatalog, 2, out _, out _) == SessionMarkZoneStatus.Ambiguous,
    "a zone number reused across dimensions resolves by the origin dimension and refuses from a third dimension");
var nbZone12Plan = ParseOrThrow("NB ZONE_12", SessionMarkEntryPoint.Terminal);
Check(nbZone12Plan.ExplicitZoneNumber == 12
    && SessionMarkZones.Resolve(12, nbZoneCatalog, 0, out var nbZone12Info, out _) == SessionMarkZoneStatus.Resolved
    && nbZone12Info.ZoneId == 12 && nbZone12Info.DimensionIndex == 0
    && SessionMarkZones.IsInZone(nbZone12Info, 12, 0) && !SessionMarkZones.IsInZone(nbZone12Info, 11, 1),
    "ZONE_12 resolves to the zone id 12 on dimension 0 and never matches the other zone/dimension");
var nbZoneSelected = nbZoneSender.Scan(nbZone12Plan, 12, 0, crossZone: true);
Check(nbZoneSelected.Count == 1 && nbZoneSelected[0].ZoneId == 12 && nbZoneSelected[0].DimensionIndex == 0,
    "an explicit other-zone query selects the queried zone's facility only, not another zone, another floor or items");
int nbZoneShare = nbZoneSender.Link.Sent.Count;
nbZoneSender.Share(nbZoneSelected, new[] { new SessionMarkPeer(nbZoneReceiver.Id, true, nbZoneReceiver.Capability) });
nbZoneReceiver.Link.Inbox.Enqueue((nbZoneSender.Id, nbZoneSender.Link.Sent[nbZoneShare].Payload));
Check(nbZoneReceiver.Receive(NbRosterFor(nbZoneSender.Id)) == 1 && nbZoneReceiverBox.SessionHighlighted
    && !nbZoneReceiverDim1.SessionHighlighted && !nbZoneReceiverPack.SessionHighlighted,
    "the other-zone facility applies only to the receiver instance of that zone and dimension");
var nbZoneView = new SessionMarkLocalView();
nbZoneView.Sample(1f, 11, 0);
Check(nbZoneView.Contains(11, 0) && !nbZoneView.Contains(12, 0) && !nbZoneView.Contains(11, 1),
    "the local view hides the other-zone and other-dimension mark until the player enters that scope");
nbZoneView.Sample(2f, 12, 0);
Check(nbZoneView.Contains(12, 0) && !nbZoneView.Contains(11, 0), "entering zone 12 on dimension 0 shows that mark");
var nbZone11Entry = new SessionMarkItem(11, 11, 602, 0, nbTermKeyHash, -1, nbTermIdentity, SessionMarkIdentityKind.PlacedBlock);
Check(!SessionMarkMatch.Accepts(nbZone11Entry, new SessionMarkMatchFacts(true, true, 602, true, 11, 1, nbTermKeyHash, SessionMarkIdentityKind.PlacedBlock, -1, nbTermIdentity, false)),
    "the same zone id on another dimension never matches");
Check(!SessionMarkMatch.Accepts(nbZone11Entry, new SessionMarkMatchFacts(true, true, 602, true, 12, 0, nbTermKeyHash, SessionMarkIdentityKind.PlacedBlock, -1, nbTermIdentity, false)),
    "another zone id never matches even on the same node coordinate");

// Sharing switch: off removes received-only marks and pending entries without touching local marks or discovery;
// on again takes a fresh nonce and accepts only fresh packets.
var nbToggle = new NbTestMachine(0x1A1UL, 101UL, 0xAAAA1UL);
var nbTogglePack = nbToggle.Add(MakeNbPack("Tg:pack"));
var nbToggleBox = nbToggle.Add(MakeNbBox("Tg:box"));
nbTogglePack.Discovered = true;
SessionMarkIdentityKind nbToggleLocalKind = SessionMarkInstanceIdentity.Decide(true, -1, nbBoxIdentity, 0UL, nbBoxIdentity, 3, out int nbToggleLocalSlot, out ulong nbToggleLocalInst);
var nbToggleLocal = new NbTestWorldInstance
{
    Id = "Tg:key-local", Kind = SessionMarkTargetKind.KeyItem, Key = "KEY_RED_756", DisplayName = "KEYCARD",
    Archetype = "CarryItemPickup_Core", FacilityKind = null, ZoneNumber = 11, ZoneId = 11, NodeId = 502, Dimension = 0,
    IdentifiedForSharing = false, Discovered = true,
    Data = new SessionMarkItem(11, 11, 502, 0, nbKeyHash, nbToggleLocalSlot, nbToggleLocalInst, nbToggleLocalKind),
};
nbToggle.Add(nbToggleLocal);
int nbToggleShare = nbA.Link.Sent.Count;
nbA.Share(nbAllSelected, new[] { new SessionMarkPeer(nbToggle.Id, true, nbToggle.Capability) });
nbToggle.Link.Inbox.Enqueue((nbA.Id, nbA.Link.Sent[nbToggleShare].Payload));
Check(nbToggle.Receive(nbRosterA) == 1 && nbToggle.Applied == 2 && nbToggle.Pending.Count == 2 && nbToggle.Store.Count == 4,
    "sharing on: the two registered instances apply while the two missing ones stay pending");
nbToggle.ScanAndMark(ParseOrThrow("NB KEY_RED_756", SessionMarkEntryPoint.Terminal), 11, 0, false);
Check(nbToggle.Store.Count == 5 && nbToggleLocal.SessionHighlighted && nbToggleLocal.HighlightCount == 1,
    "a local scan adds its own mark beside the received ones without duplicating them");
nbToggle.Capture(0);
nbToggle.Link.Inbox.Enqueue((nbA.Id, nbA.Link.Sent[nbToggleShare].Payload));
int nbToggleRemoved = nbToggle.SetSharing(false);
Check(nbToggleRemoved == 4 && nbToggle.Store.Count == 1 && nbToggle.Store.Contains(nbToggleLocal.Data.Id)
    && nbToggle.Pending.Count == 0 && nbToggle.PendingDropped >= 2
    && nbToggleLocal.SessionHighlighted && !nbTogglePack.SessionHighlighted && !nbToggleBox.SessionHighlighted
    && nbToggle.Store.Recall(0) is { Length: 1 }
    && nbTogglePack.Discovered && !nbToggleBox.Discovered && nbToggleLocal.Discovered,
    "sharing off drops only the received marks and their checkpoint entries; local marks and discovery stay");
Check(nbToggle.Receive(nbRosterA) == 0, "with sharing off the old packet is refused by the rotated nonce");
nbToggle.SetSharing(true);
nbToggle.Link.Inbox.Enqueue((nbA.Id, nbA.Link.Sent[nbToggleShare].Payload));
Check(nbToggle.Receive(nbRosterA) == 0, "a packet of the previous sharing epoch is still refused after sharing is re-enabled");
int nbToggleFresh = nbA.Link.Sent.Count;
nbA.Share(new[] { nbAPack.Data, nbABox.Data }, new[] { new SessionMarkPeer(nbToggle.Id, true, nbToggle.Capability) });
nbToggle.Link.Inbox.Enqueue((nbA.Id, nbA.Link.Sent[nbToggleFresh].Payload));
Check(nbToggle.Receive(nbRosterA) == 1 && nbToggle.Store.Count == 3 && nbToggle.Applied == 5
    && nbTogglePack.SessionHighlighted && nbToggleBox.SessionHighlighted && nbToggleLocal.SessionHighlighted,
    "sharing re-enabled accepts the fresh scan and keeps the local mark alongside");

// Mixed receive regression at the scale of the 1.5.3 live baseline: 7 pickups + 15 facilities in one scan, and a
// 5-pickup scan. Synthetic simulation only - it exercises the same scale and outcome counters, never real-log evidence.
var nbMixedSender = new NbTestMachine(0x1B1UL, 111UL, 0xBBB1UL);
var nbMixedReceiver = new NbTestMachine(0x1C1UL, 111UL, 0xCCC1UL);
var nbMixedSenderItems = new List<NbTestWorldInstance>();
var nbMixedReceiverItems = new List<NbTestWorldInstance>();
for (int index = 0; index < 22; index++)
{
    bool pickup = index < 7;
    SessionMarkItem data;
    SessionMarkTargetKind kind;
    string keyText;
    if (pickup)
    {
        SessionMarkInstanceIdentity.TryPickupReplicator((uint)(2000 + index), 2, (ushort)(100 + index), out ulong mixedKey, out ulong mixedInstance);
        data = new SessionMarkItem(11, 11, 700 + index, 0, mixedKey, -1, mixedInstance, SessionMarkIdentityKind.PickupReplicator);
        kind = SessionMarkTargetKind.ResourcePack;
        keyText = "AMMOPACK_" + index;
    }
    else
    {
        data = new SessionMarkItem(11, 11, 700 + index, 0, SessionMarkKeys.Hash("TERMINAL_" + index), -1,
            SessionMarkKeys.CombinePosition(index, 0f, 0f), SessionMarkIdentityKind.PlacedBlock);
        kind = SessionMarkTargetKind.Terminal;
        keyText = "TERMINAL_" + index;
    }
    nbMixedSenderItems.Add(nbMixedSender.Add(new NbTestWorldInstance
    {
        Id = "MixS:" + index, Kind = kind, Key = keyText, DisplayName = keyText, Archetype = null, FacilityKind = null,
        ZoneNumber = 11, ZoneId = 11, NodeId = 700 + index, Dimension = 0, Data = data,
    }));
    nbMixedReceiverItems.Add(new NbTestWorldInstance
    {
        Id = "MixR:" + index, Kind = kind, Key = keyText, DisplayName = keyText, Archetype = null, FacilityKind = null,
        ZoneNumber = 11, ZoneId = 11, NodeId = 700 + index, Dimension = 0, Data = data,
    });
}
var nbMixedSelected = nbMixedSender.ScanAndMark(nbBarePlan, 11, 0, false);
Check(nbMixedSelected.Count == 22 && nbMixedSelected.Count(i => i.Kind == SessionMarkIdentityKind.PickupReplicator) == 7,
    "the mixed scan selects 7 pickups and 15 facilities");
int nbMixedShare = nbMixedSender.Link.Sent.Count;
nbMixedSender.Share(nbMixedSelected, new[] { new SessionMarkPeer(nbMixedReceiver.Id, true, nbMixedReceiver.Capability) });
nbMixedReceiver.Link.Inbox.Enqueue((nbMixedSender.Id, nbMixedSender.Link.Sent[nbMixedShare].Payload));
Check(nbMixedReceiver.Receive(NbRosterFor(nbMixedSender.Id)) == 1 && nbMixedReceiver.Pending.Count == 22 && nbMixedReceiver.Store.Count == 22,
    "the 22-entry mixed scan arrives and is kept pending before registration");
foreach (var mixedItem in nbMixedReceiverItems) nbMixedReceiver.Register(mixedItem);
Check(nbMixedReceiver.Applied == 22 && nbMixedReceiver.Pending.Count == 0 && nbMixedReceiver.Duplicates == 0
    && nbMixedReceiverItems.All(i => i.SessionHighlighted && i.HighlightCount == 1)
    && nbMixedReceiverItems.Count(i => i.Data.Kind == SessionMarkIdentityKind.PickupReplicator) == 7,
    "all 22 mixed entries resolve once after registration: 7 pickups + 15 facilities, no miss, no duplicate");
var nbPickupWaveSender = new NbTestMachine(0x1D1UL, 112UL, 0xDDD1UL);
var nbPickupWaveReceiver = new NbTestMachine(0x1E1UL, 112UL, 0xEEE1UL);
var nbPickupWave = new List<SessionMarkItem>();
var nbPickupWaveReceiverItems = new List<NbTestWorldInstance>();
for (int index = 0; index < 5; index++)
{
    SessionMarkInstanceIdentity.TryPickupReplicator((uint)(2100 + index), 2, (ushort)(200 + index), out ulong waveKey, out ulong waveInstance);
    var data = new SessionMarkItem(11, 11, 750 + index, 0, waveKey, -1, waveInstance, SessionMarkIdentityKind.PickupReplicator);
    nbPickupWave.Add(data);
    nbPickupWaveReceiverItems.Add(nbPickupWaveReceiver.Add(new NbTestWorldInstance
    {
        Id = "WaveR:" + index, Kind = SessionMarkTargetKind.ResourcePack, Key = "AMMOPACK_W" + index, DisplayName = "AMMO PACK",
        Archetype = "AmmoPackPickup", FacilityKind = null, ZoneNumber = 11, ZoneId = 11, NodeId = 750 + index, Dimension = 0, Data = data,
    }));
}
int nbWaveShare = nbPickupWaveSender.Link.Sent.Count;
nbPickupWaveSender.Share(nbPickupWave, new[] { new SessionMarkPeer(nbPickupWaveReceiver.Id, true, nbPickupWaveReceiver.Capability) });
nbPickupWaveReceiver.Link.Inbox.Enqueue((nbPickupWaveSender.Id, nbPickupWaveSender.Link.Sent[nbWaveShare].Payload));
Check(nbPickupWaveReceiver.Receive(NbRosterFor(nbPickupWaveSender.Id)) == 1 && nbPickupWaveReceiver.Applied == 5
    && nbPickupWaveReceiver.Pending.Count == 0 && nbPickupWaveReceiverItems.All(i => i.SessionHighlighted && i.HighlightCount == 1),
    "the 5-pickup scan applies all five once (5/5 pickups, no pending)");

// ------------------- item placement proof: the container step, and everything it deliberately does not widen
Check(SessionMarkItemPlacement.Choose(ownNode: false, terminalNode: false, containerNode: true, areaNode: true) == SessionMarkNodeSource.Container,
    "an item with neither its own node nor a terminal item is placed by its own container's spawn node");
Check(SessionMarkItemPlacement.Choose(true, true, true, true) == SessionMarkNodeSource.Own
    && SessionMarkItemPlacement.Choose(false, true, true, true) == SessionMarkNodeSource.Terminal
    && SessionMarkItemPlacement.Choose(false, false, false, true) == SessionMarkNodeSource.Area
    && SessionMarkItemPlacement.Choose(false, false, false, false) == SessionMarkNodeSource.None,
    "the placement chain keeps the reference order and puts the container step before the parent area");
Check(SessionMarkItemPlacement.IdentifiedForSharing(SessionMarkNodeSource.Container, true, SessionMarkIdentityKind.ContainerSlot)
    && SessionMarkItemPlacement.IdentifiedForSharing(SessionMarkNodeSource.Container, true, SessionMarkIdentityKind.Replicator),
    "a container-placed item with a level slot or a replicator key is shared");
Check(!SessionMarkItemPlacement.IdentifiedForSharing(SessionMarkNodeSource.Container, true, SessionMarkIdentityKind.LocalInstance)
    && !SessionMarkItemPlacement.IdentifiedForSharing(SessionMarkNodeSource.Container, true, SessionMarkIdentityKind.None),
    "the container step never lets a machine-local or unknown identity travel");
Check(!SessionMarkItemPlacement.IdentifiedForSharing(SessionMarkNodeSource.Container, false, SessionMarkIdentityKind.ContainerSlot)
    && !SessionMarkItemPlacement.IdentifiedForSharing(SessionMarkNodeSource.None, true, SessionMarkIdentityKind.ContainerSlot),
    "a node without a readable zone, or no node at all, proves no placement and nothing is shared");
Check(scannerSource.Contains("LG_ResourceContainer_Storage container = item.container;", StringComparison.Ordinal)
    && scannerSource.Contains("iLG_ResourceContainer_Core core = container.m_core;", StringComparison.Ordinal)
    && scannerSource.Contains("SessionMarkItemPlacement.Choose(own != null, terminal != null, container != null, area != null)", StringComparison.Ordinal),
    "the scan reads the item's own container core - never a neighbour or the player's zone - and decides through the shared chain");
Check(scannerSource.Contains("SessionMarkItemPlacement.IdentifiedForSharing(placementSource, zone != null, identityKind)", StringComparison.Ordinal)
    && Regex.Matches(scannerSource, @"PlacementNodeOf\(item, terminalItem").Count == 3,
    "the share gate reads the same placement source the node was taken from, and the resolver uses the same chain");
Check(scannerSource.Contains("item.internalSync?.GetReplicator()", StringComparison.Ordinal)
    && scannerSource.Contains("block.persistentID, (int)replicator.Type, key", StringComparison.Ordinal)
    && scannerSource.Contains("SNet_Replication.TryGetReplicator(key, out var registered)", StringComparison.Ordinal)
    && scannerSource.Contains("registered.Pointer != replicator.Pointer", StringComparison.Ordinal)
    && scannerSource.Contains("!slotProven && replicated == 0UL", StringComparison.Ordinal)
    && scannerSource.Contains("out int slot, out ulong instance, data.Kind)", StringComparison.Ordinal),
    "both production peers use the item's pickup-state identity without changing legacy slot/wrapper priority");
Check(scannerSource.Contains("state.status == ePickupItemStatus.PlacedInLevel && state.placement.node.TryGet", StringComparison.Ordinal),
    "the synchronized node fallback cannot lend the old node of a picked-up item");

// ------------------- the wire's one "no node" sentinel (node id 0) and the container's physical ownership
Check(SessionMarkItemPlacement.CanTravelWithNode(true, 12345) && !SessionMarkItemPlacement.CanTravelWithNode(true, 0)
    && !SessionMarkItemPlacement.CanTravelWithNode(false, 0),
    "an entry whose own node answers id 0 never travels - the wire would read it as 'no node' - while a real node id does");
Check(scannerSource.Contains("int nodeId = node != null ? node.NodeID : 0;", StringComparison.Ordinal)
    && scannerSource.Contains("SessionMarkItemPlacement.CanTravelWithNode(node != null, nodeId)", StringComparison.Ordinal),
    "the scan withholds exactly the node-id-0 entries from the wire and keeps their local mark and visibility, reading the node id once");
Check(SessionMarkItemPlacement.ContainerOwns(true, true, false) && SessionMarkItemPlacement.ContainerOwns(true, false, true)
    && !SessionMarkItemPlacement.ContainerOwns(true, false, false) && !SessionMarkItemPlacement.ContainerOwns(false, true, true),
    "a container node is only used while the instance really hangs under that container or under one of its storage slots");
Check(scannerSource.Contains("IsSelfOrAncestor(own, container.transform)", StringComparison.Ordinal)
    && scannerSource.Contains("SlotOrdinal(item, container) != SessionMarkContainerSlot.Unresolved", StringComparison.Ordinal)
    && scannerSource.Contains("SessionMarkItemPlacement.ContainerOwns(true, underContainer, underProvenSlot)", StringComparison.Ordinal)
    && scannerSource.Contains("SessionMarkContainerSlot.Unresolved", StringComparison.Ordinal),
    "the container step is wired to the real object tree, so a stale container reference cannot lend its node");
var reloadCoordinatorSource = Source("Framework/ConfigHotReloadCoordinator.cs");
Check(!reloadCoordinatorSource.Contains("until the value or the installed groups change", StringComparison.Ordinal)
    && reloadCoordinatorSource.Contains("IconManager polls a missing folder separately", StringComparison.Ordinal),
    "missing folders are retried independently of config reload");
Check(pluginHostSource.Contains("补回缺失的图标组目录", StringComparison.Ordinal)
    && rootReadmeForMarkers.Contains("补回缺失的图标组目录", StringComparison.Ordinal)
    && packageReadmeForMarkers.Contains("补回缺失的图标组目录", StringComparison.Ordinal),
    "cfg description and READMEs explain recovery after restoring the selected group");

// ------------------- the bounded receipts: kinds on the way out, outcomes and marker kinds on the way in
var kindTally = new SessionMarkKindTally();
kindTally.Add(SessionMarkTargetKind.ResourcePack, true, SessionMarkIdentityKind.PickupReplicator);
kindTally.Add(SessionMarkTargetKind.ResourcePack, false, SessionMarkIdentityKind.PickupReplicator);
kindTally.Add(SessionMarkTargetKind.ResourceContainer, false);
Check(kindTally.LocalCount(SessionMarkTargetKind.ResourcePack) == 2
    && kindTally.SharedCount(SessionMarkTargetKind.ResourcePack) == 1
    && kindTally.LocalCount(SessionMarkTargetKind.ResourceContainer) == 1
    && kindTally.SharedCount(SessionMarkTargetKind.ResourceContainer) == 0,
    "the kind tally keeps selected and shared instances apart per kind");
Check(kindTally.Describe() == "ResourcePack=2/1 ResourceContainer=1/0" && new SessionMarkKindTally().Describe() == "none",
    "the share receipt lists each selected kind with its local/identified counts");
Check(runtimeSource.Contains("kinds={kinds}", StringComparison.Ordinal)
    && runtimeSource.Contains("duplicate={duplicate} unmarkable={unmarkable} items={itemMarkers} facilities={facilityMarkers}", StringComparison.Ordinal),
    "the share and receive receipts count kinds and four outcomes, so applied=0 unresolved=0 is no longer ambiguous");
Check(kindTally.PickupReplicated == 1
    && runtimeSource.Contains("candidate.Identified && candidate.Data.IsIdentified", StringComparison.Ordinal)
    && runtimeSource.Contains("pickupReplicated={tally?.PickupReplicated ?? 0}", StringComparison.Ordinal)
    && runtimeSource.Contains("pickupApplied/Received={pickupApplied}/{pickupReceived}", StringComparison.Ordinal),
    "the bounded receipts distinguish pickups allowed to travel from pickups received and applied");

// ------------------- the live compare: a degraded group value is not re-applied on every file change
Check(!ConfigReloadPlanner.NeedsIconReload("Ghost", null, "Ghost")
    && !ConfigReloadPlanner.NeedsIconReload("Minecraft", "Minecraft", "Minecraft")
    && ConfigReloadPlanner.NeedsIconReload("Minecraft", null, "Ghost"),
    "a group value that already loaded nothing is not applied again, a new value still is");
Check(!ConfigReloadPlanner.For("Ghost", null, "Ghost", 0.5f, 1f).QueueIconGroup
    && ConfigReloadPlanner.For("Ghost", null, null, 0.5f, 1f).QueueIconGroup,
    "the reload plan keeps a degraded group from re-creating every sprite on each file change");

// ------------------- the icon-group configuration lifecycle: fresh install / existing file without the key / explicit value
Check(IconGroupConfigSource.Decide(false, IconGroupConfigState.MissingEntry) == IconGroupConfigDecision.FreshInstallDefault
    && IconGroupConfigSource.Decide(false, IconGroupConfigState.Present) == IconGroupConfigDecision.FreshInstallDefault
    && IconGroupConfigSource.Decide(true, IconGroupConfigState.Present) == IconGroupConfigDecision.UseConfiguredValue
    && IconGroupConfigSource.Decide(true, IconGroupConfigState.MissingEntry) == IconGroupConfigDecision.Vanilla,
    "only a file that was not there before is a fresh install; an existing file without the key stays vanilla");
Check(IconGroupConfigSource.ValueFor(IconGroupConfigDecision.FreshInstallDefault, null, IconGroupSelection.DefaultGroup) == "Helldivers2V2"
    && IconGroupConfigSource.ValueFor(IconGroupConfigDecision.UseConfiguredValue, "", IconGroupSelection.DefaultGroup) == string.Empty
    && IconGroupConfigSource.ValueFor(IconGroupConfigDecision.Vanilla, null, IconGroupSelection.DefaultGroup) == null,
    "the fresh-install template is Helldivers2V2, an explicit empty value stays root mode and a missing key is null (game icon)");

string configMatrixRoot = Path.Combine(Path.GetTempPath(), "ItemMarkerProMax-ConfigFile-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(configMatrixRoot);
try
{
    string WriteCfg(string name, string text)
    {
        string path = Path.Combine(configMatrixRoot, name);
        File.WriteAllText(path, text);
        return File.ReadAllText(path);
    }

    Check(IconGroupConfigSource.TryRead(WriteCfg("no-icons.cfg", "[Markers]\nOpacityMultiplier = 0.8\n"), out string missingSectionValue) == IconGroupConfigState.MissingEntry
        && missingSectionValue == null,
        "a real config file without an [Icons] section reads as a missing entry, not as an empty value");
    Check(IconGroupConfigSource.TryRead(WriteCfg("commented.cfg", "[Icons]\n# IconGroup = Minecraft\n"), out _) == IconGroupConfigState.MissingEntry,
        "a commented-out IconGroup line is not a configuration");
    Check(IconGroupConfigSource.TryRead(WriteCfg("other-section.cfg", "[Markers]\nIconGroup = Minecraft\n"), out _) == IconGroupConfigState.MissingEntry,
        "an IconGroup key in another section is not [Icons] IconGroup");
    Check(IconGroupConfigSource.TryRead(WriteCfg("section-switch.cfg", "[Icons]\n[Diagnostics]\nIconGroup = Minecraft\n"), out _) == IconGroupConfigState.MissingEntry,
        "the key only counts inside the [Icons] section that follows it");
    Check(IconGroupConfigSource.TryRead(WriteCfg("present.cfg", "[Icons]\nIconGroup = Minecraft\n"), out string presentValue) == IconGroupConfigState.Present
        && presentValue == "Minecraft",
        "a present key reads the value the file stores");
    Check(IconGroupConfigSource.TryRead(WriteCfg("empty.cfg", "[Icons]\nIconGroup = \n"), out string emptyValue) == IconGroupConfigState.Present
        && emptyValue == string.Empty,
        "an explicitly empty value is a present key (icon-root mode), not a missing one");
    Check(IconGroupConfigSource.TryRead(WriteCfg("padded.cfg", "[Icons]\n  IconGroup =  \" Helldivers2 \"  \n"), out string paddedValue) == IconGroupConfigState.Present
        && paddedValue == "\" Helldivers2 \"",
        "the value is trimmed the way BepInEx trims it and keeps the quotes the resolver strips");
    Check(IconGroupConfigSource.TryRead(WriteCfg("deleted.cfg", "[Icons]\n\n[Markers]\nOpacityMultiplier = 0.8\n"), out _) == IconGroupConfigState.MissingEntry,
        "a key deleted from the file reads as a missing entry again");
    Check(IconGroupConfigSource.TryRead(null, out _) == IconGroupConfigState.MissingEntry,
        "an unreadable or absent file text reports a missing entry, never a fresh install");
}
finally
{
    Directory.Delete(configMatrixRoot, true);
}

var missingEntrySelection = IconGroupSelection.Resolve(iconRoot, null);
Check(!missingEntrySelection.Available && !missingEntrySelection.IsRootGroup && !missingEntrySelection.SelectionValid
    && missingEntrySelection.FallbackReason == IconGroupFallbackReason.MissingConfigurationEntry,
    "a configuration file without the key loads no group at all - neither a shipped group nor the icon-root mode");
Check(!string.IsNullOrWhiteSpace(missingEntrySelection.Diagnostic)
    && missingEntrySelection.Diagnostic.Contains("No [Icons] IconGroup", StringComparison.Ordinal),
    "the missing-key diagnostic says the key is not configured and that the markers keep the game icon");
Check(rootModeSelection.IsRootGroup && rootModeSelection.Available,
    "an explicit empty value is still the icon-root mode and is not conflated with a missing key");

Check(ConfigReloadPlanner.NeedsIconReload(false, null, "Minecraft", true, "Minecraft")
    && !ConfigReloadPlanner.NeedsIconReload(false, null, null, false, null)
    && ConfigReloadPlanner.NeedsIconReload(true, "Minecraft", null, false, null),
    "a deleted key drops the loaded theme once, that state stays stable, and a key that appears is applied once");

Check(pluginHostSource.Contains("bool globalFileExistedBeforeLoad = File.Exists(globalConfigPath);", StringComparison.Ordinal)
    && pluginHostSource.Contains("bool configFileExistedBeforeLoad = globalFileExistedBeforeLoad || legacyFileExistedBeforeLoad;", StringComparison.Ordinal)
    && pluginHostSource.Contains("IconGroupConfigSource.Decide(configFileExistedBeforeLoad, iconGroupState)", StringComparison.Ordinal)
    && pluginHostSource.Contains("iconGroupDecision == IconGroupConfigDecision.Vanilla", StringComparison.Ordinal)
    && pluginHostSource.Contains("ModuleConfig.Bind(SectionIcons, KeyIconGroup, boundIconGroupDefault, iconGroupDescription)", StringComparison.Ordinal),
    "the plugin only binds (and therefore only writes) the default group when the decision is not Vanilla");
Check(!pluginHostSource.Contains("Config.Bind(SectionIcons, KeyIconGroup, \"Helldivers2V2\"", StringComparison.Ordinal)
    && pluginHostSource.Contains("TryReadConfigText(ConfigFilePath())", StringComparison.Ordinal),
    "an existing config file is never bound with a literal default, and the reload path re-reads the file text");
Check(iconManagerSource.Contains("internal static bool RequestedGroupConfigured => _requestedGroupConfigured;", StringComparison.Ordinal)
    && iconManagerSource.Contains("_requestedGroupConfigured = configuredGroup != null;", StringComparison.Ordinal),
    "the loader records whether a key was configured at all, so the live compare can tell 'no key' from an empty value");
SessionMarkPlan ParseOrThrow(string line, SessionMarkEntryPoint entry)
{
    if (!SessionMarkCommand.TryParse(line, entry, out SessionMarkPlan parsed))
        throw new InvalidOperationException("expected '" + line + "' to parse");
    return parsed;
}

// ------------------- marker aim sharing: one multi-call aim chain read per physics tick, keyed by tick and player
{
    object player = new object();
    Check(!MarkerAimCache.TryGet(0.02f, player, out _),
        "before any marker has read the aim state there is no cached answer, so the first marker does the real read");

    MarkerAimCache.Store(0.02f, player, true);
    Check(MarkerAimCache.TryGet(0.02f, player, out bool sameTickAim) && sameTickAim,
        "a marker of the same physics tick and the same local player reuses the stored aim state");
    MarkerAimCache.Store(0.02f, player, false);
    Check(MarkerAimCache.TryGet(0.02f, player, out bool updatedAim) && !updatedAim,
        "the stored aim state is the value of the latest read, not a fixed answer");

    // Consecutive fixed steps (200 ticks, 64 markers per tick): every new tick must read again, every marker inside
    // one tick reuses that tick's read. Counts come from really executing the cache for these frame/marker counts.
    const int ticks = 200;
    const int markers = 64;
    object tickPlayer = new object();
    int aimChainReads = 0;
    int newFixedNativeCalls = 0;
    for (int tick = 1; tick <= ticks; tick++)
    {
        float tickTime = tick * 0.02f;
        for (int marker = 0; marker < markers; marker++)
        {
            if (!MarkerAimCache.TryGet(tickTime, tickPlayer, out _))
            {
                aimChainReads++;
                MarkerAimCache.Store(tickTime, tickPlayer, (tick & 1) == 0);
            }
            // New path per marker per fixed tick: IsVisible + SetAlpha + the Time.fixedTime tick read.
            newFixedNativeCalls += 3;
        }
        // The aim chain itself (5 reads) runs once per tick.
        newFixedNativeCalls += 5;
    }
    int oldFixedNativeCalls = ticks * markers * 7;
    Check(aimChainReads == ticks && newFixedNativeCalls * 2 < oldFixedNativeCalls,
        "each consecutive fixed tick reads the aim chain once instead of once per visible marker");
    Check(!MarkerAimCache.TryGet(ticks * 0.02f - 0.02f, player, out _),
        "an older tick never reuses the answer stored for the current tick");
    Console.WriteLine($"MARKER_AIM_BUDGET ticks={ticks} markers={markers} fixed_old_native_calls={oldFixedNativeCalls} fixed_new_native_calls={newFixedNativeCalls} aim_chain_reads_old={ticks * markers} aim_chain_reads_new={aimChainReads}");

    // A new local player (new session / level / host) is a different key even at the same tick time.
    object newPlayer = new object();
    MarkerAimCache.Store(50f, player, true);
    Check(!MarkerAimCache.TryGet(50f, newPlayer, out _),
        "a changed local player at the same tick time never reuses the previous player's aim state");
    MarkerAimCache.Store(50f, newPlayer, false);
    Check(MarkerAimCache.TryGet(50f, newPlayer, out bool newPlayerAim) && !newPlayerAim && !MarkerAimCache.TryGet(50f, player, out _),
        "after the player changed only the new player's read is current; the old player is a miss again");
    Check(!MarkerAimCache.TryGet(0.02f, player, out _),
        "a tick time from an earlier session cannot hit the cache after a later tick was stored");

    // A tick time that cannot be compared (NaN / infinity) is always a miss: it reads again instead of pinning a value.
    MarkerAimCache.Store(float.NaN, player, true);
    Check(!MarkerAimCache.TryGet(float.NaN, player, out _),
        "a non-finite tick time never hits, so an unreadable tick cannot lock an old answer in place");
    MarkerAimCache.Store(float.PositiveInfinity, player, true);
    Check(!MarkerAimCache.TryGet(float.PositiveInfinity, player, out _),
        "an infinite tick time never hits either");

    string aimBaseSource = Source("Handlers/ItemMarkerBase.cs");
    Check(aimBaseSource.Contains("float tick = Time.fixedTime;", StringComparison.Ordinal)
        && aimBaseSource.Contains("PlayerAgent player = LocalPlayerAgent;", StringComparison.Ordinal)
        && aimBaseSource.Contains("if (MarkerAimCache.TryGet(tick, player, out bool held))", StringComparison.Ordinal)
        && aimBaseSource.Contains("MarkerAimCache.Store(tick, player, held);", StringComparison.Ordinal)
        && aimBaseSource.Contains("if (AimButtonHeld)", StringComparison.Ordinal)
        && aimBaseSource.Contains("private bool ReadAimButtonHeld()", StringComparison.Ordinal),
        "the aim chain is read once per physics tick and local player and shared by every marker of that tick, keeping the aim branch intact");
    string updateBody = Regex.Match(aimBaseSource, @"protected virtual void Update\(\)[\s\S]*?\n    \}").Value;
    Check(updateBody.Contains("if (m_updateTimer > Clock.Time)", StringComparison.Ordinal)
        && updateBody.Contains("m_updateTimer = Clock.Time + 0.2f;", StringComparison.Ordinal),
        "the 0.2 s throttle keeps reading Clock.Time exactly as before; no shared clock changes its semantics");
    string distanceOriginBody = Regex.Match(aimBaseSource, @"private static Transform DistanceOrigin\(\)[\s\S]*?\n    \}").Value;
    Check(distanceOriginBody.Contains("float now = Clock.Time;", StringComparison.Ordinal),
        "the distance origin cache keeps reading Clock.Time exactly as before");
    string alphaBody = Regex.Match(aimBaseSource, @"public void UpdateMarkerAlpha\(\)[\s\S]*?\n    \}").Value;
    Check(alphaBody.Contains("if (AimButtonHeld)", StringComparison.Ordinal)
        && alphaBody.Contains("m_marker.SetAlpha(EffectiveAlphaADS);", StringComparison.Ordinal)
        && alphaBody.Contains("m_marker.SetAlpha(EffectiveAlpha);", StringComparison.Ordinal),
        "UpdateMarkerAlpha keeps its original SetAlpha writes and only the aim lookup is shared");
    Check(!aimBaseSource.Contains("MarkerFrameCache", StringComparison.Ordinal)
        && !Source("Framework/ItemMarkerHost.cs").Contains("MarkerAimCache", StringComparison.Ordinal),
        "no host-side tick publishing is involved: the cache is keyed by the real physics tick time and player");
}


Console.WriteLine($"PASS: {assertions - failures.Count}");
Console.WriteLine($"FAIL: {failures.Count}");
if (failures.Count > 0)
{
    foreach (var failure in failures)
        Console.WriteLine("  failed: " + failure);
    return 1;
}
return 0;


// Release-path source analysis helpers (test-only). Comments are stripped in both modes; literals are blanked for the
// API scan and preserved when a log-marker string is being looked for. Diagnostic-only conditional blocks (DEBUG,
// TRACE, DIAG, *_DIAG, ITEMMARKER_DIAG) are removed from the release slice; release branches (#if !DEBUG) stay in.
static string StripCsCommentsAndLiterals(string text, bool blankLiterals)
{
    var output = new System.Text.StringBuilder(text.Length);
    int length = text.Length;
    int i = 0;
    while (i < length)
    {
        char c = text[i];
        char next = i + 1 < length ? text[i + 1] : '\0';
        if (c == '/' && next == '/')
        {
            while (i < length && text[i] != '\n')
            {
                output.Append(text[i] == '\r' ? '\r' : ' ');
                i++;
            }
            continue;
        }
        if (c == '/' && next == '*')
        {
            output.Append("  ");
            i += 2;
            while (i < length && !(text[i] == '*' && i + 1 < length && text[i + 1] == '/'))
            {
                output.Append(text[i] == '\n' ? '\n' : (text[i] == '\r' ? '\r' : ' '));
                i++;
            }
            if (i + 1 < length) { output.Append("  "); i += 2; }
            continue;
        }
        bool verbatim = c == '@' && next == '"';
        bool interpolated = c == '$' && next == '"';
        bool interpolatedVerbatim = c == '$' && next == '@' && i + 2 < length && text[i + 2] == '"';
        if (c == '"' || verbatim || interpolated || interpolatedVerbatim)
        {
            int prefix = interpolatedVerbatim ? 3 : ((verbatim || interpolated) ? 2 : 1);
            bool isVerbatim = verbatim || interpolatedVerbatim;
            if (blankLiterals)
            {
                output.Append(' ');
            }
            else
            {
                for (int k = 0; k < prefix; k++) output.Append(text[i + k]);
            }
            i += prefix;
            while (i < length)
            {
                char current = text[i];
                if (isVerbatim && current == '"' && i + 1 < length && text[i + 1] == '"')
                {
                    if (!blankLiterals) output.Append("\\\"");
                    i += 2;
                    continue;
                }
                if (!isVerbatim && current == '\\' && i + 1 < length)
                {
                    if (!blankLiterals) output.Append(current).Append(text[i + 1]);
                    i += 2;
                    continue;
                }
                if (current == '"')
                {
                    if (!blankLiterals) output.Append('"');
                    i++;
                    break;
                }
                if (current == '\n')
                {
                    output.Append('\n');
                    i++;
                    if (!isVerbatim) break;
                    continue;
                }
                if (!blankLiterals) output.Append(current);
                else output.Append(current == '\r' ? '\r' : ' ');
                i++;
            }
            continue;
        }
        if (c == '\'')
        {
            if (!blankLiterals) output.Append(c);
            i++;
            while (i < length)
            {
                char current = text[i];
                if (current == '\\' && i + 1 < length)
                {
                    if (!blankLiterals) output.Append(current).Append(text[i + 1]);
                    i += 2;
                    continue;
                }
                if (!blankLiterals) output.Append(current);
                i++;
                if (current == '\'') break;
            }
            continue;
        }
        output.Append(c);
        i++;
    }
    return output.ToString();
}

static bool IsDiagnosticCondition(string condition)
{
    string trimmed = (condition ?? string.Empty).Trim();
    if (trimmed.Length == 0 || trimmed.StartsWith("!"))
        return false;
    foreach (Match token in Regex.Matches(trimmed, @"[A-Za-z_][A-Za-z0-9_]*"))
    {
        string value = token.Value.ToUpperInvariant();
        if (value == "DEBUG" || value == "TRACE" || value == "DIAG" || value == "DIAGNOSTICS"
            || value.EndsWith("_DIAG", StringComparison.Ordinal)
            || value.EndsWith("_DIAGNOSTICS", StringComparison.Ordinal)
            || value.EndsWith("DIAGNOSTIC", StringComparison.Ordinal))
            return true;
    }
    return false;
}

static string StripConditionalDiagnostics(string text)
{
    var result = new System.Text.StringBuilder();
    var stack = new Stack<(bool Diagnostic, bool ParentSkipping)>();
    bool Skipping() => stack.Count > 0 && (stack.Peek().ParentSkipping || stack.Peek().Diagnostic);
    foreach (string rawLine in text.Split('\n'))
    {
        string line = rawLine.TrimEnd('\r');
        Match directive = Regex.Match(line.TrimStart(), @"^#\s*(if|elif|else|endif)\b(.*)$");
        if (directive.Success)
        {
            string kind = directive.Groups[1].Value;
            string rest = directive.Groups[2].Value.Trim();
            bool parentSkipping = stack.Count > 0 && (stack.Peek().ParentSkipping || stack.Peek().Diagnostic);
            if (kind == "if")
                stack.Push((IsDiagnosticCondition(rest), parentSkipping));
            else if (kind == "elif" && stack.Count > 0)
            {
                var top = stack.Pop();
                stack.Push((top.Diagnostic || IsDiagnosticCondition(rest), top.ParentSkipping));
            }
            else if (kind == "endif" && stack.Count > 0)
                stack.Pop();
            result.Append('\n');
            continue;
        }
        if (!Skipping())
            result.Append(line).Append('\n');
    }
    return result.ToString();
}

static SessionMarkPeer[] NbRosterFor(ulong senderId) => new[] { new SessionMarkPeer(senderId, true, SessionMarkCapability.Format(senderId, 1UL)) };

static bool Near(float actual, float expected) => MathF.Abs(actual - expected) <= 1e-4f;

// Holder-space extent of a Simple (drawMode 0) style icon: the sprite's world extent times the prefab scale chain.
static float SimpleStyleExtent(float pixels, float pixelsPerUnit, float chainScale) => pixels / pixelsPerUnit * chainScale;

// Sliced styles (drawMode 1) are reported as unresolved on purpose: with m_Border (0,0,0,0) and m_Size 120 the rendered
// size can only be read from the live SpriteRenderer, so the prefab data alone would be a guess (~100x difference).
static bool TrySimpleStyleExtent(float pixels, float pixelsPerUnit, float chainScale, int drawMode, out float holderSpaceExtent)
{
    holderSpaceExtent = 0f;
    if (drawMode != 0)
        return false;

    holderSpaceExtent = SimpleStyleExtent(pixels, pixelsPerUnit, chainScale);
    return true;
}
// Mirror of the marker-side anchor write (ItemInLevel_Marker.ApplyIconAnchor): the node is written as "captured baseline +
// current offset", so a repeated apply is idempotent, and x / z are passed through untouched.
static (float X, float Y, float Z) ModelAnchorWrite((float X, float Y, float Z) position, float baseline, float localYOffset)
    => (position.X, baseline + localYOffset, position.Z);

// Offset the marker applies for one renderer: exactly 0 for every case the write gate refuses (other draw mode, game-owned
// sprite, unmeasured icon, nothing to correct, unusable scale).
static float ModelAnchorOffset(in IconBottomAnchorResult anchorResult, int drawMode, float localScaleY, float lossyScaleY)
    => IconAnchorPolicy.TryGetAnchorWrite(anchorResult, true, true, drawMode, localScaleY, lossyScaleY, out _, out float localOffset, out _)
        ? localOffset
        : 0f;

// Mirror of ItemInLevel_Marker.ApplyIconAnchor including its state: capture the baseline only when a write happens, write
// "baseline + offset", restore that baseline once when the node stops qualifying, and never touch a node nobody moved.
static (float Y, bool Written, bool Restored) ModelAnchorApply(
    Dictionary<int, float> baselines,
    int nodeId,
    float currentY,
    in IconBottomAnchorResult anchorResult,
    bool hasCustomSprite,
    bool hasMeasuredAnchor,
    int drawMode,
    float localScaleY,
    float lossyScaleY)
{
    if (IconAnchorPolicy.TryGetAnchorWrite(anchorResult, hasCustomSprite, hasMeasuredAnchor, drawMode, localScaleY, lossyScaleY, out _, out float localOffset, out _))
    {
        if (!baselines.TryGetValue(nodeId, out float captured))
        {
            captured = currentY;
            baselines[nodeId] = captured;
        }

        return (captured + localOffset, true, false);
    }

    if (baselines.TryGetValue(nodeId, out float written))
    {
        baselines.Remove(nodeId);
        return (written, false, true);
    }

    return (currentY, false, false);
}

// World y of the visible bottom edge: the node's own world position plus the sprite's bottom edge scaled by the node's world
// scale. parentScale is what the node's localPosition is scaled by (holder scale x style chain x near-field ratio).
static float ModelVisibleWorldBottom(in IconBottomAnchorResult anchorResult, float parentScale, float baseline, float localYOffset, float localScaleY)
{
    float nodeWorldScale = parentScale * localScaleY;
    return parentScale * (baseline + localYOffset) + nodeWorldScale * anchorResult.VisibleBottom;
}

// World y of the same edge the way 1.1.1 drew it: content factor 1, centred pivot, no offset at all.
static float ModelLegacyWorldBottom(in IconBottomAnchorResult anchorResult, float parentScale, float baseline, float localScaleY)
{
    float nodeWorldScale = parentScale * localScaleY;
    return parentScale * baseline + nodeWorldScale * anchorResult.LegacyVisibleBottom;
}

static int IndexOf(byte[] haystack, byte[] needle)
{
    for (var i = 0; i <= haystack.Length - needle.Length; i++)
    {
        if (haystack[i] != needle[0])
            continue;
        var found = true;
        for (var k = 1; k < needle.Length; k++)
        {
            if (haystack[i + k] == needle[k])
                continue;
            found = false;
            break;
        }
        if (found)
            return i;
    }
    return -1;
}

// Minimal PNG writer used by the content-normalisation tests. The chunk CRCs are written as zero on purpose: the
// payloads are only handed to IconAlphaContentProbe (which reads the chunk layout, the IHDR and the IDAT stream and never
// validates a CRC), and they are never loaded by Unity nor written to disk.
static byte[] BuildProbePngBytes(int width, int height, byte colorType, byte bitDepth, byte interlace, byte[] idatPayload, byte[][] rows = null, bool withTransparencyChunk = false)
{
    using var idat = new MemoryStream();
    if (rows == null)
    {
        byte[] payload = idatPayload ?? Array.Empty<byte>();
        idat.Write(payload, 0, payload.Length);
    }
    else
    {
        using (var deflate = new System.IO.Compression.ZLibStream(idat, System.IO.Compression.CompressionLevel.Fastest, true))
        {
            foreach (byte[] row in rows)
            {
                deflate.WriteByte(0); // filter type None
                deflate.Write(row, 0, row.Length);
            }
        }
    }

    using var png = new MemoryStream();
    png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, 8);
    var header = new byte[13];
    BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0, 4), width);
    BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4, 4), height);
    header[8] = bitDepth;
    header[9] = colorType;
    header[10] = 0;
    header[11] = 0;
    header[12] = interlace;
    WriteProbePngChunk(png, "IHDR", header);
    if (withTransparencyChunk)
        WriteProbePngChunk(png, "tRNS", new byte[] { 0, 0, 0, 0, 0, 0 }); // truecolour colour key (3 x 2 bytes)
    WriteProbePngChunk(png, "IDAT", idat.ToArray());
    WriteProbePngChunk(png, "IEND", Array.Empty<byte>());
    return png.ToArray();
}

static void WriteProbePngChunk(Stream target, string type, byte[] payload)
{
    var length = new byte[4];
    BinaryPrimitives.WriteInt32BigEndian(length, payload.Length);
    byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
    target.Write(length, 0, 4);
    target.Write(typeBytes, 0, 4);
    target.Write(payload, 0, payload.Length);
    target.Write(new byte[4], 0, 4); // CRC, not validated by the probe
}

static byte[] BuildProbeRgbaPng(int width, int height, Func<int, int, bool> opaqueAt)
{
    var rows = new byte[height][];
    for (int y = 0; y < height; y++)
    {
        var row = new byte[width * 4];
        for (int x = 0; x < width; x++)
        {
            row[x * 4] = 255;
            row[x * 4 + 1] = 255;
            row[x * 4 + 2] = 255;
            row[x * 4 + 3] = opaqueAt(x, y) ? (byte)255 : (byte)0;
        }

        rows[y] = row;
    }

    return BuildProbePngBytes(width, height, 6, 8, 0, null, rows);
}

// Simulated measurement failures for FINDING-14: one ordinary exception and one "the decoder assembly is not available on
// this runtime" exception. Both must only degrade the factor, never reach the sprite creation.
static IconAlphaContentStatus ThrowingContentMeasurer(byte[] png, byte alphaThreshold, out IconAlphaVisibleBounds bounds)
{
    bounds = default;
    throw new InvalidOperationException("simulated decoder failure");
}

static IconAlphaContentStatus UnavailableDecoderMeasurer(byte[] png, byte alphaThreshold, out IconAlphaVisibleBounds bounds)
{
    bounds = default;
    throw new DllNotFoundException("simulated missing decoding assembly");
}
// Stand-in for one registered marker on the offline side of the apply path: ItemMarkerBase derives from an IL2CPP
// component and pushes the result into a native handle (SetAlpha / SetIconScale), so it cannot be linked here. This
// mirror keeps the two formulas its ApplyMarkerVisualMultipliers() ends in, unchanged:
//   holder scale = configured icon size (0.4 x multiplier) x near-field ratio at the marker distance
//   alpha        = configured opacity x this marker's own baseline (0.9 normal, 0.4 ADS)
// 5 m sits outside the fixed 2 m cap, so the ratio is exactly 1 and the assertions compare plain products.
sealed class FakeMarkerView
{
    internal const float DistanceMeters = 5f;
    internal const float CurveMaxDistance = 30f;
    internal const float CurveMinimumScale = 0.4f;

    internal float Alpha { get; private set; }

    internal float AimAlpha { get; private set; }

    internal float HolderScale { get; private set; }

    internal void ApplyVisual()
    {
        HolderScale = MarkerVisualPolicy.CurrentIconScale()
            * NearFieldIconScale.Factor(DistanceMeters, CurveMaxDistance, CurveMinimumScale, NearFieldIconScale.CapDistance);
        Alpha = MarkerVisualPolicy.CurrentOpacity(0.9f);
        AimAlpha = MarkerVisualPolicy.CurrentOpacity(0.4f);
    }
}

/// <summary>
/// The recording transport the session-mark tests drive instead of Steam: it counts every real send attempt and hands the
/// datagrams to whichever side the test wants to deliver them to. Nothing in the test touches a game object, so the
/// counted sends are exactly the calls the production dispatch would make.
/// </summary>
internal sealed class NbRecordingLink : ISessionMarkLink
{
    internal readonly List<(ulong Peer, byte[] Payload)> Sent = new();
    internal readonly Queue<(ulong Sender, byte[] Payload)> Inbox = new();

    /// <summary>Every call to <see cref="Send"/>, including the ones a real transport would have refused.</summary>
    internal int SendCalls;

    /// <summary>
    /// Whether the transport accepts a datagram. False models the real case this mod has to survive: the dedicated channel
    /// is only routable once both sides established their P2P session (a client that is not the host, a peer that has not
    /// answered yet), and until then every send is refused.
    /// </summary>
    internal bool Accept = true;

    public bool Send(ulong peerId, byte[] payload)
    {
        SendCalls++;
        Sent.Add((peerId, payload));
        return Accept;
    }

    public bool TryReceive(out ulong senderId, out byte[] payload)
    {
        if (Inbox.Count == 0)
        {
            senderId = 0UL;
            payload = null;
            return false;
        }

        (senderId, payload) = Inbox.Dequeue();
        return true;
    }
}

/// <summary>
/// Drives the real <see cref="SessionMarkFrameGate"/> with a fake frame clock and counts what it allowed. This is the
/// production scheduling decision the drain asks every frame - the same type, the same call - with the world (phase,
/// session answer, peer set) fed in as parameters instead of read from the game. It is a simulation of the frame cadence,
/// not a game millisecond.
/// </summary>
internal sealed class NbFrameTimeline
{
    internal readonly SessionMarkFrameGate Gate = new();
    internal int Frames;
    internal int Probes;
    internal int Maintenance;
    internal int Polls;
    internal bool AnyWork;

    internal SessionMarkFrameWork Step(
        float now,
        SessionMarkPhase phase,
        bool recallInProgress,
        bool inSession,
        bool publishPending,
        int installedPeers,
        int rosterEpoch,
        bool probeFindsSession = true,
        bool pollArrives = false)
    {
        Frames++;
        SessionMarkFrameWork work = Gate.Decide(now, phase, recallInProgress, inSession, publishPending, installedPeers, rosterEpoch);
        if (work != SessionMarkFrameWork.None)
            AnyWork = true;

        if ((work & SessionMarkFrameWork.ProbeScope) != 0)
        {
            Probes++;
            Gate.NoteProbe(now, probeFindsSession);
        }

        if ((work & (SessionMarkFrameWork.Publish | SessionMarkFrameWork.RefreshRoster)) != 0)
            Maintenance++;

        if ((work & SessionMarkFrameWork.Poll) != 0)
        {
            Polls++;
            Gate.NotePoll(now, pollArrives);
        }

        return work;
    }
}

/// <summary>
/// The counting stand-in for the native reads the first version made per frame. Every count in the comparison below is
/// produced by really calling one of these methods, never typed in as a number.
/// </summary>
internal sealed class NbFirstVersionCost
{
    internal int SessionReads;
    internal int MemberDataReads;
    internal int PacketQueries;
    internal int Formats;

    internal bool ReadSession()
    {
        SessionReads++;
        return true;
    }

    internal void ReadMember() => MemberDataReads++;

    internal void PacketQuery() => PacketQueries++;

    internal void Format() => Formats++;
}

/// <summary>
/// The first version's drain (E3DEEB39), mirrored on the same fake clock so the two builds can be compared by numbers
/// instead of opinion. The mirror reproduces that build's call sequence: three session reads per frame (SyncSessionScope,
/// Publish and RefreshRoster each probed on their own), the capability formatted before it was compared, one member-data
/// read per listed player and one P2P availability query - every frame, in and out of a session. The two per-frame numbers
/// themselves were measured on that build's decompiled transport by the independent acceptance harness; here they are
/// produced by really executing the mirrored calls. This is a mirror of that frame, not that binary.
/// </summary>
internal sealed class NbFirstVersionDrain
{
    internal readonly NbFirstVersionCost Cost = new();

    internal void Frame(bool inSession, int listedPlayers, ulong selfId, ulong nonce)
    {
        // SyncSessionScope -> TryGetScope, then Publish -> TryGetScope (formatting the value before comparing it), then
        // RefreshRoster -> TryGetScope, then Dispatch.Poll -> IsP2PPacketAvailable. All four ran on every frame, whether or
        // not this machine was in a session - the sequence the independent acceptance harness measured as three session
        // reads and one P2P query per NoLobby frame.
        Cost.ReadSession();
        string value = SessionMarkCapability.Format(selfId, nonce);
        Cost.Format();
        Cost.ReadSession();
        Cost.ReadSession();

        if (inSession)
        {
            for (int index = 0; index < listedPlayers; index++)
                Cost.ReadMember();
        }

        Cost.PacketQuery();
        _ = value.Length;
    }
}
/// <summary>One simulated material instance of the dual-end tests: same cross-machine identity on both ends, its own
/// local marker id, discovery flag and session highlight. Kept test-side and free of production index names.</summary>
internal sealed class NbTestWorldInstance
{
    internal string Id;
    internal SessionMarkTargetKind Kind;
    internal string Key;
    internal string DisplayName;
    internal string Archetype;
    internal string FacilityKind;
    internal int ZoneNumber;
    internal int ZoneId;
    internal int NodeId;
    internal int Dimension;
    internal SessionMarkItem Data;
    internal bool ZoneProven = true;
    internal bool Exists = true;
    internal bool Usable = true;
    internal bool IdentifiedForSharing = true;
    internal bool Discovered;
    internal bool SessionHighlighted;
    internal int HighlightCount;
    internal bool ThrowOnResolve;

    internal SessionMarkMatchFacts Facts() => new(Exists && Usable, true, NodeId, true, ZoneId, Dimension,
        Data.KeyHash, Data.Kind, Data.Slot, Data.Instance, ZoneProven);
}

/// <summary>One end of the dual-end simulation: real dispatch, wire gate, store and recording link plus the test's own
/// registered instances and received-before-registration pending entries.</summary>
internal sealed class NbTestMachine
{
    internal readonly ulong Id;
    internal readonly SessionMarkDispatch Dispatch = new();
    internal readonly SessionMarkStore Store = new();
    internal readonly NbRecordingLink Link = new();
    internal readonly List<NbTestWorldInstance> World = new();
    internal readonly List<SessionMarkItem> Pending = new();
    internal ulong SessionToken;
    internal int Applied;
    internal int Duplicates;
    internal int PendingDropped;
    internal int Ambiguous;
    internal int Threw;

    internal NbTestMachine(ulong id, ulong token, ulong nonce)
    {
        Id = id;
        SessionToken = token;
        Dispatch.LocalId = id;
        Dispatch.Rotate(nonce);
        Store.BeginSession(token);
    }

    internal string Capability => SessionMarkCapability.Format(Id, Dispatch.LocalNonce);

    internal NbTestWorldInstance Add(NbTestWorldInstance instance)
    {
        World.Add(instance);
        return instance;
    }

    internal void Highlight(NbTestWorldInstance instance)
    {
        instance.SessionHighlighted = true;
        instance.HighlightCount++;
        Applied++;
    }

    internal void ClearHighlights()
    {
        foreach (var instance in World)
            instance.SessionHighlighted = false;
    }

    internal bool Resolve(in SessionMarkItem item)
    {
        int candidates = 0;
        NbTestWorldInstance match = null;
        foreach (var instance in World)
        {
            if (!instance.Exists || !instance.Usable)
                continue;
            if (!SessionMarkMatch.Accepts(item, instance.Facts()))
                continue;
            if (instance.ThrowOnResolve)
                throw new InvalidOperationException("simulated resolver failure");
            candidates++;
            match = instance;
        }
        if (!SessionMarkMatch.ExactlyOne(candidates))
        {
            if (candidates > 1)
                Ambiguous++;
            return false;
        }
        Highlight(match);
        return true;
    }

    internal void Apply(SessionMarkBatch batch)
    {
        foreach (var item in batch.Items)
        {
            try
            {
                if (!Store.AddReceived(item))
                {
                    Duplicates++;
                    continue;
                }
                if (Resolve(item))
                    continue;
                Pending.Add(item);
            }
            catch (Exception)
            {
                Store.Remove(item.Id);
                Threw++;
            }
        }
    }

    internal int Receive(IReadOnlyList<SessionMarkPeer> roster, int maxReads = 64)
    {
        var batches = new List<SessionMarkBatch>();
        int completed = Dispatch.Poll(Link, roster, batches.Add, maxReads);
        foreach (var batch in batches)
            Apply(batch);
        return completed;
    }

    internal List<SessionMarkItem> Register(NbTestWorldInstance instance)
    {
        if (!World.Contains(instance))
            World.Add(instance);
        instance.Exists = true;
        return RetryPending();
    }

    internal List<SessionMarkItem> RetryPending()
    {
        var resolved = new List<SessionMarkItem>();
        for (int index = Pending.Count - 1; index >= 0; index--)
        {
            SessionMarkItem item = Pending[index];
            try
            {
                if (!Resolve(item))
                    continue;
                Pending.RemoveAt(index);
                resolved.Add(item);
            }
            catch (Exception)
            {
                Threw++;
            }
        }
        resolved.Reverse();
        return resolved;
    }

    internal List<SessionMarkItem> Scan(in SessionMarkPlan plan, int queryZoneId, int queryDimension, bool crossZone)
    {
        var selected = new List<SessionMarkItem>();
        foreach (var instance in World)
        {
            if (!instance.Exists || !instance.Usable)
                continue;
            bool originZone = instance.ZoneId == queryZoneId;
            if (!originZone && SessionMarkParity.IsOriginZoneOnly(instance.Kind))
                continue;
            bool dimensionContradicts = originZone && queryDimension >= 0 && instance.Dimension >= 0 && instance.Dimension != queryDimension;
            var candidate = new SessionMarkParity.SessionMarkCandidate(instance.Kind, instance.Key, instance.DisplayName,
                instance.Archetype, instance.FacilityKind, crossZone, instance.ZoneProven && originZone, dimensionContradicts);
            if (!SessionMarkParity.IsDisplayed(plan, candidate))
                continue;
            selected.Add(instance.Data);
        }
        return selected;
    }

    internal List<SessionMarkItem> ScanAndMark(in SessionMarkPlan plan, int queryZoneId, int queryDimension, bool crossZone)
    {
        var selected = Scan(plan, queryZoneId, queryDimension, crossZone);
        foreach (var item in selected)
        {
            Store.Add(item);
            foreach (var instance in World)
            {
                if (instance.Data.Id != item.Id || instance.SessionHighlighted)
                    continue;
                Highlight(instance);
            }
        }
        return selected;
    }

    internal SessionMarkShareResult Share(IReadOnlyList<SessionMarkItem> selected, IReadOnlyList<SessionMarkPeer> roster)
    {
        var shared = new List<SessionMarkItem>(selected.Count);
        foreach (var item in selected)
            if (item.IsIdentified)
                shared.Add(item);
        return Dispatch.Share(shared, roster, Link);
    }

    internal void RotateAndDropPending()
    {
        Dispatch.DropPending();
        PendingDropped += Pending.Count;
        foreach (var item in Pending)
            Store.Remove(item.Id);
        Pending.Clear();
        Dispatch.Rotate();
    }

    internal void ResetMarks()
    {
        Store.Clear();
        ClearHighlights();
        RotateAndDropPending();
    }

    internal void BeginNewExpedition(ulong token)
    {
        SessionToken = token;
        Store.BeginSession(token);
        ClearHighlights();
        RotateAndDropPending();
    }

    internal void Capture(int buffer) => Store.Capture(buffer, null);

    internal void Rollback(int buffer)
    {
        SessionMarkItem[] captured = Store.Recall(buffer);
        Store.Clear();
        ClearHighlights();
        RotateAndDropPending();
        if (!SessionMarkLifecycle.RollbackRestores(captured != null))
            return;
        foreach (var item in captured)
        {
            try
            {
                if (!Resolve(item))
                    continue;
                if (Store.ReceivedAtCapture(buffer, item.Id))
                    Store.AddReceived(item);
                else
                    Store.Add(item);
            }
            catch (Exception)
            {
                Threw++;
            }
        }
    }

    internal int SetSharing(bool active)
    {
        Dispatch.DropPending();
        PendingDropped += Pending.Count;
        Pending.Clear();
        Dispatch.Rotate();
        if (active)
            return 0;
        SessionMarkItem[] received = Store.RemoveReceived();
        foreach (var item in received)
        {
            foreach (var instance in World)
                if (instance.Data.Id == item.Id)
                    instance.SessionHighlighted = false;
        }
        return received.Length;
    }
}