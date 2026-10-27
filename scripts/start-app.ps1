param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Debug",
    [string]$File,
    [string]$Pgrid,
    [ValidateSet("connect", "files", "origin", "probe", "mill", "settings")]
    [string]$Page = "connect",
    [switch]$Gpu
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src\Pulsar.App\Pulsar.App.csproj"
$arguments = @("run", "--project", $project, "--configuration", $Configuration, "--")

if ($File) { $arguments += @("--file", (Resolve-Path $File).Path) }
if ($Pgrid) { $arguments += @("--pgrid", (Resolve-Path $Pgrid).Path) }
if ($Page -ne "connect") { $arguments += @("--page", $Page) }
if ($Gpu) { $env:PULSAR_GPU = "1" }

& dotnet @arguments
exit $LASTEXITCODE
