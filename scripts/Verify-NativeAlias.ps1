<#
.SYNOPSIS
    Offline IL2CPP native-alias gate for a compiled ItemMarkerProMax / Harmony plugin DLL.

.DESCRIPTION
    Reads the plugin assembly's [HarmonyPatch] targets (by reflection, without running the plugin),
    resolves each target method against the game's BepInEx/interop assemblies, maps the resolved
    assembly + metadata token through BepInEx/interop/MethodAddressToToken.db and fails when two
    genuinely different target methods share one native address (or a target sits on a native entry
    the DB maps to multiple methods). Several patches on the same real target method are allowed.
    Missing DB, missing interop, unresolved/ambiguous targets and type-load failures all fail closed.

    Direct run against a packaged build (extract the zip first; the DLL is the inspected artifact):
        powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Verify-NativeAlias.ps1 `
            -Dll <extracted>\BepInEx\plugins\ItemMarkerProMax\ItemMarkerProMax.dll `
            -GameDir <game or Gale profile root containing BepInEx\interop\MethodAddressToToken.db>

    Exit codes: 0 pass, 1 native alias / gate failure, 2 inputs invalid or missing DB.

.PARAMETER WorkDir
    Temporary directory for the generated analyzer project and its log. Defaults to
    $env:PI_SCRATCH_DIR\itemmarker-native-alias-gate, or the system temp folder.
#>
param(
    [Parameter(Mandatory = $true)][string]$Dll,
    [string]$GameDir = 'C:\Program Files (x86)\Steam\steamapps\common\GTFO',
    [string]$DotnetExe = 'dotnet',
    [string]$WorkDir = ''
)
$ErrorActionPreference = 'Stop'

if (!(Test-Path -LiteralPath $Dll -PathType Leaf)) {
    Write-Output "NATIVE_ALIAS_GATE=FAIL reason=missing-dll path=$Dll"
    exit 2
}
$dllPath = (Resolve-Path -LiteralPath $Dll).Path
if (!(Test-Path -LiteralPath $GameDir -PathType Container)) {
    Write-Output "NATIVE_ALIAS_GATE=FAIL reason=missing-gamedir path=$GameDir"
    exit 2
}
$gamePath = (Resolve-Path -LiteralPath $GameDir).Path
$interop = Join-Path $gamePath 'BepInEx\interop'
$db = Join-Path $interop 'MethodAddressToToken.db'
if (!(Test-Path -LiteralPath $db -PathType Leaf)) {
    Write-Output "NATIVE_ALIAS_GATE=FAIL reason=missing-db path=$db"
    exit 2
}
if (@(Get-ChildItem -LiteralPath $interop -Filter '*.dll' -File).Count -eq 0) {
    Write-Output "NATIVE_ALIAS_GATE=FAIL reason=no-interop-assemblies path=$interop"
    exit 2
}

if ([string]::IsNullOrWhiteSpace($WorkDir)) {
    if ($env:PI_SCRATCH_DIR) { $WorkDir = Join-Path $env:PI_SCRATCH_DIR 'itemmarker-native-alias-gate' }
    else { $WorkDir = Join-Path ([IO.Path]::GetTempPath()) 'ItemMarkerProMax-native-alias-gate' }
}
$workPath = [IO.Path]::GetFullPath($WorkDir)
$srcDir = Join-Path $workPath 'src'
[IO.Directory]::CreateDirectory($srcDir) | Out-Null
$programPath = Join-Path $srcDir 'Program.cs'
$projectPath = Join-Path $srcDir 'NativeAliasGate.csproj'
$utf8 = New-Object System.Text.UTF8Encoding($false)

$program = @'
using System.Reflection;
using System.Runtime.Loader;
using System.Text;

// Offline IL2CPP native-alias gate for a compiled BepInEx/Harmony plugin.
// Reads the plugin DLL metadata, resolves every [HarmonyPatch] target against the
// current game's BepInEx/interop assemblies, maps each target through
// MethodAddressToToken.db and rejects a native entry shared by different real methods.

if (args.Length < 2) { Console.Error.WriteLine("usage: aliasgate <plugin.dll> <gameDir> [logPath]"); return 2; }
string dll = Path.GetFullPath(args[0]);
string gameDir = Path.GetFullPath(args[1]);
string logPath = args.Length > 2 ? Path.GetFullPath(args[2]) : null;

