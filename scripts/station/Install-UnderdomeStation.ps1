#Requires -Version 7.4
<#
.SYNOPSIS
  Installa o aggiorna agente, shell e frontend della postazione sul PC pilota (piano 046, M4).
.DESCRIPTION
  SOLO PC PILOTA, da PowerShell 7 avviato come amministratore, seguendo docs/guides/pilot-m4-agent-shell.md.
  Non eseguire mai sul PC di sviluppo (regola 6 di CLAUDE.md): lì si prova solo con Pester e Mock.

  Passi, ognuno confermato con ShouldProcess (con -WhatIf non cambia nulla):
    1. verifiche: amministratore, pacchetto completo, utente cliente esistente e NON amministratore (SC-01),
       WebView2 Runtime presente (altrimenti solo un avviso, Q75), cartella d'installazione sicura;
    2. arresto del servizio dell'agente, se esiste già;
    3. copia di Agent, Shell e ClientUi in -InstallRoot (sostituzione completa; gli appsettings.Local.json
       già presenti si conservano, quelli eventualmente presenti nel pacchetto si scartano);
    4. ACL di -InstallRoot: SYSTEM e Administrators controllo completo, Users lettura ed esecuzione,
       ereditarietà disattivata (il cliente non può sostituire i binari, SC-01);
    5. Agent\appsettings.Local.json con Agent:ClientUserName e Agent:Shell:ExecutablePath, scritto solo se
       assente; mai segreti e mai Agent:Cleanup:PartialCleanupAcknowledged (Q69); percorsi della shell
       allineati a -InstallRoot se diversi da quelli del pacchetto;
    6. servizio LocalSystem ad avvio automatico con riavvio dopo errore e failureflag (AG-01);
    7. sorgenti del registro eventi di agente e shell;
    8. avvio del servizio solo con -Start.
  Non esegue 'enroll' (serve il codice monouso, Q71: passo manuale della guida) e non tocca utenti,
  shell di Windows, accesso automatico o criteri (M6). Nessun segreto negli argomenti o nei log.
.PARAMETER PackagePath
  Cartella prodotta da scripts/publish-station.ps1, con le sottocartelle Agent, Shell e ClientUi.
.PARAMETER ClientUserName
  Utente Windows standard del cliente, già creato a mano (Fase 0). Se è amministratore lo script si ferma.
.PARAMETER InstallRoot
  Cartella d'installazione (predefinita: %ProgramFiles%\Underdome).
.PARAMETER ServiceName
  Nome del servizio. Predefinito: Agent:ServiceName di Agent\appsettings.json del pacchetto (NF-09).
.PARAMETER Start
  Avvia il servizio alla fine. Senza, il servizio resta fermo (prima va eseguito 'enroll').
.EXAMPLE
  ./Install-UnderdomeStation.ps1 -PackagePath .\station -ClientUserName Cliente -WhatIf
.EXAMPLE
  ./Install-UnderdomeStation.ps1 -PackagePath .\station -ClientUserName Cliente
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$PackagePath,
    # Nome SAM: niente caratteri vietati da Windows, al massimo 20 caratteri.
    [Parameter(Mandatory)][ValidatePattern('^[^\\/"\[\]:;|=,+*?<>@]{1,20}$')][string]$ClientUserName,
    [ValidateNotNullOrEmpty()][string]$InstallRoot = (Join-Path -Path $env:ProgramFiles -ChildPath 'Underdome'),
    [ValidatePattern('^$|^[A-Za-z0-9._-]{1,80}$')][string]$ServiceName = '',
    [switch]$Start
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

