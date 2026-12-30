#Requires -Version 7.4
<#
.SYNOPSIS
  Disinstalla agente, shell e frontend della postazione dal PC pilota (piano 046, rollback di Install-UnderdomeStation.ps1).
.DESCRIPTION
  SOLO PC PILOTA, da PowerShell 7 avviato come amministratore. Non eseguire mai sul PC di sviluppo
  (regola 6 di CLAUDE.md): lì si prova solo con Pester e Mock.

  Passi, ognuno confermato con ShouldProcess (con -WhatIf non cambia nulla):
    1. arresto e rimozione del servizio dell'agente;
    2. rimozione della cartella d'installazione (intera solo se contiene il marcatore scritto
       dall'installazione; altrimenti solo le sottocartelle Agent, Shell, ClientUi e SessionHost);
    3. rimozione delle sorgenti del registro eventi di agente e shell (gli eventi già scritti restano);
    4. con -RemoveData anche la cartella dei dati (journal, token cifrato, cache): senza, restano e una
       reinstallazione riparte senza nuova registrazione (NF-08).
  Non tocca utenti, shell di Windows o criteri (M6): prima di disinstallare, annulla il lockdown con
  scripts/lockdown/Remove-UnderdomeLockdown.ps1 (piano 072), altrimenti il cliente resterebbe con il segnaposto
  come shell e senza agente. Con -RemoveData lo script si ferma prima di qualunque modifica se in <DataRoot>\Lockdown
  c'è ancora un backup attivo del lockdown (file di LockdownBackup in UnderdomeStation.psd1; piano 080, M-7): prima
  si eseguono gli script di rimozione di scripts/lockdown, che lo archiviano. Gli archivi (<nome>-<data>.json) non
  fermano la disinstallazione e si cancellano con la cartella dei dati.
.PARAMETER InstallRoot
  Cartella d'installazione (predefinita: %ProgramFiles%\Underdome).
.PARAMETER ServiceName
  Nome del servizio. Predefinito: Agent:ServiceName di Agent\appsettings.json installato, se leggibile.
.PARAMETER DataRoot
  Cartella dei dati dell'agente (predefinita: %ProgramData%\Underdome). Rimossa solo con -RemoveData.
.PARAMETER RemoveData
  Rimuove anche -DataRoot: la postazione andrà registrata di nuovo con 'enroll'.
.EXAMPLE
  ./Uninstall-UnderdomeStation.ps1 -WhatIf
.EXAMPLE
  ./Uninstall-UnderdomeStation.ps1 -RemoveData
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [ValidateNotNullOrEmpty()][string]$InstallRoot = (Join-Path -Path $env:ProgramFiles -ChildPath 'Underdome'),
    [ValidatePattern('^$|^[A-Za-z0-9._-]{1,80}$')][string]$ServiceName = '',
    [ValidateNotNullOrEmpty()][string]$DataRoot = (Join-Path -Path $env:ProgramData -ChildPath 'Underdome'),
    [switch]$RemoveData
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Test-IsAdministrator {
    <#
    .SYNOPSIS
      Vero se il processo gira con un token di amministratore elevato.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param()
    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $principal = [System.Security.Principal.WindowsPrincipal]::new($identity)
        $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)
    }
    finally {
        $identity.Dispose()
    }
}

function Get-StationSetting {
    <#
    .SYNOPSIS
      Impostazioni e testi da UnderdomeStation.psd1 accanto allo script (NF-09, NF-10).
    #>
    [CmdletBinding()]
    [OutputType([hashtable])]
    param([Parameter(Mandatory)][string]$ScriptRoot)
    $path = Join-Path -Path $ScriptRoot -ChildPath 'UnderdomeStation.psd1'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "File di impostazioni non trovato: '$path'."
    }
    Import-PowerShellDataFile -LiteralPath $path
}

function Assert-SafeRemovalPath {
    <#
    .SYNOPSIS
      Rifiuta percorsi relativi, radici di unità e cartelle di sistema prima di una cancellazione ricorsiva.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$ParameterName
    )
    if (-not [System.IO.Path]::IsPathFullyQualified($Path)) {
        throw "$ParameterName deve essere un percorso assoluto (ricevuto: '$Path')."
    }
    $full = [System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetFullPath($Path))
    $forbidden = @([System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetPathRoot($full)))
    foreach ($folder in @('ProgramFiles', 'ProgramFilesX86', 'Windows', 'System', 'CommonApplicationData', 'UserProfile', 'CommonProgramFiles')) {
        $value = [Environment]::GetFolderPath([Environment+SpecialFolder]::$folder)
        if (-not [string]::IsNullOrWhiteSpace($value)) {
            $forbidden += [System.IO.Path]::TrimEndingDirectorySeparator($value)
        }
    }
    $usersFolder = Split-Path -Parent ([Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile))
    if (-not [string]::IsNullOrWhiteSpace($usersFolder)) {
        $forbidden += [System.IO.Path]::TrimEndingDirectorySeparator($usersFolder)
    }
    foreach ($item in $forbidden) {
        if ([string]::Equals($full, $item, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "$ParameterName non può essere una cartella di sistema o la radice di un'unità ('$full')."
        }
    }
    $full
}

