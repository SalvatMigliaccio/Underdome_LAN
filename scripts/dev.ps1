#Requires -Version 7.4
<#
.SYNOPSIS
  Avvia l'ambiente di sviluppo: server, pannello e frontend della postazione (D-03, Q24).
.DESCRIPTION
  Per ogni componente scelto apre una finestra PowerShell separata (si chiudono una per una):
    - Server: dotnet watch su src/Underdome.Server (porta da appsettings.Development.json);
    - Panel:  vite dev del pacchetto @underdome/panel;
    - Client: vite dev del pacchetto @underdome/client-ui.
  Nessuna porta è scritta qui (NF-09): gli URL li mostrano dotnet e Vite nelle loro finestre.
  Avvia solo processi di sviluppo nella sessione dell'utente; con -WhatIf non avvia nulla.
  Non usa Use-RepoTempDirectory (piano 004, §11): i processi avviati vivono più a lungo dello
  script, quindi non c'è un momento sicuro per svuotare .tmp né per ripristinare TEMP; il server
  di sviluppo scrive i suoi dati nella cartella dati configurata, non nei temporanei.
.PARAMETER Only
  All (predefinito), Server, Panel o Client.
.EXAMPLE
  ./scripts/dev.ps1
.EXAMPLE
  ./scripts/dev.ps1 -Only Panel
.EXAMPLE
  ./scripts/dev.ps1 -WhatIf
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateSet('All', 'Server', 'Panel', 'Client')][string]$Only = 'All'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
. (Join-Path $PSScriptRoot 'common.ps1')

$root = Get-RepoRoot
$components = [ordered]@{
    Server = @{ Tools = @('dotnet'); Command = 'dotnet watch --project src/Underdome.Server run' }
    Panel  = @{ Tools = @('node', 'npm'); Command = 'npm --prefix web run dev --workspace @underdome/panel' }
    Client = @{ Tools = @('node', 'npm'); Command = 'npm --prefix web run dev --workspace @underdome/client-ui' }
}
$selected = if ($Only -eq 'All') { @($components.Keys) } else { @($Only) }

foreach ($tool in @($selected | ForEach-Object { $components[$_].Tools } | Select-Object -Unique)) {
    Assert-Tool -Name $tool
}
if (($selected -contains 'Panel' -or $selected -contains 'Client') -and
    -not (Test-Path -LiteralPath (Join-Path $root 'web/node_modules'))) {
    throw 'web/node_modules non esiste: esegui prima ./scripts/build.ps1 (che lancia npm ci).'
}

$pwshPath = (Get-Process -Id $PID).Path
$started = [System.Collections.Generic.List[string]]::new()

$reloadPath = '$env:PATH = [Environment]::GetEnvironmentVariable(''Path'',''Machine'') + '';'' + [Environment]::GetEnvironmentVariable(''Path'',''User'')'

foreach ($name in $selected) {
    $command = "$reloadPath; `$Host.UI.RawUI.WindowTitle = 'Underdome dev - $name'; $($components[$name].Command)"
    if ($PSCmdlet.ShouldProcess($name, 'Avvio in una nuova finestra PowerShell')) {
        Start-Process -FilePath $pwshPath -WorkingDirectory $root -ArgumentList @('-NoExit', '-Command', $command)
        $started.Add($name)
    }
}

if ($started.Count -gt 0) {
    Write-Host "Avviati: $($started -join ', '). Gli URL sono nelle rispettive finestre." -ForegroundColor Green
}
else {
    Write-Host 'Nessun componente avviato.'
}
