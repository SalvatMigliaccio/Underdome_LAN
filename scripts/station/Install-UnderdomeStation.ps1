#Requires -Version 7.4
<#
.SYNOPSIS
  Installa o aggiorna agente, shell e frontend della postazione sul PC pilota (piano 046, M4).
.DESCRIPTION
  SOLO PC PILOTA, da PowerShell 7 avviato come amministratore, seguendo docs/guides/pilot-m4-agent-shell.md.
  Non eseguire mai sul PC di sviluppo (regola 6 di CLAUDE.md): lì si prova solo con Pester e Mock.

  Passi, ognuno confermato con ShouldProcess (con -WhatIf non cambia nulla):
    1. verifiche: amministratore, pacchetto completo, utente cliente esistente e NON amministratore (SC-01),
       WebView2 Runtime presente (altrimenti solo un avviso, Q75), cartella d'installazione sicura,
       -DataRoot sicura, direttamente in ProgramData e uguale alla cartella padre di Agent:DataDirectory del
       pacchetto (Agent:CacheDirectory diversa, non annidata e nella stessa radice; piano 055), radice dei dati e
       sottocartelle già esistenti (Agent, Cache, media) né collegamenti né create da altri utenti (piano 053);
    2. arresto del servizio dell'agente, se esiste già;
    3. copia di Agent, Shell, ClientUi e SessionHost (segnaposto della shell del cliente, piani 069 e 072) in -InstallRoot
       (sostituzione completa; gli appsettings.Local.json già presenti si conservano, quelli eventualmente presenti
       nel pacchetto si scartano);
    4. ACL di -InstallRoot: SYSTEM e Administrators controllo completo, Users lettura ed esecuzione,
       ereditarietà disattivata, ereditata da tutte le sottocartelle, SessionHost compresa (il cliente non può
       sostituire i binari, SC-01);
    5. Agent\appsettings.Local.json con Agent:ClientUserName e Agent:Shell:ExecutablePath, scritto solo se
       assente; mai segreti e mai Agent:Cleanup:PartialCleanupAcknowledged (Q69); percorsi della shell
       allineati a -InstallRoot se diversi da quelli del pacchetto;
    6. radice dei dati -DataRoot creata già protetta e con proprietario Administrators (o ACL riallineata
       senza cambiare il proprietario), con la stessa ACL che l'agente si aspetta (piano 052): SYSTEM e
       Administrators controllo completo, cliente solo lettura ed esecuzione sulla cartella; subito dopo la
       creazione si riverificano tipo, proprietario e ACL, e se non tornano lo script si ferma prima del
       servizio (piano 055); Agent, Cache e media li crea l'agente (piano 053, SC-01, SC-07);
    7. servizio LocalSystem ad avvio automatico con riavvio dopo errore e failureflag (AG-01);
    8. sorgenti del registro eventi di agente e shell;
    9. avvio del servizio solo con -Start.
  Non esegue 'enroll' (serve il codice monouso, Q71: passo manuale della guida) e non tocca utenti,
  shell di Windows, accesso automatico o criteri (M6). Nessun segreto negli argomenti o nei log.
.PARAMETER PackagePath
  Cartella prodotta da scripts/publish-station.ps1, con le sottocartelle Agent, Shell, ClientUi e SessionHost.
.PARAMETER ClientUserName
  Utente Windows standard del cliente, già creato a mano (Fase 0). Se è amministratore lo script si ferma.
.PARAMETER InstallRoot
  Cartella d'installazione (predefinita: %ProgramFiles%\Underdome).
.PARAMETER DataRoot
  Radice dei dati dell'agente (predefinita: %ProgramData%\Underdome). Deve stare direttamente in ProgramData
  (il nome è libero) e coincidere con la cartella padre di Agent:DataDirectory dell'appsettings.json
  dell'agente nel pacchetto.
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
    [ValidateNotNullOrEmpty()][string]$DataRoot = (Join-Path -Path $env:ProgramData -ChildPath 'Underdome'),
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

