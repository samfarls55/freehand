#Requires -Version 7.0
# Headless benchmark. Replays the own-voice test set through the real dictation engine and this
# build's speech worker, then scores it with the frozen scorer and gates latency and memory on a
# replay at recording speed. Nothing appears on screen. -Full replays every clip at recording speed.
param(
    [ValidateSet('tuning', 'held-out', 'all')][string]$Split = 'tuning',
    [string]$TestSet,
    [string]$App,
    [string]$ModelSource,
    [string]$Dotnet,
    [switch]$IncludeText,
    [switch]$Full,
    [string]$Compare
)
. (Join-Path $PSScriptRoot 'common.ps1')
$dotnetPath = Resolve-FreehandDotnet $Dotnet
$model = Find-FreehandModelDirectory $ModelSource
if (-not $model) { throw 'Model files were not found. Supply -ModelSource.' }

$projects = @('tools/Freehand.Evaluation/Freehand.Evaluation.csproj')
if (-not $App) {
    $projects += 'src/Freehand.App/Freehand.App.csproj'
    $App = Join-Path $projectRoot 'src/Freehand.App/bin/Release/net10.0/Freehand.App.exe'
}
foreach ($project in $projects) {
    & $dotnetPath build (Join-Path $projectRoot $project) -c Release -warnaserror --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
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
    '--output', (Join-Path $projectRoot 'artifacts/benchmark'), '--split', $Split)
if ($TestSet) { $arguments += @('--test-set', (Resolve-Path -LiteralPath $TestSet).Path) }
if ($IncludeText) { $arguments += '--include-text' }
if ($Full) { $arguments += '--full' }
if ($Compare) { $arguments += @('--compare', (Resolve-Path -LiteralPath $Compare).Path) }
# The app build is framework-dependent. Its worker runs on the same .NET as the SDK.
$env:DOTNET_ROOT = Split-Path -Parent $dotnetPath
$env:DOTNET_ROOT_X64 = $env:DOTNET_ROOT
& $dotnetPath @arguments
exit $LASTEXITCODE
