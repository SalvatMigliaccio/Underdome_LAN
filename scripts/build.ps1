#Requires -Version 7.4
<#
.SYNOPSIS
  Build completa del repository: soluzione .NET e workspace web (D-03, piano 004).
.DESCRIPTION
  Passi, fermandosi al primo errore:
    1. controllo dei prerequisiti (dotnet, node, npm) senza installare nulla;
    2. con -Clean: dotnet clean, rimozione di web/node_modules e delle cartelle dist;
    3. dotnet restore in modalità bloccata (lock file, Q08);
    4. dotnet build (i warning sono errori da Directory.Build.props);
    5. npm ci se web/node_modules manca o con -Clean;
    6. lint, controllo dei tipi e formattazione del web (Q23);
    7. build del web.
  Funziona da qualunque cartella corrente: lavora sempre dalla radice del repository.
  I file temporanei (TEMP e TMP del processo e dei processi figli) vanno in <radice>\.tmp
  (Use-RepoTempDirectory in common.ps1); la cartella la svuotano test.ps1 e ci.ps1.
.PARAMETER Configuration
  Configurazione .NET: Debug o Release (predefinita).
.PARAMETER Clean
  Ripulisce output .NET, node_modules e dist prima di compilare.
.EXAMPLE
  ./scripts/build.ps1
.EXAMPLE
  ./scripts/build.ps1 -Configuration Debug -Clean
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$Clean
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
. (Join-Path $PSScriptRoot 'common.ps1')

$stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
$tempState = $null
Push-Location -LiteralPath (Get-RepoRoot)
try {
    $tempState = Use-RepoTempDirectory
    Write-Host '==> Controllo dei prerequisiti' -ForegroundColor Cyan
    Assert-Tool -Name dotnet
    Assert-Tool -Name node
    Assert-Tool -Name npm

    if ($Clean) {
        Invoke-Native -Step "dotnet clean ($Configuration)" -ScriptBlock {
            dotnet clean Underdome.sln -c $Configuration --nologo
        }
        Invoke-Native -Step 'Rimozione di web/node_modules e delle cartelle dist' -ScriptBlock {
            $targets = @(Join-Path 'web' 'node_modules') +
                @(Get-ChildItem -Path 'web' -Directory | ForEach-Object { Join-Path $_.FullName 'dist' })
            foreach ($target in $targets) {
                if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force }
            }
        }
    }

    Invoke-Native -Step 'dotnet restore (lock file, modalità bloccata)' -ScriptBlock {
        dotnet restore Underdome.sln --locked-mode
    }
    Invoke-Native -Step "dotnet build ($Configuration)" -ScriptBlock {
        dotnet build Underdome.sln -c $Configuration --no-restore --nologo
    }

    if ($Clean -or -not (Test-Path -LiteralPath (Join-Path 'web' 'node_modules'))) {
        Invoke-Native -Step 'npm ci (web)' -ScriptBlock { npm ci --prefix web }
    }
    Invoke-Native -Step 'npm run lint (web)' -ScriptBlock { npm --prefix web run lint }
    Invoke-Native -Step 'npm run typecheck (web)' -ScriptBlock { npm --prefix web run typecheck }
    Invoke-Native -Step 'npm run format:check (web)' -ScriptBlock { npm --prefix web run format:check }
    Invoke-Native -Step 'npm run build (web)' -ScriptBlock { npm --prefix web run build }

    Write-Host "Build OK ($Configuration, $(Format-Duration -Duration $stopwatch.Elapsed))" -ForegroundColor Green
    exit 0
}
catch {
    $Host.UI.WriteErrorLine("ERRORE (build.ps1): $($_.Exception.Message)")
    exit 1
}
finally {
    Pop-Location
    Restore-TempEnvironment -State $tempState
}