function Assert-SafeInstallRoot {
    <#
    .SYNOPSIS
      Rifiuta cartelle d'installazione pericolose: relative, radici di unità o cartelle di sistema.
    .DESCRIPTION
      La cartella riceve un'ACL protetta e la disinstallazione la cancella: non deve mai essere una
      cartella di Windows. Se esiste già, non è vuota e non ha il marcatore di una nostra installazione,
      lo script si ferma.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$MarkerFile
    )
    if (-not [System.IO.Path]::IsPathFullyQualified($Path)) {
        throw "-InstallRoot deve essere un percorso assoluto (ricevuto: '$Path')."
    }
    $full = [System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetFullPath($Path))
    $root = [System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetPathRoot($full))
    $forbidden = @($root)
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
            throw "-InstallRoot non può essere una cartella di sistema o la radice di un'unità ('$full')."
        }
    }
    if (Test-Path -LiteralPath $full -PathType Leaf) {
        throw "-InstallRoot '$full' è un file, non una cartella."
    }
    if (Test-Path -LiteralPath $full -PathType Container) {
        $hasMarker = Test-Path -LiteralPath (Join-Path -Path $full -ChildPath $MarkerFile) -PathType Leaf
        $hasContent = @(Get-ChildItem -LiteralPath $full -Force).Count -gt 0
        if ($hasContent -and -not $hasMarker) {
            throw "-InstallRoot '$full' esiste, non è vuota e non contiene '$MarkerFile': non è un'installazione Underdome. Scegli una cartella vuota o nuova."
        }
    }
    $full
}

function Assert-StationPackage {
    <#
    .SYNOPSIS
      Verifica che il pacchetto contenga agente, shell e frontend compilati.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][hashtable]$Settings
    )
    $required = @(
        (Join-Path -Path (Join-Path -Path $Path -ChildPath $Settings.Components.Agent) -ChildPath $Settings.AgentExecutable)
        (Join-Path -Path (Join-Path -Path $Path -ChildPath $Settings.Components.Agent) -ChildPath 'appsettings.json')
        (Join-Path -Path (Join-Path -Path $Path -ChildPath $Settings.Components.Shell) -ChildPath $Settings.ShellExecutable)
        (Join-Path -Path (Join-Path -Path $Path -ChildPath $Settings.Components.Shell) -ChildPath 'appsettings.json')
        (Join-Path -Path (Join-Path -Path $Path -ChildPath $Settings.Components.ClientUi) -ChildPath $Settings.ClientUiEntry)
    )
    foreach ($file in $required) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
            throw "Pacchetto incompleto: manca '$file'. Rigenera il pacchetto con scripts/publish-station.ps1."
        }
    }
}

function Get-PackageServiceName {
    <#
    .SYNOPSIS
      Agent:ServiceName dall'appsettings.json dell'agente nel pacchetto (NF-09).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][string]$AgentSettingsPath)
    $config = Get-Content -LiteralPath $AgentSettingsPath -Raw | ConvertFrom-Json
    $agent = $config.PSObject.Properties['Agent']
    $name = if ($null -ne $agent -and $null -ne $agent.Value.PSObject.Properties['ServiceName']) { [string]$agent.Value.ServiceName } else { '' }
    if ($name -notmatch '^[A-Za-z0-9._-]{1,80}$') {
        throw "Agent:ServiceName mancante o non valido in '$AgentSettingsPath': indica -ServiceName."
    }
    $name
}

function Get-StationClientUser {
    <#
    .SYNOPSIS
      Utente locale del cliente, o $null se non esiste.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Name)
    Get-LocalUser -Name $Name -ErrorAction SilentlyContinue
}

function Test-ClientUserIsAdministrator {
    <#
    .SYNOPSIS
      Vero se l'utente cliente è membro diretto del gruppo Administrators (SID S-1-5-32-544, nome localizzato).
    .DESCRIPTION
      Confronto per SID (indipendente dalla lingua di Windows) e, in riserva, per nome.
      Se l'elenco dei membri non si può leggere, lo script si ferma: in dubbio, non si installa (SC-01).
      DA VERIFICARE SUL PC PILOTA: Get-LocalGroupMember in PowerShell 7 (modulo LocalAccounts) e gruppi
      con membri orfani o di Microsoft Entra, che possono far fallire la lettura.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)][string]$UserName,
        [Parameter(Mandatory)][string]$UserSid
    )
    try {
        $members = @(Get-LocalGroupMember -SID 'S-1-5-32-544' -ErrorAction Stop)
    }
    catch {
        throw "Impossibile leggere i membri del gruppo Administrators ($($_.Exception.Message)): controlla a mano che '$UserName' sia un utente standard e riprova."
    }
    foreach ($member in $members) {
        if ([string]$member.SID -eq $UserSid) {
            return $true
        }
        $memberName = [string]$member.Name
        if ($memberName -ieq $UserName -or $memberName -ilike "*\$UserName") {
            return $true
        }
    }
    $false
}

