#Requires -Version 7.4
<#
.SYNOPSIS
  Esegue tutti i test del repository: xUnit, Vitest, PSScriptAnalyzer e Pester (D-03, piano 004).
.DESCRIPTION
  Passi, fermandosi al primo errore:
    1. controllo dei prerequisiti (dotnet, node, npm, Pester >= 6.0, PSScriptAnalyzer) senza installare nulla;
    2. dotnet test sulla soluzione;
    3. npm test nel workspace web (Vitest in modalità non interattiva);
    4. PSScriptAnalyzer su scripts/ (qualunque Warning o Error fa fallire);
    5. Pester su scripts/tests, scripts/lockdown e scripts/station con scripts/PesterConfiguration.psd1,
       risultati in TestResults/pester.xml.
  I test Pester analizzano o simulano gli script, non li eseguono (regola 6 di CLAUDE.md).
  I file temporanei (TEMP e TMP del processo e dei processi figli) vanno in <radice>\.tmp
  (Use-RepoTempDirectory in common.ps1); alla fine la cartella si svuota, anche se i test falliscono.
.PARAMETER Configuration
  Configurazione .NET: Debug o Release (predefinita).
.PARAMETER NoBuild
  Passa --no-build a dotnet test (usato da ci.ps1 dopo build.ps1).
.EXAMPLE
  ./scripts/test.ps1
.EXAMPLE
  ./scripts/test.ps1 -Configuration Release -NoBuild
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$NoBuild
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
    $null = Assert-PesterVersion
    $null = Assert-ScriptAnalyzer
    if (-not (Test-Path -LiteralPath (Join-Path 'web' 'node_modules'))) {
        throw 'web/node_modules non esiste: esegui prima ./scripts/build.ps1 (che lancia npm ci).'
    }

    $dotnetTestArgs = @('test', 'Underdome.sln', '-c', $Configuration, '--nologo',
        '--logger', 'console;verbosity=normal')
    if ($NoBuild) { $dotnetTestArgs += '--no-build' }
    Invoke-Native -Step "dotnet test ($Configuration)" -ScriptBlock { dotnet @dotnetTestArgs }

    # Gli script "test" dei pacchetti usano già "vitest run": niente "-- --run".
    Invoke-Native -Step 'npm test (web)' -ScriptBlock { npm --prefix web test }

    Write-Host '==> PSScriptAnalyzer (scripts/)' -ForegroundColor Cyan
    Import-Module -Name PSScriptAnalyzer -MinimumVersion 1.21
    # Get-ScriptAnalyzerConfiguration (common.ps1) converte ExcludeRules e Severity in string[]:
    # PSScriptAnalyzer rifiuta gli object[] prodotti da Import-PowerShellDataFile e da @().
    $settingsPath = Join-Path 'scripts' 'PSScriptAnalyzerSettings.psd1'
    $settings = Get-ScriptAnalyzerConfiguration -Path $settingsPath
    # Gli script di build in scripts/*.ps1 scrivono l'avanzamento per l'utente con Write-Host:
    # solo per loro si esclude PSAvoidUsingWriteHost (vedi il commento in PSScriptAnalyzerSettings.psd1).
    # scripts/tests, scripts/lockdown e scripts/station (piano 046) restano con le regole complete.
    $buildSettings = Get-ScriptAnalyzerConfiguration -Path $settingsPath -AdditionalExcludeRules 'PSAvoidUsingWriteHost'
    $findings = @(
        Invoke-ScriptAnalyzer -Path 'scripts' -Settings $buildSettings
        Invoke-ScriptAnalyzer -Path (Join-Path 'scripts' 'tests') -Recurse -Settings $settings
        Invoke-ScriptAnalyzer -Path (Join-Path 'scripts' 'lockdown') -Recurse -Settings $settings
        Invoke-ScriptAnalyzer -Path (Join-Path 'scripts' 'station') -Recurse -Settings $settings
    ) | Where-Object { [string]$_.Severity -in @('Warning', 'Error', 'ParseError') }
    if (@($findings).Count -gt 0) {
        $findings |
            Format-Table -Property Severity, RuleName, ScriptName, Line, Message -AutoSize -Wrap |
            Out-String -Width 200 |
            Write-Host
        throw "PSScriptAnalyzer: $(@($findings).Count) problemi di gravità Warning o Error."
    }
    Write-Host 'PSScriptAnalyzer: nessun problema.'

    Write-Host '==> Pester (scripts/tests, scripts/lockdown, scripts/station)' -ForegroundColor Cyan
    Import-Module -Name Pester -MinimumVersion 6.0
    $pesterData = Import-PowerShellDataFile -LiteralPath (Join-Path 'scripts' 'PesterConfiguration.psd1')
    $null = New-Item -ItemType Directory -Path 'TestResults' -Force
    $pesterConfig = New-PesterConfiguration -Hashtable $pesterData
    $pester = Invoke-Pester -Configuration $pesterConfig
    $summary = "Pester: $($pester.PassedCount) passati, $($pester.FailedCount) falliti, " +
        "$($pester.SkippedCount) saltati, $($pester.NotRunCount) non eseguiti"
    Write-Host $summary
    if ($pester.FailedCount -gt 0 -or $pester.Result -ne 'Passed') {
        throw "Pester non è verde (risultato: $($pester.Result))."
    }

    Write-Host "Test OK ($Configuration, $(Format-Duration -Duration $stopwatch.Elapsed)) - $summary" -ForegroundColor Green
    exit 0
}
catch {
    $Host.UI.WriteErrorLine("ERRORE (test.ps1): $($_.Exception.Message)")
    exit 1
}
finally {
    Pop-Location
    Clear-RepoTempDirectory
    Restore-TempEnvironment -State $tempState
}