var outLines = new List<string>();
var failures = new List<string>();
void Say(string s) { outLines.Add(s); Console.WriteLine(s); }
int Finish(int code)
{
    if (logPath != null)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(logPath)!); File.WriteAllText(logPath, string.Join(Environment.NewLine, outLines) + Environment.NewLine, new UTF8Encoding(false)); }
        catch (Exception e) { Console.Error.WriteLine("LOG_WRITE_FAIL " + e.Message); if (code == 0) code = 1; }
    }
    return code;
}

if (!File.Exists(dll)) { Say("GATE=FAIL"); Say("ERROR missing plugin DLL: " + dll); return Finish(2); }
string interop = Path.Combine(gameDir, "BepInEx", "interop");
string core = Path.Combine(gameDir, "BepInEx", "core");
string dbPath = Path.Combine(interop, "MethodAddressToToken.db");
if (!File.Exists(dbPath)) { Say("GATE=FAIL"); Say("ERROR missing MethodAddressToToken.db: " + dbPath); return Finish(2); }
if (!Directory.Exists(interop)) { Say("GATE=FAIL"); Say("ERROR missing interop directory: " + interop); return Finish(2); }

// ---- MethodAddressToToken.db ----
int na, nm; List<string> simple = new(); List<ulong> addrs = new(); List<(uint tok, uint ai)> toks = new();
try
{
    using var br = new BinaryReader(File.OpenRead(dbPath));
    string magic = Encoding.ASCII.GetString(br.ReadBytes(4));
    int ver = br.ReadInt32();
    na = br.ReadInt32(); nm = br.ReadInt32(); int doff = br.ReadInt32();
    if (magic != "UMTM" || ver != 1 || na <= 0 || nm <= 0) throw new InvalidDataException($"bad header magic={magic} ver={ver} na={na} nm={nm}");
    long fileLen = br.BaseStream.Length;
    int R7()
    {
        int r = 0, s = 0;
        for (int i = 0; i < 5; i++)
        {
            if (br.BaseStream.Position >= fileLen) throw new EndOfStreamException();
            byte b = br.ReadByte();
            r |= (b & 0x7f) << s;
            if ((b & 0x80) == 0) return r;
            s += 7;
        }
        throw new InvalidDataException("varint too long");
    }
    var names = new List<string>(na);
    for (int i = 0; i < na; i++)
    {
        int n = R7();
        if (n < 0 || br.BaseStream.Position + n > fileLen) throw new InvalidDataException("bad name length");
        names.Add(Encoding.UTF8.GetString(br.ReadBytes(n)));
    }
    simple = names.Select(x => x.Split(',')[0].Trim()).ToList();
    if (br.BaseStream.Position + (long)nm * 16 != fileLen) throw new InvalidDataException($"size mismatch pos={br.BaseStream.Position} nm={nm} len={fileLen}");
    for (int i = 0; i < nm; i++) addrs.Add(br.ReadUInt64());
    for (int i = 0; i < nm; i++) toks.Add((br.ReadUInt32(), br.ReadUInt32()));
    int badAi = toks.Count(t => t.ai >= (uint)na);
    if (badAi != 0) throw new InvalidDataException($"bad assembly index count={badAi}");
    Say($"DB magic={magic} ver={ver} asm={na} methods={nm} distinctAddr={addrs.Distinct().Count()} path={dbPath}");
}
catch (Exception e)
{
    Say("GATE=FAIL");
    Say("ERROR invalid MethodAddressToToken.db: " + e.Message);
    return Finish(2);
}

var byAddr = new Dictionary<ulong, List<(uint tok, uint ai)>>();
var byAT = new Dictionary<string, (ulong addr, uint tok, uint ai)>(StringComparer.Ordinal);
var tokOnly = new Dictionary<uint, List<(ulong addr, uint ai)>>();
for (int i = 0; i < nm; i++)
{
    uint tok = toks[i].tok, ai = toks[i].ai; ulong addr = addrs[i];
    if (!byAddr.TryGetValue(addr, out var list)) { list = new List<(uint, uint)>(); byAddr[addr] = list; }
    list.Add((tok, ai));
    string k = simple[(int)ai] + "|" + tok;
    if (!byAT.ContainsKey(k)) byAT[k] = (addr, tok, ai);
    if (!tokOnly.TryGetValue(tok, out var tl)) { tl = new List<(ulong, uint)>(); tokOnly[tok] = tl; }
    tl.Add((addr, ai));
}