function Test-WebView2Runtime {
    <#
    .SYNOPSIS
      Vero se il WebView2 Runtime Evergreen è installato per la macchina (Q75).
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param([Parameter(Mandatory)][string[]]$RegistryKeys)
    foreach ($key in $RegistryKeys) {
        $item = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue
        if ($null -eq $item) {
            continue
        }
        $version = $item.PSObject.Properties['pv']
        if ($null -ne $version -and -not [string]::IsNullOrWhiteSpace([string]$version.Value) -and [string]$version.Value -ne '0.0.0.0') {
            return $true
        }
    }
    $false
}

function New-StationAcl {
    <#
    .SYNOPSIS
      ACL della cartella d'installazione (SC-01): SYSTEM e Administrators controllo completo, Users lettura
      ed esecuzione, ereditarietà dal padre disattivata, regole ereditate da file e sottocartelle.
    .DESCRIPTION
      Solo SID noti (S-1-5-18, S-1-5-32-544, S-1-5-32-545): funziona con Windows in qualunque lingua.
      Restituisce l'oggetto senza applicarlo; lo applica Set-Acl nel passo 4.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Costruisce solo un oggetto in memoria: l''ACL la applica Set-Acl dietro ShouldProcess.')]
    [CmdletBinding()]
    [OutputType([System.Security.AccessControl.DirectorySecurity])]
    param()
    $acl = [System.Security.AccessControl.DirectorySecurity]::new()
    # Protetta (niente ACE ereditate da Program Files) e senza copiare quelle esistenti.
    $acl.SetAccessRuleProtection($true, $false)
    $inheritance = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    $propagation = [System.Security.AccessControl.PropagationFlags]::None
    $allow = [System.Security.AccessControl.AccessControlType]::Allow
    $rules = @(
        @{ Sid = 'S-1-5-18'; Rights = [System.Security.AccessControl.FileSystemRights]::FullControl }
        @{ Sid = 'S-1-5-32-544'; Rights = [System.Security.AccessControl.FileSystemRights]::FullControl }
        @{ Sid = 'S-1-5-32-545'; Rights = [System.Security.AccessControl.FileSystemRights]::ReadAndExecute }
    )
    foreach ($rule in $rules) {
        $identity = [System.Security.Principal.SecurityIdentifier]::new($rule.Sid)
        $acl.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new($identity, $rule.Rights, $inheritance, $propagation, $allow))
    }
    $acl
}

function Copy-StationComponent {
    <#
    .SYNOPSIS
      Sostituisce una sottocartella dell'installazione con quella del pacchetto, conservando
      l'appsettings.Local.json già installato e scartando quello eventualmente presente nel pacchetto.
    #>
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
    param(
        [Parameter(Mandatory)][string]$Source,
        [Parameter(Mandatory)][string]$Destination,
        [Parameter(Mandatory)][string]$LocalSettingsFile
    )
    if (-not $PSCmdlet.ShouldProcess($Destination, "Sostituzione con '$Source'")) {
        return
    }
    $localPath = Join-Path -Path $Destination -ChildPath $LocalSettingsFile
    $preserved = $null
    if (Test-Path -LiteralPath $localPath -PathType Leaf) {
        $preserved = Get-Content -LiteralPath $localPath -Raw
    }
    try {
        if (Test-Path -LiteralPath $Destination) {
            Remove-Item -LiteralPath $Destination -Recurse -Force
        }
        Copy-Item -LiteralPath $Source -Destination $Destination -Recurse -Force
        if (Test-Path -LiteralPath $localPath -PathType Leaf) {
            # Viene dal pacchetto: la configurazione locale non si distribuisce.
            Remove-Item -LiteralPath $localPath -Force
            Write-Warning "Scartato '$LocalSettingsFile' trovato nel pacchetto (la configurazione locale non si distribuisce)."
        }
    }
    finally {
        if ($null -ne $preserved) {
            if (-not (Test-Path -LiteralPath $Destination -PathType Container)) {
                $null = New-Item -ItemType Directory -Path $Destination -Force
            }
            Set-Content -LiteralPath $localPath -Value $preserved -NoNewline -Encoding utf8NoBOM
        }
    }
}

