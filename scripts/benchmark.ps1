#Requires -Version 7.0
# Headless benchmark. Replays the own-voice test set through the real dictation engine and this
# build's speech worker, then scores it with the frozen scorer and gates latency and memory on a
# replay at recording speed. Nothing appears on screen. -Full replays every clip at recording speed.
# -Candidate picks the speech model. GPU candidates download their pinned files into an ignored cache
# and run on the pinned Vulkan runtime; they fail with a clear message without a discrete Vulkan GPU.
param(
    [ValidateSet('parakeet-tdt-110m-cpu', 'qwen3-asr-1.7b-q4', 'qwen3-asr-1.7b-q8', 'parakeet-tdt-0.6b-v2-q8')]
    [string]$Candidate = 'parakeet-tdt-110m-cpu',
    [ValidateRange(1, 60)][int]$MaxSegmentSeconds,
    [string]$Dictionary,
    [string]$RuntimeSource,
    [ValidateSet('tuning', 'held-out', 'all')][string]$Split = 'tuning',
    [string]$TestSet,
    [string]$App,
    [string]$ModelSource,
    [string]$Dotnet,
    [switch]$IncludeText,
    [switch]$Full,
    [switch]$AccuracyOnly,
    [string]$Compare
)
. (Join-Path $PSScriptRoot 'common.ps1')
$dotnetPath = Resolve-FreehandDotnet $Dotnet
$manifestPath = Join-Path $projectRoot @{
    'parakeet-tdt-110m-cpu' = 'packaging/model-manifest.json'
    'qwen3-asr-1.7b-q4' = 'packaging/accuracy-model-manifest.json'
    'qwen3-asr-1.7b-q8' = 'packaging/candidates/qwen3-asr-1.7b-q8.json'
    'parakeet-tdt-0.6b-v2-q8' = 'packaging/candidates/parakeet-tdt-0.6b-v2-q8.json'
}[$Candidate]
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
$gpu = $manifest.PSObject.Properties['Runtime'] -and $manifest.Runtime -eq 'vulkan'
if ($gpu -and $App) { throw 'GPU candidates run on this checkout''s build with the pinned Vulkan runtime. Omit -App.' }

