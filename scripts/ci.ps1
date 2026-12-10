#Requires -Version 7.4
<#
.SYNOPSIS
  CI locale: build.ps1 -Configuration Release, poi test.ps1 -Configuration Release -NoBuild (Q23).
.DESCRIPTION
  Da lanciare prima di ogni commit. Si ferma al primo errore con codice di uscita diverso da 0.
  Nessun hook di git: lo lancia chi sviluppa.
  I file temporanei (TEMP e TMP del processo e dei processi figli) vanno in <radice>\.tmp
  (Use-RepoTempDirectory in common.ps1); alla fine la cartella si svuota, anche se i test falliscono.
.EXAMPLE
  ./scripts/ci.ps1
#>
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
. (Join-Path $PSScriptRoot 'common.ps1')

$stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
$tempState = $null
try {
    $tempState = Use-RepoTempDirectory
    # build.ps1 e test.ps1 terminano sempre con "exit": il loro esito si legge da $LASTEXITCODE.
    & (Join-Path $PSScriptRoot 'build.ps1') -Configuration Release
    if ($LASTEXITCODE -ne 0) { throw "build.ps1 fallito con codice di uscita $LASTEXITCODE." }

    & (Join-Path $PSScriptRoot 'test.ps1') -Configuration Release -NoBuild
    if ($LASTEXITCODE -ne 0) { throw "test.ps1 fallito con codice di uscita $LASTEXITCODE." }

    Write-Host "CI locale: OK ($(Format-Duration -Duration $stopwatch.Elapsed))" -ForegroundColor Green
    exit 0
}
catch {
    $Host.UI.WriteErrorLine("ERRORE (ci.ps1): $($_.Exception.Message)")
    $Host.UI.WriteErrorLine("CI locale: FALLITA ($(Format-Duration -Duration $stopwatch.Elapsed))")
    exit 1
}
finally {
    Clear-RepoTempDirectory
    Restore-TempEnvironment -State $tempState
}