function Get-AgentLocalSettingContent {
    <#
    .SYNOPSIS
      Contenuto di Agent\appsettings.Local.json: solo utente cliente e percorso della shell.
    .DESCRIPTION
      Mai segreti, token, codici o indirizzi del server (li scrive 'enroll' nella cartella dei dati) e mai
      Agent:Cleanup:PartialCleanupAcknowledged: il consenso alla pulizia parziale lo aggiunge l'utente a mano (Q69).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$ClientUserName,
        [Parameter(Mandatory)][string]$ShellExecutablePath
    )
    $document = [ordered]@{
        _comment = 'Scritto da Install-UnderdomeStation.ps1 (piano 046) solo se assente. Nessun segreto. Server, CA e token li scrive enroll nella cartella dei dati.'
        Agent    = [ordered]@{
            ClientUserName = $ClientUserName
            Shell          = [ordered]@{ ExecutablePath = $ShellExecutablePath }
        }
    }
    $document | ConvertTo-Json -Depth 5
}

function Update-ShellPathSetting {
    <#
    .SYNOPSIS
      Allinea Shell:AgentExecutablePath e Shell:ClientUiDirectory dell'appsettings.json installato della shell
      a -InstallRoot, se diversi (la shell non legge appsettings.Local.json).
    #>
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
    param(
        [Parameter(Mandatory)][string]$SettingsPath,
        [Parameter(Mandatory)][string]$AgentExecutablePath,
        [Parameter(Mandatory)][string]$ClientUiDirectory
    )
    $config = Get-Content -LiteralPath $SettingsPath -Raw | ConvertFrom-Json
    $shellSection = $config.PSObject.Properties['Shell']
    if ($null -eq $shellSection -or $null -eq $shellSection.Value) {
        throw "Sezione Shell mancante in '$SettingsPath'."
    }
    $changed = $false
    foreach ($pair in @(@('AgentExecutablePath', $AgentExecutablePath), @('ClientUiDirectory', $ClientUiDirectory))) {
        $key = $pair[0]
        $wanted = $pair[1]
        $property = $shellSection.Value.PSObject.Properties[$key]
        $current = if ($null -ne $property) { [Environment]::ExpandEnvironmentVariables([string]$property.Value) } else { '' }
        if (-not [string]::Equals($current.TrimEnd('\'), $wanted.TrimEnd('\'), [System.StringComparison]::OrdinalIgnoreCase)) {
            $shellSection.Value | Add-Member -NotePropertyName $key -NotePropertyValue $wanted -Force
            $changed = $true
        }
    }
    if ($changed -and $PSCmdlet.ShouldProcess($SettingsPath, 'Allineamento di Shell:AgentExecutablePath e Shell:ClientUiDirectory alla cartella d''installazione')) {
        Set-Content -LiteralPath $SettingsPath -Value ($config | ConvertTo-Json -Depth 20) -Encoding utf8NoBOM
    }
}

function Get-StationServiceInfo {
    <#
    .SYNOPSIS
      Percorso dell'eseguibile e account di un servizio esistente (sola lettura).
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Name)
    Get-CimInstance -ClassName Win32_Service -Filter "Name='$Name'" -ErrorAction SilentlyContinue
}

function Invoke-ServiceControl {
    <#
    .SYNOPSIS
      Esegue sc.exe con gli argomenti dati e si ferma se il codice di uscita non è 0.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][string[]]$Arguments)
    $output = & sc.exe @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "sc.exe $($Arguments[0]) fallito con codice $LASTEXITCODE`: $(($output | Out-String).Trim())"
    }
}

function Test-StationEventSource {
    <#
    .SYNOPSIS
      Vero se la sorgente del registro eventi esiste già.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param([Parameter(Mandatory)][string]$Name)
    [System.Diagnostics.EventLog]::SourceExists($Name)
}