function Test-IsSystemFolder {
    <#
    .SYNOPSIS
      Vero se il percorso completo è la radice di un'unità o una cartella di sistema (Program Files, Windows,
      ProgramData, profili utente, ...).
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param([Parameter(Mandatory)][string]$FullPath)
    $forbidden = @([System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetPathRoot($FullPath)))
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
        if ([string]::Equals($FullPath, $item, [System.StringComparison]::OrdinalIgnoreCase)) {
            return $true
        }
    }
    $false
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
    if (Test-IsSystemFolder -FullPath $full) {
        throw "-InstallRoot non può essere una cartella di sistema o la radice di un'unità ('$full')."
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
        # Segnaposto della shell del cliente (piano 072, par. 5.5): richiesto da Set-UnderdomeLockdown.ps1.
        (Join-Path -Path (Join-Path -Path $Path -ChildPath $Settings.Components.SessionHost) -ChildPath $Settings.SessionHostExecutable)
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

function Get-PackageAgentDirectory {
    <#
    .SYNOPSIS
      Agent:<Key> (DataDirectory o CacheDirectory) dall'appsettings.json dell'agente nel pacchetto, con le
      variabili d'ambiente espanse come fa l'agente, senza separatore finale; '' se manca (NF-09).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$AgentSettingsPath,
        [Parameter(Mandatory)][ValidateSet('DataDirectory', 'CacheDirectory')][string]$Key
    )
    $config = Get-Content -LiteralPath $AgentSettingsPath -Raw | ConvertFrom-Json
    $agent = $config.PSObject.Properties['Agent']
    if ($null -eq $agent -or $null -eq $agent.Value -or $null -eq $agent.Value.PSObject.Properties[$Key]) {
        return ''
    }
    $value = [Environment]::ExpandEnvironmentVariables([string]$agent.Value.$Key).Trim()
    if ([string]::IsNullOrEmpty($value)) {
        return ''
    }
    if (-not [System.IO.Path]::IsPathFullyQualified($value)) {
        throw "Agent:$Key in '$AgentSettingsPath' deve essere un percorso assoluto (ricevuto: '$value')."
    }
    [System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetFullPath($value))
}

function Get-StationProgramDataFolder {
    <#
    .SYNOPSIS
      Cartella ProgramData letta dal sistema (CommonApplicationData), non dalle variabili d'ambiente (piano 054, Q94).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param()
    [Environment]::GetFolderPath([Environment+SpecialFolder]::CommonApplicationData)
}

function Assert-SafeDataRoot {
    <#
    .SYNOPSIS
      Rifiuta una radice dei dati relativa, radice di un'unità, cartella di sistema (ProgramData compresa),
      diversa dalla cartella padre di Agent:DataDirectory del pacchetto o non direttamente in ProgramData
      (piani 053 e 055, stesse regole dell'agente, piano 054 par. 5.4, Q94; NF-09).
    .DESCRIPTION
      Solo controlli sul testo del percorso: nessuna lettura del disco. Restituisce il percorso completo.
      PackageDataDirectory e PackageCacheDirectory arrivano già normalizzati da Get-PackageAgentDirectory
      (variabili espanse, GetFullPath, senza separatore finale). Confronti senza distinzione tra maiuscole e minuscole.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][AllowEmptyString()][string]$PackageDataDirectory,
        [AllowEmptyString()][string]$PackageCacheDirectory = '',
        [Parameter(Mandatory)][AllowEmptyString()][string]$ProgramDataFolder
    )
    $ignoreCase = [System.StringComparison]::OrdinalIgnoreCase
    if (-not [System.IO.Path]::IsPathFullyQualified($Path)) {
        throw "-DataRoot deve essere un percorso assoluto (ricevuto: '$Path')."
    }
    $full = [System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetFullPath($Path))
    if (Test-IsSystemFolder -FullPath $full) {
        throw "-DataRoot non può essere una cartella di sistema, ProgramData o la radice di un'unità ('$full')."
    }
    if ([string]::IsNullOrEmpty($PackageDataDirectory)) {
        throw 'Agent:DataDirectory mancante nell''appsettings.json dell''agente nel pacchetto: rigenera il pacchetto con scripts/publish-station.ps1.'
    }
    if (-not [string]::IsNullOrEmpty($PackageCacheDirectory)) {
        if ([string]::Equals($PackageCacheDirectory, $PackageDataDirectory, $ignoreCase)) {
            throw "Agent:CacheDirectory deve essere diversa da Agent:DataDirectory nel pacchetto ('$PackageDataDirectory')."
        }
        if ($PackageCacheDirectory.StartsWith($PackageDataDirectory + '\', $ignoreCase) -or $PackageDataDirectory.StartsWith($PackageCacheDirectory + '\', $ignoreCase)) {
            throw "Agent:CacheDirectory ('$PackageCacheDirectory') e Agent:DataDirectory ('$PackageDataDirectory') del pacchetto non possono essere una dentro l'altra."
        }
    }
    $expected = [System.IO.Path]::GetDirectoryName($PackageDataDirectory)
    if (-not [string]::Equals($full, $expected, $ignoreCase)) {
        throw "-DataRoot '$full' è diversa dalla cartella padre di Agent:DataDirectory del pacchetto ('$expected'): l'agente userebbe un'altra radice. Allinea -DataRoot o la configurazione dell'agente."
    }
    # Q94 = A: la radice sta direttamente in ProgramData (cartella del sistema), come richiede l'agente (piano 054).
    $programData = if ([string]::IsNullOrWhiteSpace($ProgramDataFolder)) { '' } else { [System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetFullPath($ProgramDataFolder)) }
    $parent = [System.IO.Path]::GetDirectoryName($full)
    if ([string]::IsNullOrEmpty($programData) -or -not [string]::Equals($parent, $programData, $ignoreCase)) {
        throw "-DataRoot deve stare direttamente in ProgramData ('$programData'), come richiede l'agente (ricevuto: '$full')."
    }
    if (-not [string]::IsNullOrEmpty($PackageCacheDirectory)) {
        $cacheRoot = [System.IO.Path]::GetDirectoryName($PackageCacheDirectory)
        if (-not [string]::Equals($cacheRoot, $full, $ignoreCase)) {
            throw "Agent:CacheDirectory del pacchetto ('$PackageCacheDirectory') deve stare nella radice dei dati '$full', come Agent:DataDirectory."
        }
    }
    $full
}

