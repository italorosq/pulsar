<#
.SYNOPSIS
    Recopia o coppercli.Core de um clone local do upstream para src/coppercli.Core.

.EXAMPLE
    .\scripts\sync-upstream.ps1 -UpstreamRepo "C:\Users\italo\OneDrive\Área de Trabalho\coppercli"

.NOTES
    O Core vendorizado não deve ser editado. Rode este script, revise o diff com
    `git diff --stat`, rode os testes e só então faça o commit.
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$UpstreamRepo
)

$ErrorActionPreference = "Stop"

$source = Join-Path $UpstreamRepo "coppercli.Core"
if (-not (Test-Path -LiteralPath $source)) {
    throw "coppercli.Core not found under $UpstreamRepo"
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$target = Join-Path $repoRoot "src\coppercli.Core"

$commit = (git -C $UpstreamRepo rev-parse --short HEAD)
Write-Host "Upstream commit: $commit"

robocopy $source $target /E /XD bin obj /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy failed with exit code $LASTEXITCODE" }

# O upstream não distribui LICENSE dentro do projeto; copie a raiz se o Core não tiver uma.
$license = Join-Path $UpstreamRepo "LICENSE"
$coreLicense = Join-Path $target "LICENSE"
if ((Test-Path -LiteralPath $license) -and -not (Test-Path -LiteralPath $coreLicense)) {
    Copy-Item -LiteralPath $license -Destination $coreLicense
}

Write-Host "Synced. Review with: git diff --stat -- src/coppercli.Core"
Write-Host "Then update the commit hash in docs/UPSTREAM.md and run: dotnet test Pulsar.sln"