function Register-StationEventSource {
    <#
    .SYNOPSIS
      Registra una sorgente nel registro eventi indicato (la conferma ShouldProcess la chiede il chiamante).
      In PowerShell 7 New-EventLog esiste solo tramite la compatibilità con Windows PowerShell: si usa
      direttamente la classe .NET.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$LogName
    )
    [System.Diagnostics.EventLog]::CreateEventSource($Name, $LogName)
}

# --- 1. Verifiche (sola lettura) -------------------------------------------------------------------

if (-not (Test-IsAdministrator)) {
    throw 'Serve PowerShell 7 avviato come amministratore (Esegui come amministratore). Lo script non chiede l''elevazione da solo.'
}

$settings = Get-StationSetting -ScriptRoot $PSScriptRoot
$package = (Resolve-Path -LiteralPath $PackagePath).Path
Assert-StationPackage -Path $package -Settings $settings
$root = Assert-SafeInstallRoot -Path $InstallRoot -MarkerFile $settings.MarkerFile

$agentPackage = Join-Path -Path $package -ChildPath $settings.Components.Agent
$packageServiceName = Get-PackageServiceName -AgentSettingsPath (Join-Path -Path $agentPackage -ChildPath 'appsettings.json')
if ([string]::IsNullOrEmpty($ServiceName)) {
    $ServiceName = $packageServiceName
}
elseif ($ServiceName -ne $packageServiceName) {
    Write-Warning "-ServiceName '$ServiceName' è diverso da Agent:ServiceName ('$packageServiceName') del pacchetto: allinea la configurazione dell'agente."
}

$clientUser = Get-StationClientUser -Name $ClientUserName
if ($null -eq $clientUser) {
    throw "L'utente cliente '$ClientUserName' non esiste: crealo a mano come utente standard (Fase 0) e riprova."
}
if (Test-ClientUserIsAdministrator -UserName $ClientUserName -UserSid ([string]$clientUser.SID)) {
    throw "L'utente cliente '$ClientUserName' è membro di Administrators: il cliente non deve mai essere amministratore (SC-01). Toglilo dal gruppo e riprova."
}
if (-not (Test-WebView2Runtime -RegistryKeys $settings.WebView2ClientKeys)) {
    Write-Warning 'WebView2 Runtime non trovato: la shell non partirà finché non lo installi (Evergreen, per la macchina; Q75).'
}

$agentDir = Join-Path -Path $root -ChildPath $settings.Components.Agent
$shellDir = Join-Path -Path $root -ChildPath $settings.Components.Shell
$clientUiDir = Join-Path -Path $root -ChildPath $settings.Components.ClientUi
$agentExe = Join-Path -Path $agentDir -ChildPath $settings.AgentExecutable
$shellExe = Join-Path -Path $shellDir -ChildPath $settings.ShellExecutable

# --- 2. Arresto del servizio esistente ---------------------------------------------------------------