function Get-StationPathAttribute {
    <#
    .SYNOPSIS
      Attributi dell'elemento al percorso, letti senza seguire i collegamenti, o $null se non esiste.
    .DESCRIPTION
      Come l'agente (piano 052): FileInfo.Attributes legge l'elemento stesso, anche una junction o un collegamento
      simbolico con destinazione assente; per un percorso inesistente vale -1.
    #>
    [CmdletBinding()]
    [OutputType([System.IO.FileAttributes])]
    param([Parameter(Mandatory)][string]$Path)
    $attributes = [System.IO.FileInfo]::new($Path).Attributes
    if ([int]$attributes -eq -1) {
        return $null
    }
    $attributes
}

function Get-StationDirectoryProblem {
    <#
    .SYNOPSIS
      Messaggio d'errore se la cartella esistente non è sicura (collegamento, file, proprietario diverso da
      SYSTEM o Administrators), $null se è assente o sicura. Sola lettura: non segue i collegamenti.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string[]]$TrustedOwnerSids
    )
    $attributes = Get-StationPathAttribute -Path $Path
    if ($null -eq $attributes) {
        return $null
    }
    if (($attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
        return "La cartella dei dati '$Path' è un collegamento (junction o collegamento simbolico): controllarla e rimuoverla a mano prima di installare. Nessuna modifica eseguita."
    }
    if (($attributes -band [System.IO.FileAttributes]::Directory) -eq 0) {
        return "'$Path' esiste ma non è una cartella: controllarla e rimuoverla a mano prima di installare. Nessuna modifica eseguita."
    }
    $owner = (Get-Acl -LiteralPath $Path).GetOwner([System.Security.Principal.SecurityIdentifier])
    $ownerSid = if ($null -ne $owner) { $owner.Value } else { '' }
    if ($TrustedOwnerSids -notcontains $ownerSid) {
        return "La cartella dei dati '$Path' è stata creata da un altro utente (proprietario '$ownerSid', attesi SYSTEM o Administrators): controllarla e rimuoverla a mano prima di installare. Nessuna modifica eseguita."
    }
    $null
}

function Assert-StationDataTree {
    <#
    .SYNOPSIS
      Verifica dall'alto verso il basso la radice dei dati e le sottocartelle dell'agente già esistenti
      (Agent, Cache, media) e si ferma alla prima non sicura, senza scendere oltre un collegamento.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string[]]$Paths,
        [Parameter(Mandatory)][string[]]$TrustedOwnerSids
    )
    foreach ($path in $Paths) {
        $problem = Get-StationDirectoryProblem -Path $path -TrustedOwnerSids $TrustedOwnerSids
        if ($null -ne $problem) {
            throw $problem
        }
    }
}

