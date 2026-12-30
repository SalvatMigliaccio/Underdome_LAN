#Requires -Version 7.4
<#
.SYNOPSIS
  Funzioni di supporto ai test Pester di scripts/station (piano 046).
.DESCRIPTION
  Caricato con il dot-sourcing dai file *.Tests.ps1. Costruisce pacchetti finti in TestDrive e carica
  le funzioni degli script dall'AST, così Mock le trova. Non esegue mai uno script di installazione
  fuori dai Mock (regola 6 di CLAUDE.md).
#>
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-StationScriptFolder {
    <#
    .SYNOPSIS
      Cartella scripts/station.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param()
    (Resolve-Path -LiteralPath (Join-Path -Path $PSScriptRoot -ChildPath '..')).Path
}

function Get-StationScriptAst {
    <#
    .SYNOPSIS
      AST di uno script (solo analisi sintattica: non esegue nulla).
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Path)
    $tokens = $null
    $parseErrors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$tokens, [ref]$parseErrors)
    if (@($parseErrors).Count -gt 0) {
        throw "Errori di sintassi in ${Path}: $(@($parseErrors | ForEach-Object { $_.Message }) -join '; ')"
    }
    $ast
}

function Get-StationFunctionDefinition {
    <#
    .SYNOPSIS
      Testo delle funzioni definite al primo livello di uno script, da caricare con il dot-sourcing nel test.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][string]$Path)
    $ast = Get-StationScriptAst -Path $Path
    $definitions = $ast.FindAll({
            param($node)
            $node -is [System.Management.Automation.Language.FunctionDefinitionAst]
        }, $false)
    ($definitions | ForEach-Object { $_.Extent.Text }) -join [Environment]::NewLine
}

function New-TestStationPackage {
    <#
    .SYNOPSIS
      Pacchetto finto (Agent, Shell, ClientUi, SessionHost) in una cartella di TestDrive.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$Path,
        [string]$ServiceName = 'Underdome.Agent',
        # Agent:DataDirectory e Agent:CacheDirectory del pacchetto (piano 053). Nei test che arrivano alla radice dei dati
        # vanno indicati sotto TestDrive, insieme a -DataRoot.
        [string]$DataDirectory = '%ProgramData%\Underdome\Agent',
        [AllowEmptyString()][string]$CacheDirectory = '%ProgramData%\Underdome\Cache',
        [switch]$WithLocalSettings
    )
    if (-not $PSCmdlet.ShouldProcess($Path, 'Creazione del pacchetto di prova')) {
        return $Path
    }
    foreach ($folder in @('Agent', 'Shell', 'ClientUi', 'SessionHost')) {
        $null = New-Item -ItemType Directory -Path (Join-Path -Path $Path -ChildPath $folder) -Force
    }
    Set-Content -LiteralPath (Join-Path -Path $Path -ChildPath 'Agent/Underdome.Agent.exe') -Value 'agente finto' -Encoding utf8NoBOM
    Set-Content -LiteralPath (Join-Path -Path $Path -ChildPath 'Agent/appsettings.json') -Encoding utf8NoBOM `
        -Value (@{ Agent = @{ ServiceName = $ServiceName; ClientUserName = ''; DataDirectory = $DataDirectory; CacheDirectory = $CacheDirectory } } | ConvertTo-Json -Depth 5)
    Set-Content -LiteralPath (Join-Path -Path $Path -ChildPath 'Shell/Underdome.Shell.exe') -Value 'shell finta' -Encoding utf8NoBOM
    Set-Content -LiteralPath (Join-Path -Path $Path -ChildPath 'Shell/appsettings.json') -Encoding utf8NoBOM `
        -Value (@{ Shell = @{ AgentExecutablePath = '%ProgramFiles%\Underdome\Agent\Underdome.Agent.exe'; ClientUiDirectory = '%ProgramFiles%\Underdome\ClientUi'; AppHost = 'app.underdome.example' } } | ConvertTo-Json -Depth 5)
    Set-Content -LiteralPath (Join-Path -Path $Path -ChildPath 'ClientUi/index.html') -Value '<!doctype html>' -Encoding utf8NoBOM
    # Segnaposto della shell del cliente (piano 072, par. 5.5).
    Set-Content -LiteralPath (Join-Path -Path $Path -ChildPath 'SessionHost/Underdome.SessionHost.exe') -Value 'segnaposto finto' -Encoding utf8NoBOM
    if ($WithLocalSettings) {
        Set-Content -LiteralPath (Join-Path -Path $Path -ChildPath 'Agent/appsettings.Local.json') -Encoding utf8NoBOM `
            -Value '{ "Agent": { "Cleanup": { "PartialCleanupAcknowledged": true } } }'
    }
    $Path
}