// ---- dependency probing (interop + core + plugin dirs, read-only) ----
var depMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
void Index(string dir)
{
    if (!Directory.Exists(dir)) return;
    foreach (var p in Directory.EnumerateFiles(dir, "*.dll", SearchOption.TopDirectoryOnly))
    {
        string n = Path.GetFileNameWithoutExtension(p);
        if (!depMap.ContainsKey(n)) depMap[n] = p;
    }
}
Index(Path.GetDirectoryName(dll)!);
Index(interop);
Index(core);
try
{
    string plugins = Path.Combine(gameDir, "BepInEx", "plugins");
    if (Directory.Exists(plugins))
        foreach (var p in Directory.EnumerateFiles(plugins, "*.dll", SearchOption.AllDirectories))
        {
            string n = Path.GetFileNameWithoutExtension(p);
            if (!depMap.ContainsKey(n)) depMap[n] = p;
        }
} catch (Exception) { }
AssemblyLoadContext.Default.Resolving += (ctx, name) =>
{
    if (name.Name != null && depMap.TryGetValue(name.Name, out var p)) return ctx.LoadFromAssemblyPath(p);
    return null;
};

// ---- load the actual plugin DLL ----
Assembly plugin;
try { plugin = Assembly.LoadFrom(dll); }
catch (Exception e) { Say("GATE=FAIL"); Say("ERROR plugin DLL is not a loadable managed assembly: " + e.GetType().Name + ": " + e.Message); return Finish(2); }
Type[] types;
try { types = plugin.GetTypes(); }
catch (ReflectionTypeLoadException ex)
{
    types = ex.Types.Where(t => t != null).ToArray()!;
    var msgs = ex.LoaderExceptions.Where(e => e != null).Select(e => e!.Message).Distinct().Take(3).ToList();
    Say("GATE=FAIL");
    Say("ERROR type load incomplete (cannot prove all Harmony patches were inspected): " + string.Join(" | ", msgs));
    return Finish(2);
}
Say($"DLL {dll} assembly={plugin.GetName().Name} version={plugin.GetName().Version} types={types.Length}");
if (types.Length == 0) { Say("GATE=FAIL"); Say("ERROR no types in plugin assembly"); return Finish(2); }

static bool IsHarmonyAttr(CustomAttributeData a) => a.AttributeType.Namespace == "HarmonyLib" && (a.AttributeType.Name == "HarmonyPatch" || a.AttributeType.Name == "HarmonyPatchAttribute");
static bool MatchSignature(MethodInfo m, Type[] at)
{
    var ps = m.GetParameters();
    if (ps.Length != at.Length) return false;
    for (int i = 0; i < ps.Length; i++)
    {
        var pt = ps[i].ParameterType;
        if (pt.IsByRef) pt = pt.GetElementType()!;
        var want = at[i];
        if (pt != want) return false;
    }
    return true;
}

