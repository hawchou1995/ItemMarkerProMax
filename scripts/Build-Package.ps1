param(
    [string]$DotnetExe = 'dotnet',
    [string]$GameDir = 'C:\Program Files (x86)\Steam\steamapps\common\GTFO',
    [string]$UpstreamDir = '',
    [string]$OutputFile = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

& (Join-Path $PSScriptRoot 'Verify.ps1') -DotnetExe $DotnetExe -GameDir $GameDir -UpstreamDir $UpstreamDir

$dll = Join-Path $root 'bin\Release\ItemMarkerProMax.dll'
$packageFiles = Join-Path $root 'Thunderstore'
$stage = Join-Path $env:PI_SCRATCH_DIR ('itemmarker-package-stage-' + [guid]::NewGuid().ToString('N'))
$pluginStage = Join-Path $stage 'BepInEx\plugins\ItemMarkerProMax'

New-Item -ItemType Directory -Path $pluginStage | Out-Null
foreach ($name in @('manifest.json', 'README.md', 'CHANGELOG.md', 'icon.png')) {
    Copy-Item -LiteralPath (Join-Path $packageFiles $name) -Destination $stage
}
Copy-Item $dll $pluginStage
Copy-Item (Join-Path $root 'Assets') $pluginStage -Recurse
Copy-Item (Join-Path $root 'Settings') $pluginStage -Recurse

$allowed = '^(manifest\.json|README\.md|CHANGELOG\.md|icon\.png|BepInEx/plugins/ItemMarkerProMax/ItemMarkerProMax\.dll|BepInEx/plugins/ItemMarkerProMax/Assets/icons/(?:[^/]+\.png|[^/]+/[^/]+\.png)|BepInEx/plugins/ItemMarkerProMax/Settings/ItemInLevelMarkerDefinitions\.json)$'
foreach ($file in Get-ChildItem $stage -File -Recurse) {
    $rel = $file.FullName.Substring($stage.Length + 1).Replace('\', '/')
    if ($rel -notmatch $allowed) { throw "Unexpected package member: $rel" }
    if ($file.Extension -in '.md', '.json') {
        $packageText = (Get-Content $file.FullName -Raw).Replace('%USERPROFILE%/AppData/LocalLow/GTFO_HawCore/ItemMarkerProMax.cfg', '<HAWCORE_GLOBAL_CONFIG>')
        $bs = [string][char]92
        if ($packageText -match ('[A-Za-z]:' + $bs + '|PI_SCRATCH_DIR|AppData[' + $bs + '/]')) { throw 'Private absolute path in package text' }
    }
}

$packageVersion = (Get-Content (Join-Path $stage 'manifest.json') -Raw | ConvertFrom-Json).version_number
if (!$OutputFile) { $OutputFile = Join-Path $root ("artifacts\ItemMarkerProMax-$packageVersion.zip") }
if (Test-Path $OutputFile) { throw 'Package exists; supply a different -OutputFile to preserve prior artifact' }
[IO.Directory]::CreateDirectory((Split-Path ([IO.Path]::GetFullPath($OutputFile)))) | Out-Null
[string[]]$names = @(Get-ChildItem -LiteralPath $stage -Recurse -File | ForEach-Object { $_.FullName.Substring($stage.Length + 1).Replace('\', '/') })
[Array]::Sort($names, [StringComparer]::Ordinal)
$stream = [IO.File]::Open($OutputFile, [IO.FileMode]::CreateNew, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
try {
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        $timestamp = [DateTimeOffset]::new(2026, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
        foreach ($name in $names) {
            $entry = $zip.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = $timestamp
            $inputFile = [IO.File]::OpenRead((Join-Path $stage $name))
            try {
                $outputEntry = $entry.Open()
                try { $inputFile.CopyTo($outputEntry) } finally { $outputEntry.Dispose() }
            } finally { $inputFile.Dispose() }
        }
    } finally { $zip.Dispose() }
} finally { $stream.Dispose() }

$check = Join-Path $env:PI_SCRATCH_DIR ('itemmarker-package-check-' + [guid]::NewGuid().ToString('N'))
Expand-Archive $OutputFile $check
$readback = Join-Path $check 'BepInEx\plugins\ItemMarkerProMax\ItemMarkerProMax.dll'
if ((Get-FileHash $readback).Hash -ne (Get-FileHash $dll).Hash) { throw 'ZIP DLL hash mismatch' }
if (@(Get-ChildItem $check -Recurse -Filter '*.dll').Count -ne 1) { throw 'Package contains another DLL' }
$stagedHashes = @{}
foreach ($file in Get-ChildItem $stage -File -Recurse) {
    $stagedHashes[$file.FullName.Substring($stage.Length + 1)] = (Get-FileHash $file.FullName -Algorithm SHA256).Hash
}
$members = @(Get-ChildItem $check -File -Recurse)
foreach ($member in $members) {
    $rel = $member.FullName.Substring($check.Length + 1)
    if (!$stagedHashes.ContainsKey($rel)) { throw "ZIP member is not part of the staged tree: $rel" }
    if ((Get-FileHash $member.FullName -Algorithm SHA256).Hash -ne $stagedHashes[$rel]) { throw "ZIP member hash mismatch: $rel" }
}
$m = Get-Content (Join-Path $check 'manifest.json') -Raw | ConvertFrom-Json
if ($m.name -ne 'ItemMarkerProMax' -or $m.version_number -ne $packageVersion -or @($m.dependencies).Count -ne 2 -or $m.dependencies[0] -ne 'BepInEx-BepInExPack_GTFO-3.2.4' -or $m.dependencies[1] -ne 'HawChow-HawCore-1.3.28') { throw 'Readback manifest mismatch' }
if ((Get-FileHash (Join-Path $check 'manifest.json') -Algorithm SHA256).Hash -ne (Get-FileHash (Join-Path $packageFiles 'manifest.json') -Algorithm SHA256).Hash) { throw 'ZIP manifest differs from Thunderstore manifest' }

"PACKAGE=$OutputFile"
"PACKAGE_SHA256=$((Get-FileHash $OutputFile).Hash)"
"DLL_SHA256=$((Get-FileHash $dll).Hash)"
"ZIP_READBACK=PASS;FILES=$($members.Count);DLLS=1;ICONS=$(@($members | Where-Object { $_.Extension -eq '.png' -and $_.FullName -notlike '*icon.png' }).Count)"