$existingService = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($null -ne $existingService) {
    $info = Get-StationServiceInfo -Name $ServiceName
    $currentPath = if ($null -ne $info) { ([string]$info.PathName).Trim().Trim('"') } else { '' }
    if (-not [string]::Equals($currentPath, $agentExe, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Il servizio '$ServiceName' esiste già con un altro eseguibile ('$currentPath'): disinstallalo con Uninstall-UnderdomeStation.ps1 e riprova."
    }
    if ($null -ne $info -and [string]$info.StartName -ne 'LocalSystem') {
        throw "Il servizio '$ServiceName' esiste già con l'account '$($info.StartName)' invece di LocalSystem: disinstallalo e riprova."
    }
    if ($existingService.Status -ne 'Stopped' -and $PSCmdlet.ShouldProcess($ServiceName, 'Arresto del servizio prima della copia')) {
        Stop-Service -Name $ServiceName -Force
    }
}

# --- 3. Copia dei componenti ---------------------------------------------------------------------------

if ($PSCmdlet.ShouldProcess($root, 'Creazione della cartella d''installazione e del marcatore')) {
    $null = New-Item -ItemType Directory -Path $root -Force
    Set-Content -LiteralPath (Join-Path -Path $root -ChildPath $settings.MarkerFile) -Value 'Cartella d''installazione Underdome (piano 046). Non cancellare: la usa Uninstall-UnderdomeStation.ps1.' -Encoding utf8NoBOM
}
foreach ($component in @('Agent', 'Shell', 'ClientUi')) {
    $folder = $settings.Components[$component]
    Copy-StationComponent -Source (Join-Path -Path $package -ChildPath $folder) -Destination (Join-Path -Path $root -ChildPath $folder) `
        -LocalSettingsFile $settings.LocalSettingsFile
}

# --- 4. ACL ----------------------------------------------------------------------------------------------

if ($PSCmdlet.ShouldProcess($root, 'ACL: SYSTEM e Administrators controllo completo, Users lettura ed esecuzione, ereditarietà disattivata')) {
    # DA VERIFICARE SUL PC PILOTA: 'icacls <InstallRoot>' mostra solo le tre voci, propagate a file e sottocartelle.
    Set-Acl -LiteralPath $root -AclObject (New-StationAcl)
}

# --- 5. Configurazione locale dell'agente e percorsi della shell -----------------------------------------

$agentLocal = Join-Path -Path $agentDir -ChildPath $settings.LocalSettingsFile
if (Test-Path -LiteralPath $agentLocal -PathType Leaf) {
    Write-Verbose "'$agentLocal' esiste già: non viene modificato."
}
elseif ($PSCmdlet.ShouldProcess($agentLocal, 'Scrittura di Agent:ClientUserName e Agent:Shell:ExecutablePath')) {
    Set-Content -LiteralPath $agentLocal -Value (Get-AgentLocalSettingContent -ClientUserName $ClientUserName -ShellExecutablePath $shellExe) -Encoding utf8NoBOM
}
$shellSettings = Join-Path -Path $shellDir -ChildPath 'appsettings.json'
if (Test-Path -LiteralPath $shellSettings -PathType Leaf) {
    Update-ShellPathSetting -SettingsPath $shellSettings -AgentExecutablePath $agentExe -ClientUiDirectory $clientUiDir
}

# --- 6. Servizio ------------------------------------------------------------------------------------------

if ($null -eq $existingService) {
    if ($PSCmdlet.ShouldProcess($ServiceName, "Creazione del servizio LocalSystem ad avvio automatico ('$agentExe')")) {
        # Percorso tra virgolette: contiene spazi (Program Files). Senza -Credential l'account è LocalSystem.
        $null = New-Service -Name $ServiceName -BinaryPathName "`"$agentExe`"" -DisplayName $settings.Service.DisplayName `
            -Description $settings.Service.Description -StartupType Automatic
    }
}
elseif ($PSCmdlet.ShouldProcess($ServiceName, 'Avvio automatico e descrizione')) {
    Set-Service -Name $ServiceName -StartupType Automatic -DisplayName $settings.Service.DisplayName -Description $settings.Service.Description
}
if ($PSCmdlet.ShouldProcess($ServiceName, "Ripristino: $($settings.Service.RecoveryActions), azzeramento dopo $($settings.Service.RecoveryResetSeconds) s, anche con codice di uscita diverso da 0 (AG-01)")) {
    Invoke-ServiceControl -Arguments @('failure', $ServiceName, 'reset=', [string]$settings.Service.RecoveryResetSeconds, 'actions=', $settings.Service.RecoveryActions)
    Invoke-ServiceControl -Arguments @('failureflag', $ServiceName, '1')
}

# --- 7. Sorgenti del registro eventi ----------------------------------------------------------------------

foreach ($source in $settings.EventSources) {
    if (-not (Test-StationEventSource -Name $source) -and
        $PSCmdlet.ShouldProcess($source, "Registrazione della sorgente nel registro eventi '$($settings.EventLogName)'")) {
        Register-StationEventSource -Name $source -LogName $settings.EventLogName
    }
}

# --- 8. Avvio facoltativo ----------------------------------------------------------------------------------

if ($Start) {
    if ($PSCmdlet.ShouldProcess($ServiceName, 'Avvio del servizio')) {
        Start-Service -Name $ServiceName
    }
}
else {
    Write-Information "Servizio '$ServiceName' installato ma non avviato: registra la postazione con 'enroll' (guida docs/guides/pilot-m4-agent-shell.md) e poi Start-Service $ServiceName." -InformationAction Continue
}
