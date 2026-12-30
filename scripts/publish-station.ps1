#Requires -Version 7.4
<#
.SYNOPSIS
  Prepara sul PC di sviluppo il pacchetto della postazione per il PC pilota: agente, shell e frontend (piano 046).
.DESCRIPTION
  Passi, fermandosi al primo errore:
    1. controllo dei prerequisiti (dotnet, node, npm) senza installare nulla;
    2. svuotamento della cartella di uscita (predefinita: artifacts/station nella radice del repository);
    3. dotnet publish di src/Underdome.Agent, src/Underdome.Shell e src/Underdome.SessionHost (segnaposto della shell di
       Winlogon, piano 072) (-c Release -r win-x64 --self-contained false);
    4. npm run build di @underdome/client-ui e copia di web/client-ui/dist;
    5. rimozione dal pacchetto di appsettings.Local.json e appsettings.Development.json (configurazione
       locale e di sviluppo non si distribuiscono) e controllo che non ci siano file di segreti.
  Il risultato ha la struttura attesa da scripts/station/Install-UnderdomeStation.ps1: Agent\, Shell\, ClientUi\, SessionHost\.
  Nessun segreto e nessun indirizzo del server nei file prodotti: l'indirizzo lo scrive 'enroll' sul pilota.
  Non installa nulla e non tocca servizi, utenti o criteri di questa macchina (regola 6 di CLAUDE.md).
  DA VERIFICARE SUL PC DI SVILUPPO: 'dotnet publish -r win-x64' può aggiungere la sezione win-x64 ai
  packages.lock.json di agente, shell e segnaposto; se succede, controlla il diff e versiona i lock file aggiornati.
.PARAMETER OutputPath
  Cartella di uscita. Predefinita: artifacts/station nella radice del repository. Se esiste e non è vuota
  deve stare dentro il repository (viene svuotata).
.EXAMPLE
  ./scripts/publish-station.ps1
.EXAMPLE
  ./scripts/publish-station.ps1 -WhatIf
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$OutputPath = ''
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
. (Join-Path -Path $PSScriptRoot -ChildPath 'common.ps1')

function Resolve-StationOutputPath {
    <#
    .SYNOPSIS
      Percorso assoluto della cartella di uscita; rifiuta una cartella non vuota fuori dal repository.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$RepoRoot,
        [AllowEmptyString()][string]$Path
    )
    $target = if ([string]::IsNullOrWhiteSpace($Path)) {
        Join-Path -Path (Join-Path -Path $RepoRoot -ChildPath 'artifacts') -ChildPath 'station'
    }
    else {
        [System.IO.Path]::GetFullPath($Path, (Get-Location).Path)
    }
    $target = [System.IO.Path]::TrimEndingDirectorySeparator($target)
    $rootWithSeparator = [System.IO.Path]::TrimEndingDirectorySeparator($RepoRoot) + [System.IO.Path]::DirectorySeparatorChar
    $insideRepo = $target.StartsWith($rootWithSeparator, [System.StringComparison]::OrdinalIgnoreCase)
    if ((Test-Path -LiteralPath $target -PathType Container) -and
        @(Get-ChildItem -LiteralPath $target -Force).Count -gt 0 -and -not $insideRepo) {
        throw "La cartella di uscita '$target' esiste, non è vuota ed è fuori dal repository: scegline una vuota."
    }
    if ($insideRepo -and -not $target.StartsWith((Join-Path -Path $RepoRoot -ChildPath 'artifacts') + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Dentro il repository la cartella di uscita deve stare sotto 'artifacts' (ricevuto: '$target')."
    }
    $target
}

function Get-MediaOriginMismatch {
    <#
    .SYNOPSIS
      Messaggio se l'host di VITE_MEDIA_ORIGIN (web/client-ui/.env) non coincide con Shell:MediaHost
      (src/Underdome.Shell/appsettings.json): le immagini locali sarebbero bloccate dalla CSP (piano 043).
      Stringa vuota se coincidono o se un valore non si legge.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][string]$RepoRoot)
    $envPath = Join-Path -Path $RepoRoot -ChildPath 'web/client-ui/.env'
    $shellSettings = Join-Path -Path $RepoRoot -ChildPath 'src/Underdome.Shell/appsettings.json'
    if (-not (Test-Path -LiteralPath $envPath) -or -not (Test-Path -LiteralPath $shellSettings)) {
        return ''
    }
    $line = Get-Content -LiteralPath $envPath | Where-Object { $_ -match '^\s*VITE_MEDIA_ORIGIN\s*=' } | Select-Object -Last 1
    if ($null -eq $line) {
        return ''
    }
    $origin = ($line -split '=', 2)[1].Trim()
    $uri = $null
    if (-not [uri]::TryCreate($origin, [System.UriKind]::Absolute, [ref]$uri)) {
        return "VITE_MEDIA_ORIGIN in '$envPath' non è un indirizzo assoluto."
    }
    $config = Get-Content -LiteralPath $shellSettings -Raw | ConvertFrom-Json
    $shell = $config.PSObject.Properties['Shell']
    if ($null -eq $shell -or $null -eq $shell.Value.PSObject.Properties['MediaHost']) {
        return ''
    }
    $mediaHost = [string]$shell.Value.MediaHost
    if (-not [string]::Equals($uri.Host, $mediaHost, [System.StringComparison]::OrdinalIgnoreCase)) {
        return "VITE_MEDIA_ORIGIN ('$($uri.Host)') non coincide con Shell:MediaHost ('$mediaHost'): allinea i due valori e ripeti."
    }
    ''
}