function New-StationDataRootSecurity {
    <#
    .SYNOPSIS
      ACL della radice dei dati, identica a ProtectedDirectories.TraversableAcl dell'agente (piano 052, par. 5.1).
    .DESCRIPTION
      Protetta e senza voci copiate dal padre; FullControlSids (SYSTEM, Administrators) controllo completo ereditato
      da file e sottocartelle; SID del cliente ReadAndExecute solo su questa cartella (attraversamento verso
      Cache\media, nessuna scrittura). Nessuna voce per Users, Authenticated Users, Everyone o CREATOR OWNER.
      Equivalente: icacls <radice> /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" "*<SID cliente>:(RX)".
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Costruisce solo un oggetto in memoria: l''ACL la applica il chiamante dietro ShouldProcess.')]
    [CmdletBinding()]
    [OutputType([System.Security.AccessControl.DirectorySecurity])]
    param(
        [Parameter(Mandatory)][string[]]$FullControlSids,
        [Parameter(Mandatory)][string]$ClientSid,
        # Proprietario esplicito (piano 055): solo per la creazione. Senza, il descrittore non ha proprietario e Set-Acl
        # non cambia quello della cartella esistente.
        [string]$OwnerSid = ''
    )
    $acl = [System.Security.AccessControl.DirectorySecurity]::new()
    if (-not [string]::IsNullOrEmpty($OwnerSid)) {
        $acl.SetOwner([System.Security.Principal.SecurityIdentifier]::new($OwnerSid))
    }
    $acl.SetAccessRuleProtection($true, $false)
    $toChildren = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    $propagation = [System.Security.AccessControl.PropagationFlags]::None
    $allow = [System.Security.AccessControl.AccessControlType]::Allow
    foreach ($sid in $FullControlSids) {
        $identity = [System.Security.Principal.SecurityIdentifier]::new($sid)
        $acl.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new($identity, [System.Security.AccessControl.FileSystemRights]::FullControl, $toChildren, $propagation, $allow))
    }
    $client = [System.Security.Principal.SecurityIdentifier]::new($ClientSid)
    $acl.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new($client, [System.Security.AccessControl.FileSystemRights]::ReadAndExecute,
            [System.Security.AccessControl.InheritanceFlags]::None, $propagation, $allow))
    $acl
}

function Get-StationAclKey {
    <#
    .SYNOPSIS
      Voci di un'ACL normalizzate come nell'agente: raggruppate per SID, tipo, ereditarietà e propagazione,
      con i diritti uniti (Windows può dividere o unire le voci).
    #>
    [CmdletBinding()]
    [OutputType([string[]])]
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Rules)
    $groups = @{}
    foreach ($rule in $Rules) {
        $key = '{0}|{1}|{2}|{3}' -f $rule.IdentityReference.Value, [int]$rule.AccessControlType, [int]$rule.InheritanceFlags, [int]$rule.PropagationFlags
        $current = if ($groups.ContainsKey($key)) { $groups[$key] } else { 0 }
        $groups[$key] = $current -bor [int]$rule.FileSystemRights
    }
    @($groups.Keys | ForEach-Object { '{0}|{1}' -f $_, $groups[$_] } | Sort-Object)
}

function Test-StationDirectoryAcl {
    <#
    .SYNOPSIS
      Vero se l'ACL è protetta, senza voci ereditate e con le stesse voci di quella attesa (stesso confronto
      di WindowsFileSystemSecurity.MatchesExpected nell'agente, piano 052).
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)][System.Security.AccessControl.FileSystemSecurity]$Actual,
        [Parameter(Mandatory)][System.Security.AccessControl.FileSystemSecurity]$Expected
    )
    if (-not $Actual.AreAccessRulesProtected) {
        return $false
    }
    $sidType = [System.Security.Principal.SecurityIdentifier]
    $actualRules = @($Actual.GetAccessRules($true, $true, $sidType))
    if (@($actualRules | Where-Object { $_.IsInherited }).Count -gt 0) {
        return $false
    }
    $expectedRules = @($Expected.GetAccessRules($true, $false, $sidType))
    $left = @(Get-StationAclKey -Rules $actualRules)
    $right = @(Get-StationAclKey -Rules $expectedRules)
    ($left -join "`n") -ceq ($right -join "`n")
}