int patchCount = 0;
var targets = new List<Target>();
foreach (var pt in types.OrderBy(t => t.FullName, StringComparer.Ordinal))
{
    var typeAttrs = pt.GetCustomAttributesData().Where(IsHarmonyAttr).ToList();
    var declared = pt.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
    var methodAttrs = declared.SelectMany(m => m.GetCustomAttributesData().Where(IsHarmonyAttr).Select(a => (m, a))).ToList();
    if (typeAttrs.Count == 0 && methodAttrs.Count == 0) continue;
    var entries = new List<(MethodInfo patchMethod, List<CustomAttributeData> attrs)>();
    if (methodAttrs.Count > 0)
    {
        var grouped = methodAttrs.GroupBy(x => x.m);
        foreach (var g in grouped) entries.Add((g.Key, typeAttrs.Concat(g.Select(x => x.a)).ToList()));
    }
    else
    {
        var pm = declared.FirstOrDefault(m => m.Name is "Prefix" or "Postfix" or "Transpiler" or "Finalizer" or "Prepare");
        entries.Add((pm, typeAttrs));
    }
    foreach (var (pm, attrs) in entries)
    {
        Type dt = null; string mn = null; Type[] ats = null; string methodType = null;
        foreach (var a in attrs)
        {
            var ca = a.ConstructorArguments; var cp = a.Constructor.GetParameters();
            for (int i = 0; i < cp.Length && i < ca.Count; i++)
            {
                var p = cp[i]; var v = ca[i].Value;
                if (p.ParameterType == typeof(Type)) dt = (Type)v;
                else if (p.ParameterType == typeof(string))
                {
                    if (p.Name == "methodName" || mn == null) mn = (string)v;
                }
                else if (p.ParameterType == typeof(Type[])) ats = (Type[])v;
                else if (p.ParameterType.Name == "MethodType") methodType = v?.ToString();
            }
            foreach (var nx in a.NamedArguments)
            {
                if (nx.MemberName == "methodName") mn = (string)nx.TypedValue.Value;
                else if (nx.MemberName == "declaringType") dt = (Type)nx.TypedValue.Value;
                else if (nx.MemberName == "argumentTypes") ats = (Type[])nx.TypedValue.Value;
                else if (nx.MemberName == "methodType") methodType = nx.TypedValue.Value?.ToString();
            }
        }
        string patchLabel = pt.FullName + "." + (pm?.Name ?? "?");
        if (dt == null) { failures.Add($"UNRESOLVED {patchLabel}: no declaringType"); continue; }
        string wantName = mn;
        if (methodType != null && methodType != "Normal")
        {
            if (methodType == "Constructor") wantName = ".ctor";
            else if (methodType == "StaticConstructor") wantName = ".cctor";
            else if (methodType == "Getter") wantName = "get_" + mn;
            else if (methodType == "Setter") wantName = "set_" + mn;
            else { failures.Add($"UNRESOLVED {patchLabel}: unsupported methodType={methodType}"); continue; }
        }
        if (wantName == null) { failures.Add($"UNRESOLVED {patchLabel}: no methodName for {dt.FullName}"); continue; }
        var cands = new List<MethodInfo>();
        for (var t = dt; t != null; t = t.BaseType)
        {
            var ds = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(m => m.Name == wantName && (ats == null || MatchSignature(m, ats))).ToList();
            if (ds.Count > 0) { cands.AddRange(ds); break; }
        }
        if (cands.Count != 1)
        {
            failures.Add($"UNRESOLVED {patchLabel}: {dt.FullName}.{wantName} candidates={cands.Count} (missing or ambiguous overload)");
            continue;
        }
        var tg = cands[0];
        string asmName = tg.Module.Assembly.GetName().Name!;
        string modName = tg.Module.Name;
        uint tok = (uint)tg.MetadataToken;
        bool found = byAT.TryGetValue(asmName + "|" + tok, out var rec);
        if (!found) found = byAT.TryGetValue(modName + "|" + tok, out rec);
        if (!found)
        {
            if (tokOnly.TryGetValue(tok, out var tl) && tl.Count == 1)
            {
                rec = (tl[0].addr, tok, tl[0].ai);
                var ai = tl[0].ai;
                found = true;
                Say($"NOTE token-only mapping {patchLabel} {asmName}/0x{tok:x8} -> asm={simple[(int)ai]} addr=0x{rec.addr:x16}");
            }
        }
        string sig = tg.DeclaringType!.FullName + "." + tg.Name + "(" + string.Join(",", tg.GetParameters().Select(p => p.ParameterType.Name)) + ")";
        if (!found)
        {
            failures.Add($"UNRESOLVED {patchLabel} -> {sig}: token 0x{tok:x8} not in MethodAddressToToken.db for {asmName} (token aliases across DB={((tokOnly.TryGetValue(tok, out var q)) ? q.Count : 0)})");
            continue;
        }
        int aliases = byAddr.TryGetValue(rec.addr, out var al) ? al.Count : 0;
        bool over = tg.IsVirtual && tg.GetBaseDefinition() != tg;
        string identity = asmName + "|0x" + tok.ToString("x8");
        targets.Add(new Target { PatchLabel = patchLabel, Sig = sig, Asm = asmName, Tok = tok, Addr = rec.addr, Aliases = aliases, Identity = identity });
        patchCount++;
        Say($"TARGET {patchLabel} -> {sig} | asm={asmName} tok=0x{tok:x8} addr=0x{rec.addr:x16} aliases={aliases} override={over}");
    }
}
Say($"TARGET_COUNT={patchCount}");

if (patchCount == 0 && failures.Count == 0) failures.Add("NO_HARMONY_TARGETS: the DLL declares no resolvable Harmony patch target");
foreach (var f in failures) Say("FAIL " + f);

// ---- native entry collisions between genuinely different resolved target methods ----
int collisionCount = 0;
foreach (var grp in targets.GroupBy(t => t.Addr).OrderBy(g => g.Key))
{
    var distinct = grp.GroupBy(t => t.Identity, StringComparer.Ordinal).ToList();
    if (distinct.Count > 1)
    {
        collisionCount++;
        Say($"NATIVE_ALIAS_COLLISION addr=0x{grp.Key:x16} aliases={grp.First().Aliases} distinctTargets={distinct.Count} patches={grp.Count()}");
        foreach (var d in distinct)
        {
            var t = d.First();
            var patches = grp.Where(x => x.Identity == d.Key).Select(x => x.PatchLabel).OrderBy(x => x, StringComparer.Ordinal);
            Say($"  TARGET {t.Sig} asm={t.Asm} tok=0x{t.Tok:x8} | {string.Join(", ", patches)}");
        }
    }
}
if (collisionCount > 0) failures.Add($"{collisionCount} native entry collision(s)");