$root = Get-RepoRoot
$output = Resolve-StationOutputPath -RepoRoot $root -Path $OutputPath
$agentOut = Join-Path -Path $output -ChildPath 'Agent'
$shellOut = Join-Path -Path $output -ChildPath 'Shell'
$clientUiOut = Join-Path -Path $output -ChildPath 'ClientUi'
$sessionHostOut = Join-Path -Path $output -ChildPath 'SessionHost'
$clientUiDist = Join-Path -Path $root -ChildPath 'web/client-ui/dist'

Write-Host '==> Controllo dei prerequisiti' -ForegroundColor Cyan
Assert-Tool -Name dotnet
Assert-Tool -Name node
Assert-Tool -Name npm
if (-not (Test-Path -LiteralPath (Join-Path -Path $root -ChildPath 'web/node_modules'))) {
    throw 'web/node_modules non esiste: esegui prima ./scripts/build.ps1 (che lancia npm ci).'
}
$mismatch = Get-MediaOriginMismatch -RepoRoot $root
if (-not [string]::IsNullOrEmpty($mismatch)) {
    throw $mismatch
}

if ((Test-Path -LiteralPath $output) -and $PSCmdlet.ShouldProcess($output, 'Svuotamento della cartella di uscita')) {
    Remove-Item -LiteralPath $output -Recurse -Force
}

Push-Location -LiteralPath $root
try {
    foreach ($project in @(
            @{ Path = 'src/Underdome.Agent'; Output = $agentOut }
            @{ Path = 'src/Underdome.Shell'; Output = $shellOut }
            @{ Path = 'src/Underdome.SessionHost'; Output = $sessionHostOut }
        )) {
        if ($PSCmdlet.ShouldProcess($project.Path, "dotnet publish Release win-x64 framework-dependent in '$($project.Output)'")) {
            $projectPath = $project.Path
            $projectOutput = $project.Output
            Invoke-Native -Step "dotnet publish $projectPath" -ScriptBlock {
                dotnet publish $projectPath -c Release -r win-x64 --self-contained false -o $projectOutput --nologo
            }
        }
    }

    if ($PSCmdlet.ShouldProcess('@underdome/client-ui', 'npm run build')) {
        Invoke-Native -Step 'npm run build (@underdome/client-ui)' -ScriptBlock {
            npm --prefix web run build --workspace @underdome/client-ui
        }
    }
    if ($PSCmdlet.ShouldProcess($clientUiOut, "Copia di '$clientUiDist'")) {
        if (-not (Test-Path -LiteralPath (Join-Path -Path $clientUiDist -ChildPath 'index.html'))) {
            throw "Build del frontend non trovata in '$clientUiDist'."
        }
        $null = New-Item -ItemType Directory -Path $output -Force
        Copy-Item -LiteralPath $clientUiDist -Destination $clientUiOut -Recurse -Force
    }
}
finally {
    Pop-Location
}

if ($PSCmdlet.ShouldProcess($output, 'Rimozione di appsettings.Local.json e appsettings.Development.json e controllo dei segreti')) {
    foreach ($folder in @($agentOut, $shellOut, $sessionHostOut)) {
        foreach ($name in @('appsettings.Local.json', 'appsettings.Development.json')) {
            $path = Join-Path -Path $folder -ChildPath $name
            if (Test-Path -LiteralPath $path) {
                Remove-Item -LiteralPath $path -Force
                Write-Host "  rimosso dal pacchetto: $path" -ForegroundColor DarkGray
            }
        }
    }
    $secrets = @(Get-ChildItem -LiteralPath $output -Recurse -File -Include '*.dpapi', '*.pfx', '*.p12', '*.key', '*.pem', 'appsettings.Local.json', '*.db' -ErrorAction SilentlyContinue)
    if ($secrets.Count -gt 0) {
        throw "Il pacchetto contiene file che non devono essere distribuiti: $(@($secrets | ForEach-Object { $_.Name }) -join ', ')."
    }
    Write-Host "Pacchetto della postazione pronto in $output (Agent, Shell, ClientUi, SessionHost)." -ForegroundColor Green
    Write-Host '  Copialo sul PC pilota e segui docs/guides/pilot-m4-agent-shell.md.' -ForegroundColor Cyan
}