if (-not $gpu) {
    $model = Find-FreehandModelDirectory $ModelSource
    if (-not $model) { throw 'Model files were not found. Supply -ModelSource.' }
} else {
    # Each pinned file downloads once into the ignored cache and is checked for its exact size and SHA-256.
    $model = if ($ModelSource) { (Resolve-Path -LiteralPath $ModelSource).Path } else { Join-Path $projectRoot ('artifacts/model-cache/' + $manifest.DirectoryName) }
    New-Item -ItemType Directory -Force -Path $model | Out-Null
    foreach ($asset in $manifest.Files) {
        $destination = Join-Path $model $asset.Name
        if (-not (Test-Path -LiteralPath $destination)) {
            if ($ModelSource) { throw "ModelSource is missing $($asset.Name)." }
            $url = if ($asset.PSObject.Properties['Source']) { $asset.Source } else { $manifest.Source }
            Write-Output "Downloading $($asset.Name) ($([math]::Round($asset.Size / 1MB)) MB)"
            Invoke-WebRequest -Uri $url -OutFile "$destination.partial"
            Move-Item -LiteralPath "$destination.partial" -Destination $destination
        }
        if ((Get-Item -LiteralPath $destination).Length -ne $asset.Size -or
            (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash -ine $asset.Sha256) {
            throw "Model checksum failed: $destination. Delete it to download it again."
        }
    }
    # The license and notice files travel with the model.
    $licenses = Join-Path $model 'licenses'
    New-Item -ItemType Directory -Force -Path $licenses | Out-Null
    foreach ($license in $manifest.LicenseFiles) { Copy-Item -LiteralPath (Join-Path $projectRoot "packaging/$license") -Destination $licenses -Force }
}

$projects = @('tools/Freehand.Evaluation/Freehand.Evaluation.csproj')
if (-not $App) {
    $projects += 'src/Freehand.App/Freehand.App.csproj'
    $App = Join-Path $projectRoot 'src/Freehand.App/bin/Release/net10.0/Freehand.App.exe'
}
foreach ($project in $projects) {
    & $dotnetPath build (Join-Path $projectRoot $project) -c Release -warnaserror --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
}

if ($gpu) {
    # The pinned Vulkan runtime is built once (Git, CMake, Ninja and VS C++ Build Tools) and verified on every run.
    $prepare = Join-Path $projectRoot 'tools/Freehand.Native/prepare.ps1'
    if ($RuntimeSource) { & $prepare -OutputDirectory $RuntimeSource -VerifyOnly }
    else {
        $RuntimeSource = Join-Path $projectRoot 'artifacts/native-cache/transcribe-0.4.1-freehand-read2'
        & $prepare -OutputDirectory $RuntimeSource
    }
    $runtime = Get-Content -LiteralPath (Join-Path $projectRoot 'packaging/accuracy-runtime-manifest.json') -Raw | ConvertFrom-Json
    foreach ($file in @($runtime.Files.Name) + 'native-build.json') {
        Copy-Item -LiteralPath (Join-Path $RuntimeSource $file) -Destination (Split-Path -Parent $App) -Force
    }
    # The same Vulkan settings as the GPU accuracy profile. They decide how GPU memory is shared with the host.
    $env:GGML_VK_DISABLE_HOST_VISIBLE_VIDMEM = '1'
    $env:GGML_VK_DISABLE_COOPMAT2 = '1'
    Remove-Item Env:GGML_VK_VISIBLE_DEVICES -ErrorAction SilentlyContinue
}

# The frozen scorer runs in an owned virtual environment with the pinned packages. It is rebuilt
# whenever the pinned requirements change.
$evaluation = Join-Path $projectRoot 'tools/Freehand.Evaluation'
$requirements = Join-Path $evaluation 'requirements-normalization.txt'
$scorerEnvironment = Join-Path $projectRoot 'artifacts/scorer-env'
$python = Join-Path $scorerEnvironment 'Scripts/python.exe'
$stamp = Join-Path $scorerEnvironment 'requirements.sha256'
$pinned = (Get-FileHash -LiteralPath $requirements -Algorithm SHA256).Hash
if (-not (Test-Path -LiteralPath $python) -or -not (Test-Path -LiteralPath $stamp) -or (Get-Content -LiteralPath $stamp) -ne $pinned) {
    $systemPython = (Get-Command python -ErrorAction SilentlyContinue).Source
    if (-not $systemPython) { throw 'Python 3 was not found on PATH. The frozen scorer needs it.' }
    if (Test-Path -LiteralPath $scorerEnvironment) { Remove-Item -LiteralPath $scorerEnvironment -Recurse -Force }
    & $systemPython -m venv $scorerEnvironment
    if ($LASTEXITCODE -ne 0) { throw 'Creating the scorer environment failed.' }
    & $python -m pip install --disable-pip-version-check --quiet --only-binary=:all: -r $requirements
    if ($LASTEXITCODE -ne 0) { throw 'Installing the pinned scorer packages failed.' }
    Set-Content -LiteralPath $stamp -Value $pinned
}
& $python (Join-Path $evaluation 'score_reports.py') --selftest | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'The frozen scorer self-test failed.' }

$arguments = @((Join-Path $evaluation 'bin/Release/net10.0/Freehand.Evaluation.dll'), 'benchmark',
    '--app', (Resolve-Path -LiteralPath $App).Path, '--model', $model, '--python', $python,
    '--output', (Join-Path $projectRoot 'artifacts/benchmark'), '--split', $Split, '--model-manifest', $manifestPath)
if ($MaxSegmentSeconds) { $arguments += @('--max-segment-seconds', $MaxSegmentSeconds) }
if ($Dictionary) { $arguments += @('--dictionary', (Resolve-Path -LiteralPath $Dictionary).Path) }
if ($TestSet) { $arguments += @('--test-set', (Resolve-Path -LiteralPath $TestSet).Path) }
if ($IncludeText) { $arguments += '--include-text' }
if ($Full) { $arguments += '--full' }
if ($AccuracyOnly) { $arguments += '--accuracy-only' }
if ($Compare) { $arguments += @('--compare', (Resolve-Path -LiteralPath $Compare).Path) }
# The app build is framework-dependent. Its worker runs on the same .NET as the SDK.
$env:DOTNET_ROOT = Split-Path -Parent $dotnetPath
$env:DOTNET_ROOT_X64 = $env:DOTNET_ROOT
& $dotnetPath @arguments
exit $LASTEXITCODE
