<#
.SYNOPSIS
    Publica o Pulsar e monta o instalador com o Inno Setup.

.EXAMPLE
    .\scripts\build-installer.ps1
#>
param(
    [string]$InnoSetupPath = "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$publish = Join-Path $repoRoot "artifacts\publish"
$output = Join-Path $repoRoot "artifacts"

dotnet publish (Join-Path $repoRoot "src\Pulsar.App\Pulsar.App.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $publish

if (-not (Test-Path $InnoSetupPath)) {
    Write-Host "Inno Setup nao encontrado em $InnoSetupPath. O publish esta em $publish." -ForegroundColor Yellow
    exit 0
}

New-Item -ItemType Directory -Force -Path $output | Out-Null
& $InnoSetupPath (Join-Path $repoRoot "installer\pulsar.iss")

Write-Host "Instalador em $output" -ForegroundColor Green