function New-StationProtectedDirectory {
    <#
    .SYNOPSIS
      Crea la cartella già con l'ACL indicata (nessun istante con l'ACL ereditata dal padre). La conferma
      ShouldProcess la chiede il chiamante.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'La conferma la chiede Initialize-StationDataRoot prima di chiamarla.')]
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][System.Security.AccessControl.DirectorySecurity]$Security
    )
    [System.IO.FileSystemAclExtensions]::Create([System.IO.DirectoryInfo]::new($Path), $Security)
}

function Get-StationCreatedDirectoryProblem {
    <#
    .SYNOPSIS
      Motivo per cui la cartella appena creata non è quella creata dallo script, $null se lo è (piano 055, come
      ProtectedDirectories dell'agente, piano 054 par. 5.3). Sola lettura: non segue i collegamenti.
    .DESCRIPTION
      Ordine: collegamento; cartella (assente o file al suo posto); proprietario fidato e uguale a quello appena
      impostato; ACL attesa (protetta, senza voci ereditate, stesse voci esplicite). FileSystemAclExtensions.Create
      su una cartella che esiste già non fa nulla: un utente che la crea nel frattempo viene scoperto qui.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][System.Security.AccessControl.DirectorySecurity]$Expected,
        [Parameter(Mandatory)][string]$CreationOwnerSid,
        [Parameter(Mandatory)][string[]]$TrustedOwnerSids
    )
    $attributes = Get-StationPathAttribute -Path $Path
    if ($null -eq $attributes) {
        return 'cartella assente'
    }
    if (($attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
        return 'collegamento'
    }
    if (($attributes -band [System.IO.FileAttributes]::Directory) -eq 0) {
        return 'non è una cartella'
    }
    $actual = Get-Acl -LiteralPath $Path
    $owner = $actual.GetOwner([System.Security.Principal.SecurityIdentifier])
    $ownerSid = if ($null -ne $owner) { $owner.Value } else { '' }
    if ($TrustedOwnerSids -notcontains $ownerSid -or $ownerSid -ne $CreationOwnerSid) {
        return "proprietario '$ownerSid'"
    }
    if (-not (Test-StationDirectoryAcl -Actual $actual -Expected $Expected)) {
        return 'ACL'
    }
    $null
}

