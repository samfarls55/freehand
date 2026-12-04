#Requires -Version 7.0
param(
    [string]$Folder,
    [string]$Dotnet
)
. (Join-Path $PSScriptRoot 'common.ps1')
$dotnetPath = Resolve-FreehandDotnet $Dotnet
$arguments = @('run', '--project', (Join-Path $projectRoot 'tools/Freehand.Recorder/Freehand.Recorder.csproj'), '-c', 'Release', '--')
if ($Folder) { $arguments += @('--folder', [IO.Path]::GetFullPath($Folder)) }
& $dotnetPath @arguments
if ($LASTEXITCODE -ne 0) { throw 'The recorder exited with an error.' }