function Get-InstalledServiceName {
    <#
    .SYNOPSIS
      Agent:ServiceName dall'appsettings.json installato dell'agente, o $null se non leggibile.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][string]$AgentSettingsPath)
    if (-not (Test-Path -LiteralPath $AgentSettingsPath -PathType Leaf)) {
        return $null
    }
    $config = Get-Content -LiteralPath $AgentSettingsPath -Raw | ConvertFrom-Json
    $agent = $config.PSObject.Properties['Agent']
    if ($null -eq $agent -or $null -eq $agent.Value.PSObject.Properties['ServiceName']) {
        return $null
    }
    $name = [string]$agent.Value.ServiceName
    if ($name -notmatch '^[A-Za-z0-9._-]{1,80}$') {
        return $null
    }
    $name
}

function Test-StationEventSource {
    <#
    .SYNOPSIS
      Vero se la sorgente del registro eventi esiste.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param([Parameter(Mandatory)][string]$Name)
    [System.Diagnostics.EventLog]::SourceExists($Name)
}

function Unregister-StationEventSource {
    <#
    .SYNOPSIS
      Rimuove una sorgente del registro eventi (gli eventi già scritti restano nel registro).
      La conferma ShouldProcess la chiede il chiamante.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Name)
    [System.Diagnostics.EventLog]::DeleteEventSource($Name)
}

if (-not (Test-IsAdministrator)) {
    throw 'Serve PowerShell 7 avviato come amministratore (Esegui come amministratore). Lo script non chiede l''elevazione da solo.'
}

$settings = Get-StationSetting -ScriptRoot $PSScriptRoot
$root = Assert-SafeRemovalPath -Path $InstallRoot -ParameterName '-InstallRoot'
# Controllata subito, prima di qualunque modifica.
$data = Assert-SafeRemovalPath -Path $DataRoot -ParameterName '-DataRoot'
# Piano 080, M-7: con -RemoveData nessun backup attivo del lockdown deve andare perso (controllo prima di qualunque modifica).
if ($RemoveData) {
    $lockdownFolder = Join-Path -Path $data -ChildPath $settings.LockdownBackup.Folder
    foreach ($file in $settings.LockdownBackup.Files) {
        $backupFile = Join-Path -Path $lockdownFolder -ChildPath $file
        if (Test-Path -LiteralPath $backupFile -PathType Leaf) {
            throw ([string]::Format([System.Globalization.CultureInfo]::InvariantCulture, [string]$settings.LockdownBackup.Message, $backupFile))
        }
    }
}
$agentSettings = Join-Path -Path (Join-Path -Path $root -ChildPath $settings.Components.Agent) -ChildPath 'appsettings.json'
if ([string]::IsNullOrEmpty($ServiceName)) {
    $ServiceName = Get-InstalledServiceName -AgentSettingsPath $agentSettings
    if ([string]::IsNullOrEmpty($ServiceName)) {
        throw "Nome del servizio non ricavabile da '$agentSettings': indica -ServiceName."
    }
}

# --- 1. Servizio ---------------------------------------------------------------------------------------

$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($null -ne $service) {
    if ($service.Status -ne 'Stopped' -and $PSCmdlet.ShouldProcess($ServiceName, 'Arresto del servizio')) {
        Stop-Service -Name $ServiceName -Force
    }
    if ($PSCmdlet.ShouldProcess($ServiceName, 'Rimozione del servizio')) {
        Remove-Service -Name $ServiceName
    }
}
else {
    Write-Verbose "Servizio '$ServiceName' non presente."
}

# --- 2. Programmi ----------------------------------------------------------------------------------------

if (Test-Path -LiteralPath $root -PathType Container) {
    $marker = Join-Path -Path $root -ChildPath $settings.MarkerFile
    if (Test-Path -LiteralPath $marker -PathType Leaf) {
        if ($PSCmdlet.ShouldProcess($root, 'Rimozione della cartella d''installazione')) {
            Remove-Item -LiteralPath $root -Recurse -Force
        }
    }
    else {
        Write-Warning "'$root' non contiene '$($settings.MarkerFile)': si rimuovono solo le sottocartelle dei componenti."
        foreach ($component in @('Agent', 'Shell', 'ClientUi', 'SessionHost')) {
            $folder = Join-Path -Path $root -ChildPath $settings.Components[$component]
            if ((Test-Path -LiteralPath $folder -PathType Container) -and $PSCmdlet.ShouldProcess($folder, 'Rimozione del componente')) {
                Remove-Item -LiteralPath $folder -Recurse -Force
            }
        }
    }
}

# --- 3. Sorgenti del registro eventi -------------------------------------------------------------------

foreach ($source in $settings.EventSources) {
    if ((Test-StationEventSource -Name $source) -and $PSCmdlet.ShouldProcess($source, 'Rimozione della sorgente del registro eventi')) {
        Unregister-StationEventSource -Name $source
    }
}

# --- 4. Dati (solo con -RemoveData) ---------------------------------------------------------------------

if ($RemoveData) {
    if ((Test-Path -LiteralPath $data -PathType Container) -and
        $PSCmdlet.ShouldProcess($data, 'Rimozione dei dati dell''agente (journal, token cifrato, cache): servirà una nuova registrazione')) {
        Remove-Item -LiteralPath $data -Recurse -Force
    }
}
else {
    Write-Information "Dati dell'agente conservati in '$data' (journal, token cifrato, cache): una reinstallazione non richiede una nuova registrazione. Usa -RemoveData per cancellarli." -InformationAction Continue
}