function Initialize-StationDataRoot {
    <#
    .SYNOPSIS
      Crea la radice dei dati già protetta e con proprietario esplicito oppure, se esiste ed è sicura, ne riallinea
      l'ACL se diversa senza cambiarne il proprietario (piani 053 e 055, SC-01, SC-07). Un collegamento, una cartella
      di un altro proprietario o una radice cambiata durante la creazione fermano lo script senza modifiche.
      Le sottocartelle Agent, Cache e media le crea l'agente (piani 052 e 054).
    #>
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string[]]$FullControlSids,
        [Parameter(Mandatory)][string]$ClientSid,
        [Parameter(Mandatory)][string]$CreationOwnerSid,
        [Parameter(Mandatory)][string[]]$TrustedOwnerSids
    )
    # Senza proprietario: per il confronto e per Set-Acl su una radice esistente (il proprietario non si cambia).
    $security = New-StationDataRootSecurity -FullControlSids $FullControlSids -ClientSid $ClientSid
    # Verifica ripetuta subito prima di agire: la radice può essere cambiata dopo i controlli iniziali.
    $problem = Get-StationDirectoryProblem -Path $Path -TrustedOwnerSids $TrustedOwnerSids
    if ($null -ne $problem) {
        throw $problem
    }
    if ($null -eq (Get-StationPathAttribute -Path $Path)) {
        if ($PSCmdlet.ShouldProcess($Path, 'Creazione della radice dei dati già protetta, proprietario Administrators: SYSTEM e Administrators controllo completo, cliente lettura ed esecuzione sulla sola cartella')) {
            $creationSecurity = New-StationDataRootSecurity -FullControlSids $FullControlSids -ClientSid $ClientSid -OwnerSid $CreationOwnerSid
            New-StationProtectedDirectory -Path $Path -Security $creationSecurity
            # Verifica subito dopo la creazione (piano 055): nessun Set-Acl correttivo, il servizio non si crea.
            $reason = Get-StationCreatedDirectoryProblem -Path $Path -Expected $security -CreationOwnerSid $CreationOwnerSid -TrustedOwnerSids $TrustedOwnerSids
            if ($null -ne $reason) {
                throw "La radice dei dati '$Path' è cambiata durante la creazione (changed-during-create, motivo: $reason): controllarla e rimuoverla a mano prima di ripetere l'installazione. Servizio non creato."
            }
        }
        return
    }
    if (Test-StationDirectoryAcl -Actual (Get-Acl -LiteralPath $Path) -Expected $Security) {
        Write-Verbose "La radice dei dati '$Path' ha già l'ACL attesa: nessuna modifica."
        return
    }
    if ($PSCmdlet.ShouldProcess($Path, 'Riallineamento dell''ACL della radice dei dati: SYSTEM e Administrators controllo completo, cliente lettura ed esecuzione sulla sola cartella, ereditarietà disattivata')) {
        # DA VERIFICARE SUL PC PILOTA: 'icacls <DataRoot>' mostra solo le tre voci, nessuna (I) ereditata da ProgramData.
        Set-Acl -LiteralPath $Path -AclObject $Security
    }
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
$agentPackageSettings = Join-Path -Path $agentPackage -ChildPath 'appsettings.json'
$packageDataDirectory = Get-PackageAgentDirectory -AgentSettingsPath $agentPackageSettings -Key 'DataDirectory'
$packageCacheDirectory = Get-PackageAgentDirectory -AgentSettingsPath $agentPackageSettings -Key 'CacheDirectory'
$data = Assert-SafeDataRoot -Path $DataRoot -PackageDataDirectory $packageDataDirectory -PackageCacheDirectory $packageCacheDirectory `
    -ProgramDataFolder (Get-StationProgramDataFolder)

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

# Radice dei dati e sottocartelle dell'agente già esistenti (piano 053): un collegamento o una cartella creata da un
# altro utente ferma lo script qui, prima di qualunque modifica. L'ordine è dall'alto verso il basso.
$dataTree = [System.Collections.Generic.List[string]]::new()
$dataTree.Add($data)
$dataTree.Add($packageDataDirectory)
if (-not [string]::IsNullOrEmpty($packageCacheDirectory)) {
    $dataTree.Add($packageCacheDirectory)
    $dataTree.Add((Join-Path -Path $packageCacheDirectory -ChildPath $settings.DataRoot.MediaFolder))
}
Assert-StationDataTree -Paths $dataTree.ToArray() -TrustedOwnerSids $settings.DataRoot.TrustedOwnerSids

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
foreach ($component in @('Agent', 'Shell', 'ClientUi', 'SessionHost')) {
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

# --- 6. Radice dei dati (piano 053) ------------------------------------------------------------------------

# Dopo la copia, prima del servizio: l'agente trova la radice già protetta al primo avvio e non la crea mai lui
# con l'ACL ereditata da ProgramData (in cui un utente standard può creare cartelle).
# Creazione con proprietario esplicito Administrators e verifica subito dopo (piano 055): se la radice cambia nel frattempo lo
# script si ferma qui e il servizio non viene creato.
Initialize-StationDataRoot -Path $data -FullControlSids $settings.DataRoot.FullControlSids -ClientSid ([string]$clientUser.SID) `
    -CreationOwnerSid $settings.DataRoot.CreationOwnerSid -TrustedOwnerSids $settings.DataRoot.TrustedOwnerSids

# --- 7. Servizio ------------------------------------------------------------------------------------------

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

# --- 8. Sorgenti del registro eventi ----------------------------------------------------------------------

foreach ($source in $settings.EventSources) {
    if (-not (Test-StationEventSource -Name $source) -and
        $PSCmdlet.ShouldProcess($source, "Registrazione della sorgente nel registro eventi '$($settings.EventLogName)'")) {
        Register-StationEventSource -Name $source -LogName $settings.EventLogName
    }
}

# --- 9. Avvio facoltativo ----------------------------------------------------------------------------------

if ($Start) {
    if ($PSCmdlet.ShouldProcess($ServiceName, 'Avvio del servizio')) {
        Start-Service -Name $ServiceName
    }
}
else {
    Write-Information "Servizio '$ServiceName' installato ma non avviato: registra la postazione con 'enroll' (guida docs/guides/pilot-m4-agent-shell.md) e poi Start-Service $ServiceName." -InformationAction Continue
}
