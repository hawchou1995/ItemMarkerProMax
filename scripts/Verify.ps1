param(
    [string]$DotnetExe = 'dotnet',
    [string]$GameDir = 'C:\Program Files (x86)\Steam\steamapps\common\GTFO',
    [string]$UpstreamDir = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

Write-Output '--- Minecraft sprite style gate'
& python -m unittest discover -s (Join-Path $root 'tests') -p 'test_minecraft_icon_style.py' -v
if ($LASTEXITCODE -ne 0) { throw 'Minecraft sprite style tests failed' }
Write-Output '--- Release build'
& $DotnetExe build (Join-Path $root 'ItemMarkerProMax.csproj') -c Release -v minimal "-p:GTFO_DIR=$GameDir"
if ($LASTEXITCODE -ne 0) { throw 'Release build failed' }

Write-Output '--- automated verification'
$testArgs = @('run', '--project', (Join-Path $root 'tests\ItemMarkerProMax.Tests.csproj'), '-c', 'Release', "-p:GTFO_DIR=$GameDir", '--', $root)
if ($UpstreamDir -ne '') { $testArgs += @('--upstream', $UpstreamDir) }
& $DotnetExe @testArgs
if ($LASTEXITCODE -ne 0) { throw 'Automated tests failed' }

Write-Output '--- package identity'
$m = Get-Content (Join-Path $root 'Thunderstore\manifest.json') -Raw | ConvertFrom-Json
if ($m.name -ne 'ItemMarkerProMax' -or $m.version_number -ne '1.5.6') { throw 'Package identity mismatch' }
if (@($m.dependencies).Count -ne 2 -or $m.dependencies[0] -ne 'BepInEx-BepInExPack_GTFO-3.2.4' -or $m.dependencies[1] -ne 'HawChow-HawCore-1.3.28') { throw 'Package must depend on BepInExPack_GTFO 3.2.4 and HawChow-HawCore-1.3.28' }
Write-Output '--- shipped assets'
$definitions = Get-Content (Join-Path $root 'Settings\ItemInLevelMarkerDefinitions.json') -Raw | ConvertFrom-Json -AsHashtable
if ($definitions.Count -ne 66) { throw "Expected 66 resource definitions, found $($definitions.Count)" }
$designSpec = Get-Content (Join-Path $root 'scripts\icon-designs.json') -Raw | ConvertFrom-Json
$designs = @($designSpec.designs)
if ($designs.Count -ne 43) { throw "Expected 43 icon designs, found $($designs.Count)" }
$designFiles = @{}
$designNeutral = @{}
$designByItem = @{}
foreach ($design in $designs) {
    $designFiles[$design.designId] = $design.iconFile
    $designNeutral[$design.designId] = [bool]$design.neutral
    foreach ($member in $design.memberItemIds) { $designByItem[[int]$member] = $design.designId }
}
if ($designByItem.Count -ne 66) { throw "Expected the 43 designs to cover 66 items, found $($designByItem.Count)" }
$mappedNames = @($definitions.Values | ForEach-Object {
    if (!$_.UseCustomIcon) { throw "Custom icon disabled for item $($_.ItemID)" }
    if ([string]::IsNullOrWhiteSpace($_.CustomIconFileName)) { throw "Custom icon filename missing for item $($_.ItemID)" }
    $designId = $designByItem[[int]$_.ItemID]
    if (!$designId) { throw "Item $($_.ItemID) has no icon design" }
    $expectedName = $designFiles[$designId]
    if ($_.CustomIconFileName -ne $expectedName) { throw "Unexpected runtime icon mapping for item $($_.ItemID): $($_.CustomIconFileName) expected $expectedName" }
    $tint = '{0:X2}{1:X2}{2:X2}' -f [int][math]::Round($_.Color.R * 255), [int][math]::Round($_.Color.G * 255), [int][math]::Round($_.Color.B * 255)
    if ($designNeutral[$designId]) {
        if ($tint -eq 'FFFFFF') { throw "Shared family member $($_.ItemID) must keep a tint" }
    } elseif ($tint -ne 'FFFFFF') { throw "Independent design item $($_.ItemID) must run a white tint, found #$tint" }
    $_.CustomIconFileName
})
$uniqueMappedNames = @($mappedNames | Sort-Object -Unique)
if ($uniqueMappedNames.Count -ne 43) { throw "Expected 43 runtime sprite files, found $($uniqueMappedNames.Count)" }
$sourceNames = @($designFiles.Values | Sort-Object -Unique)
Add-Type -AssemblyName System.Drawing
$iconsRoot = Join-Path $root 'Assets\icons'
$themeIconsTotal = 0
$iconManifest = Get-Content (Join-Path $root 'reports\icon-themes\icon-manifest.json') -Raw | ConvertFrom-Json
if ($iconManifest.model -ne 'Qwen-Image-2.1') { throw "Icon manifest model mismatch: $($iconManifest.model)" }
if (@($iconManifest.designs).Count -ne 43) { throw 'Icon manifest must record all 43 designs' }
$groups = @(Get-ChildItem $iconsRoot -Directory | ForEach-Object Name | Sort-Object)
if ($groups.Count -lt 1) { throw "No icon group folder exists under $iconsRoot" }
$builtInGroups = @('Helldivers2V2', 'Helldivers2', 'Minecraft')
foreach ($builtInGroup in $builtInGroups) {
    if ($groups -notcontains $builtInGroup) { throw "Built-in icon group missing: $builtInGroup" }
}
# Only a fresh cfg is seeded with the shipped default group (see the automated policy tests).
$selectionSource = Get-Content (Join-Path $root 'Framework\IconGroupSelection.cs') -Raw
if ($selectionSource -notmatch 'DefaultGroup = "Helldivers2V2"') { throw 'The resolver default icon group must be Helldivers2V2' }
$pluginSource = Get-Content (Join-Path $root 'Plugin.cs') -Raw
if ($pluginSource -notmatch 'ModuleConfig\.Bind\(SectionIcons, KeyIconGroup, boundIconGroupDefault, iconGroupDescription\)') { throw 'The IconGroup configuration must be bound on the HawCore global module config' }
if ($pluginSource -match '(?<![A-Za-z0-9_])(Config\.Bind\(|Config\.SettingChanged|Config\.Reload\(\)|Config\.ConfigReloaded|base\.Config)') { throw 'BasePlugin.Config must not be used; bind the HawCore module config (ModuleConfig)' }
if ($pluginSource -notmatch 'HawModule hawModule = HawSettings\.Register\(\s*ModuleId,\s*PluginInfo\.NAME,\s*"辅助"') { throw 'The mod must register the HawCore module entry with category 辅助' }
if ($pluginSource.IndexOf('ModuleConfig = hawModule.Config;') -gt $pluginSource.IndexOf('if (!hawModule.Active)')) { throw 'Settings must be bound before the disabled check so a disabled module stays editable' }
# The two new groups are locked to the package bytes they were copied from.
$helldiversHashManifest = Join-Path $root 'tests\helldivers-icons.json'
if (!(Test-Path $helldiversHashManifest)) { throw "Package hash baseline missing: $helldiversHashManifest" }
$helldiversHashes = Get-Content $helldiversHashManifest -Raw | ConvertFrom-Json

foreach ($theme in $groups) {
    $themeDir = Join-Path $iconsRoot $theme
    $icons = @(Get-ChildItem $themeDir -File -Filter '*.png')
    if ($icons.Count -eq 0) { throw "Icon group $theme contains no PNG files" }
    if ($builtInGroups -contains $theme) {
        # Every shipped group must stay exactly the 43-design set; any other group is a user drop-in.
        if ($icons.Count -ne 43) { throw "Expected the 43 design sprites in $theme, found $($icons.Count)" }
        $actualNames = @($icons | ForEach-Object Name | Sort-Object -Unique)
        if (Compare-Object -ReferenceObject $sourceNames -DifferenceObject $actualNames) { throw "Unexpected PNG set in $theme" }
        if ($theme -eq 'Minecraft') {
            # The generated report manifest documents the Minecraft design set; the two Helldivers 2 groups are
            # package assets with their own byte baseline (tests/helldivers-icons.json).
            if (@($iconManifest.sharedFamilies.$theme).Count -ne 7) { throw "Shared icon family manifest incomplete for $theme" }
            $sourceHashes = @($sourceNames | ForEach-Object { (Get-FileHash (Join-Path $themeDir $_) -Algorithm SHA256).Hash } | Sort-Object -Unique)
            if ($sourceHashes.Count -ne 43) { throw "Expected 43 distinct design sprites in $theme, found $($sourceHashes.Count)" }
        } else {
            $recordedHashes = $helldiversHashes.$theme
            if (@($recordedHashes.PSObject.Properties.Name).Count -ne 43) { throw "Package hash baseline incomplete for $theme" }
            foreach ($fileName in $actualNames) {
                if ((Get-FileHash (Join-Path $themeDir $fileName) -Algorithm SHA256).Hash -ne $recordedHashes.$fileName) { throw "Sprite bytes changed in ${theme}: $fileName" }
            }
        }
        foreach ($fileName in $uniqueMappedNames) {
            $iconPath = Join-Path $themeDir $fileName
            if (!(Test-Path $iconPath -PathType Leaf)) { throw "Referenced icon missing in ${theme}: $fileName" }
        }
    }
    foreach ($icon in $icons) {
        $bitmap = [Drawing.Bitmap]::FromFile($icon.FullName)
        try {
            if ($bitmap.Width -ne 256 -or $bitmap.Height -ne 256) { throw "Icon must be 256x256: $($icon.FullName)" }
            foreach ($point in @(@(0,0), @(255,0), @(0,255), @(255,255))) { if ($bitmap.GetPixel($point[0], $point[1]).A -ne 0) { throw "Icon corner is not transparent: $($icon.FullName)" } }
        } finally { $bitmap.Dispose() }
    }
    $themeIconsTotal += $icons.Count
}
$legacyIcons = @(Get-ChildItem $iconsRoot -File -Filter '*.png')
if ($legacyIcons.Count -ne 9) { throw "Expected the 9 preserved root icons, found $($legacyIcons.Count)" }
# the nine upstream root icons must keep their exact bytes, not just their count
$legacyManifest = Join-Path $root 'tests\legacy-root-icons.json'
if (!(Test-Path $legacyManifest)) { throw "Legacy root icon hash manifest missing: $legacyManifest" }
$legacyExpected = Get-Content $legacyManifest -Raw | ConvertFrom-Json
$legacyActualNames = @($legacyIcons | ForEach-Object Name | Sort-Object)
$legacyExpectedNames = @($legacyExpected.PSObject.Properties.Name | Sort-Object)
if (Compare-Object -ReferenceObject $legacyExpectedNames -DifferenceObject $legacyActualNames) { throw 'Legacy root icon set changed' }
foreach ($legacyIcon in $legacyIcons) {
    $legacyWant = $legacyExpected.($legacyIcon.Name)
    if ((Get-FileHash $legacyIcon.FullName -Algorithm SHA256).Hash -ne $legacyWant) { throw "Legacy root icon content changed: $($legacyIcon.Name)" }
}

Write-Output '--- Thunderstore list icon'
$iconPath = Join-Path $root 'Thunderstore\icon.png'
Add-Type -AssemblyName System.Drawing
$bytes = [IO.File]::ReadAllBytes($iconPath)
if ([Convert]::ToHexString($bytes[0..7]) -ne '89504E470D0A1A0A') { throw 'Icon is not PNG' }
$icon = [Drawing.Image]::FromFile($iconPath)
try { if ($icon.Width -ne 256 -or $icon.Height -ne 256) { throw 'Icon must be 256x256' } } finally { $icon.Dispose() }

$dll = Join-Path $root 'bin\Release\ItemMarkerProMax.dll'
Write-Output '--- native alias gate'
& (Join-Path $PSScriptRoot 'Verify-NativeAlias.ps1') -Dll $dll -GameDir $GameDir -DotnetExe $DotnetExe
if ($LASTEXITCODE -ne 0) { throw 'Native alias gate failed' }
"VERIFY=PASS;DEPENDENCIES=2;DEPENDENCY_LIST=BepInEx-BepInExPack_GTFO-3.2.4,HawChow-HawCore-1.3.28;DEFINITIONS=$($definitions.Count);GROUPS=$($groups.Count);BUILTIN_GROUPS=$($builtInGroups.Count);DEFAULT_GROUP=Helldivers2V2;THEME_ICONS=$themeIconsTotal;LEGACY_ROOT=$($legacyIcons.Count);ICON=PNG256x256RGBA"
"DLL_SHA256=$((Get-FileHash $dll -Algorithm SHA256).Hash)"
"DLL_FILEVERSION=$((Get-Item $dll).VersionInfo.FileVersion)"