// A single patch on a native entry that the DB itself maps to multiple real methods is also unsafe.
int sharedSingle = 0;
foreach (var grp in targets.Where(t => t.Aliases > 1).GroupBy(t => t.Addr))
{
    if (grp.Select(t => t.Identity).Distinct().Count() > 1) continue; // already reported as collision
    sharedSingle++;
    var t = grp.First();
    Say($"NATIVE_SHARED_ENTRY addr=0x{grp.Key:x16} aliases={t.Aliases} target={t.Sig} asm={t.Asm} tok=0x{t.Tok:x8} patches={string.Join(", ", grp.Select(x => x.PatchLabel).Distinct())}");
}
if (sharedSingle > 0) failures.Add($"{sharedSingle} target(s) on a native entry shared by multiple DB methods");

if (failures.Count > 0)
{
    Say("GATE=FAIL");
    Say($"FAILURES={failures.Count} TARGETS={patchCount} COLLISIONS={collisionCount} SHARED_SINGLE={sharedSingle}");
    foreach (var f in failures) Say("REASON " + f);
    return Finish(1);
}
Say($"GATE=PASS TARGETS={patchCount} DISTINCT_TARGETS={targets.Select(t => t.Identity).Distinct().Count()} DISTINCT_ADDRS={targets.Select(t => t.Addr).Distinct().Count()}");
return Finish(0);

sealed class Target
{
    public string PatchLabel, Sig, Asm, Identity;
    public uint Tok;
    public ulong Addr;
    public int Aliases;
}
'@

$project = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>disable</Nullable>
    <AssemblyName>NativeAliasGate</AssemblyName>
    <RootNamespace>NativeAliasGate</RootNamespace>
    <SatelliteResourceLanguages>en</SatelliteResourceLanguages>
  </PropertyGroup>
</Project>
'@

if (!(Test-Path -LiteralPath $programPath) -or [IO.File]::ReadAllText($programPath) -ne $program) {
    [IO.File]::WriteAllText($programPath, $program, $utf8)
}
if (!(Test-Path -LiteralPath $projectPath) -or [IO.File]::ReadAllText($projectPath) -ne $project) {
    [IO.File]::WriteAllText($projectPath, $project, $utf8)
}

$logPath = Join-Path $workPath 'native-alias-gate.log'
$oldHome = $env:DOTNET_CLI_HOME
$oldSkip = $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE
$oldTelemetry = $env:DOTNET_CLI_TELEMETRY_OPTOUT
try {
    $env:DOTNET_CLI_HOME = Join-Path $workPath 'dotnet-home'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

    & $DotnetExe build $projectPath -c Release -v minimal --nologo
    $buildCode = $LASTEXITCODE
    if ($buildCode -ne 0) {
        Write-Output "NATIVE_ALIAS_GATE=FAIL reason=analyzer-build exit=$buildCode"
        exit $buildCode
    }
    $analyzer = Join-Path $srcDir 'bin\Release\net8.0\NativeAliasGate.dll'
    if (!(Test-Path -LiteralPath $analyzer -PathType Leaf)) {
        Write-Output "NATIVE_ALIAS_GATE=FAIL reason=missing-analyzer path=$analyzer"
        exit 2
    }
    & $DotnetExe $analyzer $dllPath $gamePath $logPath
    $gateCode = $LASTEXITCODE
}
finally {
    if ($null -eq $oldHome) { Remove-Item Env:DOTNET_CLI_HOME -ErrorAction SilentlyContinue } else { $env:DOTNET_CLI_HOME = $oldHome }
    if ($null -eq $oldSkip) { Remove-Item Env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE -ErrorAction SilentlyContinue } else { $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = $oldSkip }
    if ($null -eq $oldTelemetry) { Remove-Item Env:DOTNET_CLI_TELEMETRY_OPTOUT -ErrorAction SilentlyContinue } else { $env:DOTNET_CLI_TELEMETRY_OPTOUT = $oldTelemetry }
}

if ($gateCode -ne 0) {
    Write-Output "NATIVE_ALIAS_GATE=FAIL exit=$gateCode dll=$dllPath log=$logPath"
    exit $gateCode
}
Write-Output "NATIVE_ALIAS_GATE=PASS dll=$dllPath log=$logPath"
exit 0
