# Generate-ModelIconSources.ps1 - render the 43 Minecraft sprites with the local Qwen-Image-2.1 stack.
#
# Backend: the machine's ComfyUI 0.37.0 (native API, http://127.0.0.1:8188) driven with
# qwen-image-2.1-Q5_K_M.gguf + qwen3vl_8b_w4a8 text encoder (TextEncodeQwenImage21) +
# qwen_image_2.1_vae_bf16, 25 steps / cfg 1 / euler+simple / 1024x1024. No cloud API, no
# other image model, no reuse of the retired 1.1.3 art.
#
# One generation per design. A design that already produced a successful raw PNG is skipped,
# so an interrupted batch resumes without re-rolling anything.
#
#   pwsh -File scripts/Generate-ModelIconSources.ps1
#   pwsh -File scripts/Generate-ModelIconSources.ps1 -Only keycard,glowstick
param(
    [string]$ProjectRoot = (Split-Path $PSScriptRoot -Parent),
    [string]$Comfy = 'http://127.0.0.1:8188',
    [string]$RawRoot = '',
    [string]$Only = '',
    [int]$TimeoutSec = 900
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

if ($RawRoot -eq '') {
    if (!$env:PI_SCRATCH_DIR) { throw 'Set PI_SCRATCH_DIR or pass -RawRoot for the raw generation output' }
    $RawRoot = Join-Path $env:PI_SCRATCH_DIR 'itemmarker-icon-generation\v114'
}
$evidenceDir = Join-Path $RawRoot 'evidence'
New-Item -ItemType Directory -Force -Path $RawRoot, $evidenceDir | Out-Null
$logPath = Join-Path $RawRoot 'generate.log'
$utf8 = New-Object System.Text.UTF8Encoding($false)

function Log($line) {
    $text = '[' + (Get-Date).ToString('yyyy-MM-dd HH:mm:ss') + '] ' + $line
    Write-Host $text
    [IO.File]::AppendAllText($logPath, $text + "`n", $utf8)
}
function Write-Json($path, $obj) { [IO.File]::WriteAllText($path, ($obj | ConvertTo-Json -Depth 40), $utf8) }

$spec = Get-Content (Join-Path $ProjectRoot 'scripts\icon-designs.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$model = $spec.model
$workflow = [ordered]@{
    unet    = @{ class_type = 'UnetLoaderGGUF'; inputs = @{ unet_name = $model.unet } }
    clip    = @{ class_type = 'CLIPLoader'; inputs = @{ clip_name = $model.clip; type = $model.clipType; device = 'default' } }
    vae     = @{ class_type = 'VAELoader'; inputs = @{ vae_name = $model.vae } }
    text    = @{ class_type = 'TextEncodeQwenImage21'; inputs = @{ clip = @('clip', 0); prompt = ''; negative_prompt = ''; resolution = 1024 } }
    latent  = @{ class_type = 'EmptyLatentImage'; inputs = @{ width = 1024; height = 1024; batch_size = 1 } }
    sampler = @{ class_type = 'KSampler'; inputs = @{ model = @('unet', 0); seed = 0; steps = $model.steps; cfg = $model.cfg;
            sampler_name = $model.sampler; scheduler = $model.scheduler; denoise = 1;
            positive = @('text', 0); negative = @('text', 1); latent_image = @('latent', 0) } }
    decode  = @{ class_type = 'VAEDecode'; inputs = @{ samples = @('sampler', 0); vae = @('vae', 0) } }
    save    = @{ class_type = 'SaveImage'; inputs = @{ images = @('decode', 0); filename_prefix = '' } }
}

$designs = @($spec.designs)
if ($Only -ne '') { $want = $Only -split ','; $designs = @($designs | Where-Object { $want -contains $_.designId }) }

foreach ($design in $designs) {
    $rawPath = Join-Path $RawRoot ($design.designId + '.png')
    $evidencePath = Join-Path $evidenceDir ($design.designId + '.json')
    if ((Test-Path $rawPath) -and (Test-Path $evidencePath)) {
        $existing = Get-Content $evidencePath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($existing.status -eq 'success' -and $existing.rawSha256 -eq (Get-FileHash $rawPath -Algorithm SHA256).Hash) {
            Log ('skip ' + $design.designId + ' (already generated, prompt_id=' + $existing.promptId + ')')
            continue
        }
    }

    $material = if ($design.neutral) { $spec.neutralMaterial } else { $design.material }
    $prompt = $spec.promptTemplate.Replace('{SUBJECT}', $design.subject).Replace('{MATERIAL}', $material).Replace('{ANCHOR}', $design.anchor)

    $graph = $workflow | ConvertTo-Json -Depth 20 | ConvertFrom-Json
    $graph.text.inputs.prompt = $prompt
    $graph.sampler.inputs.seed = [int64]$design.seed
    $graph.save.inputs.filename_prefix = 'qwen21_item_' + $design.designId

    $body = @{ prompt = $graph; client_id = 'pi-itemmarker-114' } | ConvertTo-Json -Depth 40 -Compress
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try {
        $response = Invoke-RestMethod -Uri "$Comfy/prompt" -Method Post -ContentType 'application/json' -Body $body -TimeoutSec 180
    } catch {
        Log ('FAIL ' + $design.designId + ' submit: ' + $_.Exception.Message)
        continue
    }
    $promptId = $response.prompt_id
    Log ('queued ' + $design.designId + ' prompt_id=' + $promptId)

    $history = $null
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        Start-Sleep -Seconds 3
        $entry = (Invoke-RestMethod -Uri "$Comfy/history/$promptId" -TimeoutSec 60).PSObject.Properties[$promptId]
        if ($entry) { $history = $entry.Value; break }
    }
    $sw.Stop()
    if (!$history) {
        Log ('FAIL ' + $design.designId + ' timeout after ' + [int]$sw.Elapsed.TotalSeconds + 's prompt_id=' + $promptId)
        continue
    }
    if ($history.status.status_str -ne 'success') {
        Log ('FAIL ' + $design.designId + ' status=' + $history.status.status_str + ' prompt_id=' + $promptId)
        continue
    }
    $image = $history.outputs.save.images[0]
    $query = 'filename=' + [uri]::EscapeDataString($image.filename) + '&subfolder=' + [uri]::EscapeDataString($image.subfolder) + '&type=' + $image.type
    Invoke-WebRequest -Uri "$Comfy/view?$query" -OutFile $rawPath -TimeoutSec 180 | Out-Null

    $evidence = [ordered]@{
        designId       = $design.designId
        iconFile       = $design.iconFile
        anchor         = $design.anchor
        neutral        = [bool]$design.neutral
        seed           = [int64]$design.seed
        promptId       = $promptId
        comfyFile      = $image.filename
        rawSha256      = (Get-FileHash $rawPath -Algorithm SHA256).Hash
        rawBytes       = (Get-Item $rawPath).Length
        elapsedMs      = [int]$sw.Elapsed.TotalMilliseconds
        status         = $history.status.status_str
        model          = $model
        prompt         = $prompt
        workflow       = $graph
        generatedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
    }
    Write-Json $evidencePath $evidence
    Log ('OK ' + $design.designId + ' ' + [int]$sw.Elapsed.TotalSeconds + 's sha256=' + $evidence.rawSha256.Substring(0, 16) + ' prompt_id=' + $promptId)
}

$generated = @(Get-ChildItem $evidenceDir -Filter '*.json' -File | Where-Object {
        (Get-Content $_.FullName -Raw -Encoding UTF8 | ConvertFrom-Json).status -eq 'success' }).Count
"GENERATED=$generated;DESIGNS=$(@($spec.designs).Count);RAW_ROOT=$RawRoot;MODEL=$($model.unet)"
