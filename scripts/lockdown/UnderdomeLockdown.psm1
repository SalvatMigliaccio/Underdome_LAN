#Requires -Version 7.4
<#
.SYNOPSIS
  Funzioni comuni degli script di lockdown della postazione (piano 072; riusate dal piano 073).
.DESCRIPTION
  SOLO PC PILOTA. Il modulo non fa nulla quando viene importato: le funzioni le chiamano gli script
  Set-, Test- e Remove-UnderdomeLockdown.ps1, che passano il proprio $PSCmdlet così ogni modifica passa da
  ShouldProcess (-WhatIf, -Confirm) dello script chiamante.

  Contenuto: impostazioni e testi (UnderdomeLockdown.psd1), controlli iniziali, backup in
  %ProgramData%\Underdome\Lockdown\backup.json, montaggio dell'hive del profilo predefinito, scrittura
  idempotente delle voci di registro, ACL delle chiavi dei criteri, password casuale e segreto LSA.

  Regole: nessun hook, nessuna iniezione, nessun driver (AG-11, AG-13): solo registro, criteri, servizi, utenti
  locali e LSA. La password del cliente vive solo in una SecureString e nel segreto LSA (SC-01, regola 5 di
  CLAUDE.md): mai in output, log, file, trascrizioni o argomenti di programmi esterni.
  Mai HKCU di chi esegue: i criteri per il cliente vanno nell'hive del profilo predefinito (Q121 = A).
#>
Set-StrictMode -Version Latest

$script:UdlSettingsCache = $null

# --- Impostazioni e testi ----------------------------------------------------------------------------------

function Get-UdlSetting {
    <#
    .SYNOPSIS
      Impostazioni e testi da UnderdomeLockdown.psd1 accanto al modulo (NF-09, NF-10), letti una volta.
    #>
    [CmdletBinding()]
    [OutputType([hashtable])]
    param()
    if ($null -eq $script:UdlSettingsCache) {
        $path = Join-Path -Path $PSScriptRoot -ChildPath 'UnderdomeLockdown.psd1'
        $script:UdlSettingsCache = Import-PowerShellDataFile -LiteralPath $path
    }
    $script:UdlSettingsCache
}

function Get-UdlMessage {
    <#
    .SYNOPSIS
      Testo di UnderdomeLockdown.psd1 (Messages) con i segnaposto sostituiti.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$Key,
        [object[]]$Arguments = @()
    )
    $messages = (Get-UdlSetting).Messages
    if (-not $messages.ContainsKey($Key)) {
        throw "Testo '$Key' mancante in UnderdomeLockdown.psd1."
    }
    [string]::Format([System.Globalization.CultureInfo]::InvariantCulture, [string]$messages[$Key], $Arguments)
}

function Get-UdlStatus {
    <#
    .SYNOPSIS
      Etichetta di esito (OK, KO, AVVISO, INFO, NON VERIFICATO, ASSENTE) da UnderdomeLockdown.psd1.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][ValidateSet('Ok', 'Ko', 'Warning', 'Info', 'NotChecked', 'Absent')][string]$Name)
    [string](Get-UdlSetting).Status[$Name]
}

# --- Controlli iniziali (piano 072, par. 5.2) ------------------------------------------------------------------

function Test-UdlIsAdministrator {
    <#
    .SYNOPSIS
      Vero se il processo gira con un token di amministratore elevato.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param()
    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        [System.Security.Principal.WindowsPrincipal]::new($identity).IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)
    }
    finally {
        $identity.Dispose()
    }
}

function Get-UdlInstalledSessionMode {
    <#
    .SYNOPSIS
      Agent:SessionMode della configurazione installata dell'agente (appsettings.json, poi appsettings.Local.json che
      lo sostituisce se lo contiene). '' se non indicato; errore se la cartella non contiene appsettings.json.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$AgentDirectory,
        [Parameter(Mandatory)][string[]]$SettingsFiles
    )
    $first = Join-Path -Path $AgentDirectory -ChildPath $SettingsFiles[0]
    if (-not (Test-Path -LiteralPath $first -PathType Leaf)) {
        throw (Get-UdlMessage -Key 'AgentSettingsMissing' -Arguments $AgentDirectory)
    }
    $mode = ''
    foreach ($file in $SettingsFiles) {
        $path = Join-Path -Path $AgentDirectory -ChildPath $file
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            continue
        }
        $config = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable
        if ($null -ne $config -and $config.ContainsKey('Agent') -and $config['Agent'] -is [System.Collections.IDictionary] -and
            $config['Agent'].Contains('SessionMode')) {
            $mode = [string]$config['Agent']['SessionMode']
        }
    }
    $mode
}

function Test-UdlDefaultHiveMounted {
    <#
    .SYNOPSIS
      Vero se HKU\<nome> esiste già (hive lasciato montato da un'esecuzione interrotta).
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param([Parameter(Mandatory)][string]$MountName)
    Test-Path -LiteralPath "Registry::HKEY_USERS\$MountName"
}

function Assert-UdlPrerequisite {
    <#
    .SYNOPSIS
      Controlli iniziali prima di qualunque modifica (piano 072, par. 5.2; criterio 2; D-15, regola 6 di CLAUDE.md).
    .DESCRIPTION
      Nell'ordine: amministratore elevato; -ConfirmComputerName uguale al nome del computer (salvo -SkipComputerName,
      solo per Test-); servizio dell'agente installato (il PC di sviluppo non lo ha); Agent:SessionMode = Wts nella
      configurazione installata; hive del profilo predefinito non già montato. Restituisce -InstallRoot completo.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [AllowEmptyString()][string]$ConfirmComputerName = '',
        [Parameter(Mandatory)][string]$InstallRoot,
        [switch]$SkipComputerName
    )
    if (-not (Test-UdlIsAdministrator)) {
        throw (Get-UdlMessage -Key 'NotAdministrator')
    }
    if (-not $SkipComputerName -and -not [string]::Equals($ConfirmComputerName, $env:COMPUTERNAME, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw (Get-UdlMessage -Key 'ComputerNameMismatch' -Arguments $ConfirmComputerName)
    }
    if ($null -eq (Get-Service -Name $Settings.AgentServiceName -ErrorAction SilentlyContinue)) {
        throw (Get-UdlMessage -Key 'AgentServiceMissing' -Arguments $Settings.AgentServiceName)
    }
    if (-not [System.IO.Path]::IsPathFullyQualified($InstallRoot)) {
        throw (Get-UdlMessage -Key 'InstallRootInvalid' -Arguments $InstallRoot)
    }
    $root = [System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetFullPath($InstallRoot))
    $agentDirectory = Join-Path -Path $root -ChildPath $Settings.AgentComponent
    $mode = Get-UdlInstalledSessionMode -AgentDirectory $agentDirectory -SettingsFiles $Settings.AgentSettingsFiles
    if (-not [string]::Equals($mode, $Settings.RequiredSessionMode, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw (Get-UdlMessage -Key 'SessionModeMismatch' -Arguments $agentDirectory, $mode, $Settings.RequiredSessionMode)
    }
    if (Test-UdlDefaultHiveMounted -MountName $Settings.DefaultHiveMountName) {
        throw (Get-UdlMessage -Key 'HiveAlreadyMounted' -Arguments $Settings.DefaultHiveMountName)
    }
    $root
}

# --- Utente cliente e gruppi (SC-01) -----------------------------------------------------------------------------

function Get-UdlClientUser {
    <#
    .SYNOPSIS
      Utente locale del cliente, o $null se non esiste.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Name)
    Get-LocalUser -Name $Name -ErrorAction SilentlyContinue
}

function Test-UdlLocalGroupMember {
    <#
    .SYNOPSIS
      Vero se l'utente è membro diretto del gruppo (per SID e, in riserva, per nome). Se l'elenco non si legge: errore.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory, ParameterSetName = 'Sid')][string]$GroupSid,
        [Parameter(Mandatory, ParameterSetName = 'Name')][string]$GroupName,
        [Parameter(Mandatory)][string]$MemberName,
        [Parameter(Mandatory)][AllowEmptyString()][string]$MemberSid
    )
    $label = if ($PSCmdlet.ParameterSetName -eq 'Sid') { $GroupSid } else { $GroupName }
    try {
        $members = if ($PSCmdlet.ParameterSetName -eq 'Sid') {
            @(Get-LocalGroupMember -SID $GroupSid -ErrorAction Stop)
        }
        else {
            @(Get-LocalGroupMember -Name $GroupName -ErrorAction Stop)
        }
    }
    catch {
        throw (Get-UdlMessage -Key 'GroupMembersUnreadable' -Arguments $label, $_.Exception.Message)
    }
    foreach ($member in $members) {
        if (-not [string]::IsNullOrEmpty($MemberSid) -and [string]$member.SID -eq $MemberSid) {
            return $true
        }
        $name = [string]$member.Name
        if ($name -ieq $MemberName -or $name -ilike "*\$MemberName") {
            return $true
        }
    }
    $false
}

function Test-UdlClientUserIsAdministrator {
    <#
    .SYNOPSIS
      Vero se l'utente cliente è membro di Administrators (S-1-5-32-544, indipendente dalla lingua).
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][AllowEmptyString()][string]$Sid
    )
    Test-UdlLocalGroupMember -GroupSid 'S-1-5-32-544' -MemberName $Name -MemberSid $Sid
}

# --- Gruppo dei manutentori (piano 079, I-5; SC-02, SC-01) ---------------------------------------------------------
# Gruppo locale creato da Set-UnderdomeAppLocker.ps1: riceve in AppLocker le regole "tutto" come Administrators, ma, a
# differenza di Administrators, non è filtrato da UAC e vale anche nella sessione non elevata del gestore. Mai il cliente.

function Get-UdlLocalGroupSid {
    <#
    .SYNOPSIS
      SID di un gruppo locale, '' se il gruppo non esiste. Sola lettura.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][string]$Name)
    $group = Get-LocalGroup -Name $Name -ErrorAction SilentlyContinue
    if ($null -eq $group) {
        return ''
    }
    [string]$group.SID
}

function Get-UdlMaintainerMemberReport {
    <#
    .SYNOPSIS
      Classifica i membri del gruppo dei manutentori (piano 079, m1). Administrators: nomi degli utenti locali abilitati e
      membri di Administrators. Issues: una descrizione (testo di UnderdomeLockdown.psd1) per ogni altro membro: SID ben
      noti di cui fa parte anche il cliente (ForbiddenRuleSids di UnderdomeAppLocker.psd1: Everyone, Users, Authenticated
      Users, INTERACTIVE), gruppi o account non locali, utenti disabilitati, utenti non amministratori. Sola lettura; se
      l'elenco non si legge: errore.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory)][string]$GroupName)
    try {
        $members = @(Get-LocalGroupMember -Name $GroupName -ErrorAction Stop)
    }
    catch {
        throw (Get-UdlMessage -Key 'GroupMembersUnreadable' -Arguments $GroupName, $_.Exception.Message)
    }
    $wellKnown = @((Get-UdlAppLockerSetting).ForbiddenRuleSids)
    $names = [System.Collections.Generic.List[string]]::new()
    $issues = [System.Collections.Generic.List[string]]::new()
    foreach ($member in $members) {
        $sid = [string]$member.SID
        $memberName = [string]$member.Name
        if ($wellKnown -contains $sid) {
            $issues.Add((Get-UdlMessage -Key 'MaintainerMemberWellKnown' -Arguments $memberName, $sid))
            continue
        }
        $user = if ([string]::IsNullOrEmpty($sid)) { $null } else { Get-LocalUser -SID $sid -ErrorAction SilentlyContinue }
        if ($null -eq $user) {
            $issues.Add((Get-UdlMessage -Key 'MaintainerMemberNotLocalUser' -Arguments $memberName, $sid))
            continue
        }
        if (-not [bool]$user.Enabled) {
            $issues.Add((Get-UdlMessage -Key 'MaintainerMemberDisabled' -Arguments ([string]$user.Name)))
            continue
        }
        if (-not (Test-UdlClientUserIsAdministrator -Name ([string]$user.Name) -Sid $sid)) {
            $issues.Add((Get-UdlMessage -Key 'MaintainerMemberNotAdmin' -Arguments ([string]$user.Name)))
            continue
        }
        $names.Add([string]$user.Name)
    }
    [pscustomobject]@{
        Administrators = $names.ToArray()
        Issues         = $issues.ToArray()
    }
}

function Get-UdlMaintainerAdministrator {
    <#
    .SYNOPSIS
      Membri del gruppo dei manutentori che sono utenti locali abilitati e membri diretti di Administrators (nomi).
      Gli altri membri sono segnalati da Get-UdlMaintainerMemberReport (Issues). Se l'elenco non si legge: errore.
    #>
    [CmdletBinding()]
    [OutputType([string[]])]
    param([Parameter(Mandatory)][string]$GroupName)
    @((Get-UdlMaintainerMemberReport -GroupName $GroupName).Administrators)
}

function Get-UdlMaintainerPlan {
    <#
    .SYNOPSIS
      Controlli in sola lettura sul gruppo dei manutentori prima di qualunque modifica (piano 079, par. 5.4) e utenti da
      aggiungere. Errore se: un utente di -MaintainerUserName non è un utente locale, è il cliente o non è in
      Administrators; il cliente è già nel gruppo; con -Mode Enforce il gruppo, dopo le aggiunte, non avrebbe nessun
      amministratore locale abilitato (protezione contro il blocco dell'amministratore); con -Mode Enforce il gruppo contiene
      un membro che non è un utente locale abilitato e amministratore (piano 079, m1: per esempio Users, INTERACTIVE,
      Authenticated Users, Everyone, che darebbero al cliente le regole "tutto"). Con -Mode Audit solo avvisi.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [AllowEmptyCollection()][string[]]$MaintainerUserName = @(),
        [Parameter(Mandatory)][ValidateSet('Audit', 'Enforce')][string]$Mode
    )
    $groupName = [string]$Settings.MaintainerGroupName
    $group = Get-LocalGroup -Name $groupName -ErrorAction SilentlyContinue
    $client = Get-UdlClientUser -Name $Settings.ClientUserName
    $clientSid = if ($null -ne $client) { [string]$client.SID } else { '' }

    if ($null -ne $group -and $null -ne $client -and
        (Test-UdlLocalGroupMember -GroupName $groupName -MemberName $Settings.ClientUserName -MemberSid $clientSid)) {
        throw (Get-UdlMessage -Key 'MaintainerClientMember' -Arguments $Settings.ClientUserName, $groupName)
    }

    $memberReport = if ($null -ne $group) { Get-UdlMaintainerMemberReport -GroupName $groupName } else { $null }
    $existing = @(if ($null -ne $memberReport) { $memberReport.Administrators })
    $memberIssues = @(if ($null -ne $memberReport) { $memberReport.Issues })
    $toAdd = [System.Collections.Generic.List[string]]::new()
    $enabledAdded = 0
    foreach ($name in @($MaintainerUserName | Select-Object -Unique)) {
        $user = Get-LocalUser -Name $name -ErrorAction SilentlyContinue
        if ($null -eq $user) {
            throw (Get-UdlMessage -Key 'MaintainerUserMissing' -Arguments $name)
        }
        $userSid = [string]$user.SID
        if ([string]::Equals($name, [string]$Settings.ClientUserName, [System.StringComparison]::OrdinalIgnoreCase) -or
            [string]::Equals([string]$user.Name, [string]$Settings.ClientUserName, [System.StringComparison]::OrdinalIgnoreCase) -or
            (-not [string]::IsNullOrEmpty($clientSid) -and $userSid -eq $clientSid)) {
            throw (Get-UdlMessage -Key 'MaintainerIsClient' -Arguments $name)
        }
        if (-not (Test-UdlClientUserIsAdministrator -Name ([string]$user.Name) -Sid $userSid)) {
            throw (Get-UdlMessage -Key 'MaintainerNotAdmin' -Arguments $name, $groupName)
        }
        if ($null -ne $group -and (Test-UdlLocalGroupMember -GroupName $groupName -MemberName ([string]$user.Name) -MemberSid $userSid)) {
            continue
        }
        $toAdd.Add([string]$user.Name)
        if ([bool]$user.Enabled) {
            $enabledAdded++
        }
    }

    $adminCount = $existing.Count + $enabledAdded
    if ($adminCount -eq 0) {
        if ($Mode -eq 'Enforce') {
            throw (Get-UdlMessage -Key 'MaintainerGroupEmptyEnforce' -Arguments $groupName)
        }
        Write-Warning (Get-UdlMessage -Key 'MaintainerGroupEmptyAudit' -Arguments $groupName)
    }
    if ($memberIssues.Count -gt 0) {
        $issueText = $memberIssues -join '; '
        if ($Mode -eq 'Enforce') {
            throw (Get-UdlMessage -Key 'MaintainerMembersInvalidEnforce' -Arguments $groupName, $issueText)
        }
        Write-Warning (Get-UdlMessage -Key 'MaintainerMembersInvalidAudit' -Arguments $groupName, $issueText)
    }
    [pscustomobject]@{
        GroupName   = $groupName
        GroupExists = $null -ne $group
        UsersToAdd  = $toAdd.ToArray()
        AdminCount  = $adminCount
    }
}

function Invoke-UdlMaintainerGroupStep {
    <#
    .SYNOPSIS
      Crea il gruppo dei manutentori se manca e vi aggiunge gli utenti già controllati da Get-UdlMaintainerPlan, ognuno con
      ShouldProcess. Restituisce il SID del gruppo ('' se non esiste ancora, per esempio con -WhatIf).
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Usa ShouldProcess del $PSCmdlet dello script chiamante.')]
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][pscustomobject]$Plan
    )
    $groupName = $Plan.GroupName
    $group = Get-LocalGroup -Name $groupName -ErrorAction SilentlyContinue
    if ($null -eq $group -and $Cmdlet.ShouldProcess($groupName, 'Creazione del gruppo locale dei manutentori (regole AppLocker "tutto" anche senza elevazione) [SC-02]')) {
        $null = New-LocalGroup -Name $groupName -Description $Settings.MaintainerGroupDescription
        $group = Get-LocalGroup -Name $groupName -ErrorAction SilentlyContinue
    }
    foreach ($name in @($Plan.UsersToAdd)) {
        if ($Cmdlet.ShouldProcess($name, "Aggiunta al gruppo $groupName (amministratore locale) [SC-02]") -and $null -ne $group) {
            Add-LocalGroupMember -Name $groupName -Member $name
        }
    }
    Get-UdlLocalGroupSid -Name $groupName
}

function Get-UdlMaintainerReportRow {
    <#
    .SYNOPSIS
      Righe di verifica del gruppo dei manutentori (Test-UnderdomeLockdown.ps1): gruppo esistente, almeno un amministratore
      locale abilitato, nessun membro che non sia un utente locale abilitato e amministratore (piano 079, m1), cliente non
      membro.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject[]])]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [AllowNull()][object]$ClientUser
    )
    $groupName = [string]$Settings.MaintainerGroupName
    $group = Get-LocalGroup -Name $groupName -ErrorAction SilentlyContinue
    if ($null -eq $group) {
        New-UdlReportRow -Item "Gruppo $groupName" -Status 'Ko' -Req 'SC-02' -Detail (Get-UdlMessage -Key 'MaintainerGroupMissing' -Arguments $groupName)
        New-UdlReportRow -Item "Amministratori in $groupName" -Status 'NotChecked' -Req 'SC-02'
        New-UdlReportRow -Item "Membri ammessi in $groupName" -Status 'NotChecked' -Req 'SC-01', 'SC-02'
        New-UdlReportRow -Item "Utente non in $groupName" -Status 'NotChecked' -Req 'SC-01', 'SC-02'
        return
    }
    New-UdlReportRow -Item "Gruppo $groupName" -Status 'Ok' -Req 'SC-02' -Detail ([string]$group.SID)
    $memberReport = Get-UdlMaintainerMemberReport -GroupName $groupName
    $admins = @($memberReport.Administrators)
    $issues = @($memberReport.Issues)
    if ($admins.Count -gt 0) {
        New-UdlReportRow -Item "Amministratori in $groupName" -Status 'Ok' -Req 'SC-02' -Detail ($admins -join ', ')
    }
    else {
        New-UdlReportRow -Item "Amministratori in $groupName" -Status 'Ko' -Req 'SC-02' -Detail (Get-UdlMessage -Key 'MaintainerNoAdmin' -Arguments $groupName)
    }
    New-UdlReportRow -Item "Membri ammessi in $groupName" -Status $(if ($issues.Count -gt 0) { 'Ko' } else { 'Ok' }) -Req 'SC-01', 'SC-02' -Detail ($issues -join '; ')
    if ($null -eq $ClientUser) {
        New-UdlReportRow -Item "Utente non in $groupName" -Status 'NotChecked' -Req 'SC-01', 'SC-02'
        return
    }
    $member = Test-UdlLocalGroupMember -GroupName $groupName -MemberName ([string]$ClientUser.Name) -MemberSid ([string]$ClientUser.SID)
    New-UdlReportRow -Item "Utente non in $groupName" -Status $(if ($member) { 'Ko' } else { 'Ok' }) -Req 'SC-01', 'SC-02' -Detail $(if ($member) { 'membro' } else { '' })
}

function New-UdlClientPassword {
    <#
    .SYNOPSIS
      Password casuale (Q120 = A) in una SecureString di sola lettura: maiuscole, minuscole, cifre e simboli,
      generata con RandomNumberGenerator un carattere alla volta. Non esiste mai come stringa.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Crea solo un oggetto in memoria.')]
    [CmdletBinding()]
    [OutputType([securestring])]
    param([ValidateRange(20, 127)][int]$Length = 32)
    $classes = @('ABCDEFGHJKLMNPQRSTUVWXYZ', 'abcdefghijkmnopqrstuvwxyz', '23456789', '!#%+-.:=?@_')
    $alphabet = -join $classes
    $bounds = [System.Collections.Generic.List[int]]::new()
    $total = 0
    foreach ($class in $classes) {
        $total += $class.Length
        $bounds.Add($total)
    }
    while ($true) {
        $secure = [securestring]::new()
        $seen = [bool[]]::new($classes.Count)
        for ($i = 0; $i -lt $Length; $i++) {
            $index = [System.Security.Cryptography.RandomNumberGenerator]::GetInt32($alphabet.Length)
            $secure.AppendChar($alphabet[$index])
            for ($c = 0; $c -lt $bounds.Count; $c++) {
                if ($index -lt $bounds[$c]) {
                    $seen[$c] = $true
                    break
                }
            }
        }
        if (@($seen | Where-Object { -not $_ }).Count -eq 0) {
            $secure.MakeReadOnly()
            return $secure
        }
        $secure.Dispose()
    }
}

function Get-UdlUserProfile {
    <#
    .SYNOPSIS
      Profilo Windows dell'utente (Win32_UserProfile), o $null.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][ValidatePattern('^S-1-[0-9-]+$')][string]$Sid)
    Get-CimInstance -ClassName Win32_UserProfile -Filter "SID='$Sid'" -ErrorAction SilentlyContinue
}

function Get-UdlWindowsEdition {
    <#
    .SYNOPSIS
      EditionID di Windows (Professional, Core, ...), '' se non leggibile. Solo da annotare (piano 073).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param()
    $value = Get-UdlRegistryValue -Path 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -Name 'EditionID'
    if ($value.Exists) { [string]$value.Value } else { '' }
}

# --- Segreto LSA DefaultPassword (Q120 = A) ------------------------------------------------------------------------

$script:UdlLsaSource = @'
using System;
using System.Runtime.InteropServices;
using System.Security;

namespace Underdome.Lockdown
{
    // Piano 072: segreto LSA per l'accesso automatico (come Autologon di Sysinternals). La password arriva come
    // SecureString e si copia solo in memoria non gestita, azzerata subito dopo; nessuna stringa gestita.
    public static class LsaSecret
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct LSA_UNICODE_STRING
        {
            public ushort Length;
            public ushort MaximumLength;
            public IntPtr Buffer;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LSA_OBJECT_ATTRIBUTES
        {
            public int Length;
            public IntPtr RootDirectory;
            public IntPtr ObjectName;
            public uint Attributes;
            public IntPtr SecurityDescriptor;
            public IntPtr SecurityQualityOfService;
        }

        [DllImport("advapi32.dll")]
        private static extern uint LsaOpenPolicy(IntPtr systemName, ref LSA_OBJECT_ATTRIBUTES objectAttributes, uint desiredAccess, out IntPtr policyHandle);

        [DllImport("advapi32.dll")]
        private static extern uint LsaStorePrivateData(IntPtr policyHandle, ref LSA_UNICODE_STRING keyName, IntPtr privateData);

        [DllImport("advapi32.dll")]
        private static extern uint LsaOpenSecret(IntPtr policyHandle, ref LSA_UNICODE_STRING secretName, uint desiredAccess, out IntPtr secretHandle);

        [DllImport("advapi32.dll")]
        private static extern uint LsaClose(IntPtr objectHandle);

        [DllImport("advapi32.dll")]
        private static extern int LsaNtStatusToWinError(uint status);

        private const uint PolicyViewLocalInformation = 0x00000001;
        private const uint PolicyCreateSecret = 0x00000020;
        private const uint SecretQueryValue = 0x00000002;
        private const uint StatusObjectNameNotFound = 0xC0000034;

        private static IntPtr OpenPolicy(uint access)
        {
            var attributes = new LSA_OBJECT_ATTRIBUTES();
            attributes.Length = Marshal.SizeOf(typeof(LSA_OBJECT_ATTRIBUTES));
            IntPtr policy;
            uint status = LsaOpenPolicy(IntPtr.Zero, ref attributes, access, out policy);
            if (status != 0)
            {
                throw new System.ComponentModel.Win32Exception(LsaNtStatusToWinError(status));
            }
            return policy;
        }

        private static LSA_UNICODE_STRING Name(string name, out IntPtr buffer)
        {
            buffer = Marshal.StringToHGlobalUni(name);
            var result = new LSA_UNICODE_STRING();
            result.Buffer = buffer;
            result.Length = (ushort)(name.Length * 2);
            result.MaximumLength = (ushort)((name.Length + 1) * 2);
            return result;
        }

        // value == null: cancella il segreto.
        public static void Store(string keyName, SecureString value)
        {
            IntPtr policy = OpenPolicy(PolicyCreateSecret);
            IntPtr nameBuffer = IntPtr.Zero;
            IntPtr secretBuffer = IntPtr.Zero;
            IntPtr data = IntPtr.Zero;
            try
            {
                LSA_UNICODE_STRING name = Name(keyName, out nameBuffer);
                if (value != null)
                {
                    secretBuffer = Marshal.SecureStringToGlobalAllocUnicode(value);
                    var secret = new LSA_UNICODE_STRING();
                    secret.Buffer = secretBuffer;
                    secret.Length = (ushort)(value.Length * 2);
                    secret.MaximumLength = (ushort)((value.Length + 1) * 2);
                    data = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(LSA_UNICODE_STRING)));
                    Marshal.StructureToPtr(secret, data, false);
                }
                uint status = LsaStorePrivateData(policy, ref name, data);
                if (status != 0 && !(value == null && status == StatusObjectNameNotFound))
                {
                    throw new System.ComponentModel.Win32Exception(LsaNtStatusToWinError(status));
                }
            }
            finally
            {
                if (data != IntPtr.Zero) { Marshal.FreeHGlobal(data); }
                if (secretBuffer != IntPtr.Zero) { Marshal.ZeroFreeGlobalAllocUnicode(secretBuffer); }
                if (nameBuffer != IntPtr.Zero) { Marshal.FreeHGlobal(nameBuffer); }
                LsaClose(policy);
            }
        }

        // 1 presente, 0 assente, -1 non determinabile. Apre il segreto senza leggerne il valore.
        public static int Exists(string keyName)
        {
            IntPtr policy = OpenPolicy(PolicyViewLocalInformation);
            IntPtr nameBuffer = IntPtr.Zero;
            try
            {
                LSA_UNICODE_STRING name = Name(keyName, out nameBuffer);
                IntPtr secret;
                uint status = LsaOpenSecret(policy, ref name, SecretQueryValue, out secret);
                if (status == 0)
                {
                    LsaClose(secret);
                    return 1;
                }
                return status == StatusObjectNameNotFound ? 0 : -1;
            }
            finally
            {
                if (nameBuffer != IntPtr.Zero) { Marshal.FreeHGlobal(nameBuffer); }
                LsaClose(policy);
            }
        }
    }
}
'@

function Initialize-UdlLsaInterop {
    <#
    .SYNOPSIS
      Compila la classe C# del segreto LSA solo quando serve (passo 2 dell'accesso automatico).
    #>
    [CmdletBinding()]
    param()
    if ($null -eq ('Underdome.Lockdown.LsaSecret' -as [type])) {
        Add-Type -TypeDefinition $script:UdlLsaSource -Language CSharp
    }
}

function Set-LsaDefaultPassword {
    <#
    .SYNOPSIS
      Scrive la password nel segreto LSA DefaultPassword (Q120 = A). La conferma ShouldProcess la chiede il chiamante.
    .DESCRIPTION
      DA VERIFICARE SUL PC PILOTA: accesso automatico riuscito dopo il riavvio senza valore DefaultPassword nel registro.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'La conferma la chiede lo script chiamante (Invoke-UdlAutoLogonStep).')]
    [CmdletBinding()]
    param([Parameter(Mandatory)][securestring]$Password)
    Initialize-UdlLsaInterop
    try {
        [Underdome.Lockdown.LsaSecret]::Store((Get-UdlSetting).Winlogon.LsaSecretName, $Password)
    }
    catch {
        throw (Get-UdlMessage -Key 'LsaFailed' -Arguments $_.Exception.HResult)
    }
}

function Clear-LsaDefaultPassword {
    <#
    .SYNOPSIS
      Cancella il segreto LSA DefaultPassword (LsaStorePrivateData con valore nullo). Conferma a carico del chiamante.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'La conferma la chiede lo script chiamante.')]
    [CmdletBinding()]
    param()
    Initialize-UdlLsaInterop
    try {
        [Underdome.Lockdown.LsaSecret]::Store((Get-UdlSetting).Winlogon.LsaSecretName, $null)
    }
    catch {
        throw (Get-UdlMessage -Key 'LsaFailed' -Arguments $_.Exception.HResult)
    }
}

function Test-LsaDefaultPassword {
    <#
    .SYNOPSIS
      Presenza del segreto LSA DefaultPassword senza leggerne il valore: Present, Absent o Unknown.
    .DESCRIPTION
      DA VERIFICARE SUL PC PILOTA: LsaOpenSecret su DefaultPassword da amministratore restituisce "presente".
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param()
    Initialize-UdlLsaInterop
    try {
        switch ([Underdome.Lockdown.LsaSecret]::Exists((Get-UdlSetting).Winlogon.LsaSecretName)) {
            1 { 'Present' }
            0 { 'Absent' }
            default { 'Unknown' }
        }
    }
    catch {
        'Unknown'
    }
}

# --- Registro: primitive (le uniche che toccano davvero il registro) -------------------------------------------------

function ConvertTo-UdlProviderPath {
    <#
    .SYNOPSIS
      Percorso del provider Registry:: per Scope Machine (HKLM) o DefaultUser (hive montato in HKU). Mai HKCU.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][ValidateSet('Machine', 'DefaultUser')][string]$Scope,
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$MountName
    )
    if ($Scope -eq 'Machine') {
        "Registry::HKEY_LOCAL_MACHINE\$Path"
    }
    else {
        "Registry::HKEY_USERS\$MountName\$Path"
    }
}

function Get-UdlRegistryValue {
    <#
    .SYNOPSIS
      Valore di registro senza espandere le variabili: oggetto con Exists, Kind e Value.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Name
    )
    $absent = [pscustomobject]@{ Exists = $false; Kind = ''; Value = $null }
    $key = Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue
    if ($null -eq $key) {
        return $absent
    }
    try {
        if (@($key.GetValueNames()) -notcontains $Name) {
            return $absent
        }
        [pscustomobject]@{
            Exists = $true
            Kind   = [string]$key.GetValueKind($Name)
            Value  = $key.GetValue($Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        }
    }
    finally {
        # Handle chiuso subito: altrimenti 'reg.exe unload' fallisce.
        $key.Dispose()
    }
}

function ConvertTo-UdlRegistryData {
    <#
    .SYNOPSIS
      Converte un valore nel tipo .NET atteso dal tipo di registro (DWord, QWord, Binary, MultiString, String, ExpandString).
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Kind,
        [AllowNull()][object]$Value
    )
    switch ($Kind) {
        'DWord' { return [int]$Value }
        'QWord' { return [long]$Value }
        'Binary' { return , [byte[]]@($Value) }
        'MultiString' { return , [string[]]@($Value) }
        default { return [string]$Value }
    }
}

function Set-UdlRegistryValue {
    <#
    .SYNOPSIS
      Scrive un valore di registro, creando la chiave se manca. La conferma ShouldProcess la chiede il chiamante.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Primitiva: la conferma la chiede Set-UdlDesiredRegistryValue con il $PSCmdlet dello script.')]
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$Kind,
        [AllowNull()][object]$Value
    )
    if (-not (Test-Path -LiteralPath $Path)) {
        $null = New-Item -Path $Path -Force
    }
    Set-ItemProperty -LiteralPath $Path -Name $Name -Value (ConvertTo-UdlRegistryData -Kind $Kind -Value $Value) -Type $Kind
}

function Remove-UdlRegistryValue {
    <#
    .SYNOPSIS
      Elimina un valore di registro, se c'è. La conferma ShouldProcess la chiede il chiamante.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Primitiva: la conferma la chiede il chiamante con il $PSCmdlet dello script.')]
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Name
    )
    if (Test-Path -LiteralPath $Path) {
        Remove-ItemProperty -LiteralPath $Path -Name $Name -ErrorAction SilentlyContinue
    }
}

function Get-UdlRegistryKeySddl {
    <#
    .SYNOPSIS
      SDDL (proprietario, gruppo, DACL) di una chiave di registro, o $null se la chiave non esiste.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) {
        return $null
    }
    $acl = Get-Acl -LiteralPath $Path
    $acl.GetSecurityDescriptorSddlForm([System.Security.AccessControl.AccessControlSections]'Owner, Group, Access')
}

function Set-UdlRegistryKeySddl {
    <#
    .SYNOPSIS
      Applica proprietario e DACL da un SDDL a una chiave di registro. Conferma a carico del chiamante.
    .DESCRIPTION
      DA VERIFICARE SUL PC PILOTA: dopo Set-Acl le sottochiavi ereditano le nuove voci (Get-Acl su ...\Policies\System).
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Primitiva: la conferma la chiede il chiamante con il $PSCmdlet dello script.')]
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Sddl
    )
    $security = [System.Security.AccessControl.RegistrySecurity]::new()
    $security.SetSecurityDescriptorSddlForm($Sddl)
    Set-Acl -LiteralPath $Path -AclObject $security
}

function Invoke-UdlRegExe {
    <#
    .SYNOPSIS
      Esegue reg.exe (solo load e unload dell'hive) e si ferma se il codice di uscita non è 0.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][string[]]$Arguments)
    if ($Arguments[0] -notin @('load', 'unload')) {
        throw "reg.exe: comando non ammesso '$($Arguments[0])' (solo load e unload)."
    }
    $output = & reg.exe @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw (Get-UdlMessage -Key 'RegExeFailed' -Arguments $Arguments[0], $LASTEXITCODE, (($output | Out-String).Trim()))
    }
}

function Get-UdlDefaultUserHivePath {
    <#
    .SYNOPSIS
      Percorso di NTUSER.DAT del profilo predefinito, letto da ProfileList\Default (nessun percorso fisso, NF-09).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][hashtable]$Settings)
    $value = Get-UdlRegistryValue -Path "Registry::HKEY_LOCAL_MACHINE\$($Settings.ProfileListPath)" -Name 'Default'
    $folder = if ($value.Exists) { [Environment]::ExpandEnvironmentVariables([string]$value.Value) } else { '' }
    $hive = if ([string]::IsNullOrWhiteSpace($folder)) { '' } else { Join-Path -Path $folder -ChildPath $Settings.DefaultHiveFile }
    if ([string]::IsNullOrEmpty($hive) -or -not (Test-Path -LiteralPath $hive -PathType Leaf)) {
        throw (Get-UdlMessage -Key 'DefaultProfileMissing' -Arguments $hive)
    }
    $hive
}

function Mount-UdlDefaultUserHive {
    <#
    .SYNOPSIS
      Monta l'hive del profilo predefinito in HKU\<nome> (Q121 = A). La conferma la chiede il chiamante.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][hashtable]$Settings)
    $hive = Get-UdlDefaultUserHivePath -Settings $Settings
    Invoke-UdlRegExe -Arguments @('load', "HKU\$($Settings.DefaultHiveMountName)", $hive)
}

function Dismount-UdlDefaultUserHive {
    <#
    .SYNOPSIS
      Smonta HKU\<nome>, chiudendo prima gli handle rimasti aperti dal provider del registro; fino a 5 tentativi.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][hashtable]$Settings)
    $lastError = ''
    for ($attempt = 1; $attempt -le 5; $attempt++) {
        [System.GC]::Collect()
        [System.GC]::WaitForPendingFinalizers()
        try {
            Invoke-UdlRegExe -Arguments @('unload', "HKU\$($Settings.DefaultHiveMountName)")
            return
        }
        catch {
            $lastError = $_.Exception.Message
            Start-Sleep -Milliseconds 500
        }
    }
    throw (Get-UdlMessage -Key 'HiveUnloadFailed' -Arguments $Settings.DefaultHiveMountName, $lastError)
}

# --- Voci di registro desiderate ---------------------------------------------------------------------------------------

function ConvertTo-UdlEntry {
    <#
    .SYNOPSIS
      Voce di registro normalizzata: Id, Scope, Path, Name, Type, Value, Ensure (Present | Absent), Req, Sensitive.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory)][System.Collections.IDictionary]$Entry)
    $ensure = if ($Entry.Contains('Ensure') -and -not [string]::IsNullOrEmpty([string]$Entry['Ensure'])) { [string]$Entry['Ensure'] } else { 'Present' }
    $type = if ($Entry.Contains('Type')) { [string]$Entry['Type'] } else { '' }
    $value = if ($Entry.Contains('Value')) { $Entry['Value'] } else { $null }
    if ($ensure -eq 'Present' -and $type -eq 'Binary') {
        $value = [byte[]]@($value)
    }
    [pscustomobject]@{
        Id        = [string]$Entry['Id']
        Scope     = [string]$Entry['Scope']
        Path      = [string]$Entry['Path']
        Name      = [string]$Entry['Name']
        Type      = $type
        Value     = $value
        Ensure    = $ensure
        Req       = @($Entry['Req'])
        Sensitive = ($Entry.Contains('Sensitive') -and [bool]$Entry['Sensitive'])
    }
}

function Get-UdlWinlogonEntry {
    <#
    .SYNOPSIS
      Voci di Winlogon per l'accesso automatico del cliente (AG-05, Q120 = A): AutoAdminLogon, ForceAutoLogon,
      DefaultUserName, DefaultDomainName; DefaultPassword e AutoLogonCount da eliminare.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject[]])]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][string]$ClientUserName,
        [Parameter(Mandatory)][string]$ComputerName
    )
    $winlogon = $Settings.Winlogon
    $values = @($winlogon.Values) + @(
        @{ Name = 'DefaultUserName'; Type = 'String'; Value = $ClientUserName }
        @{ Name = 'DefaultDomainName'; Type = 'String'; Value = $ComputerName }
    )
    foreach ($item in $values) {
        ConvertTo-UdlEntry -Entry @{ Id = "Winlogon.$($item.Name)"; Scope = 'Machine'; Path = $winlogon.Path; Name = $item.Name; Type = $item.Type; Value = $item.Value; Req = $winlogon.Req }
    }
    foreach ($item in $winlogon.RemovedValues) {
        ConvertTo-UdlEntry -Entry @{ Id = "Winlogon.$($item.Name)"; Scope = 'Machine'; Path = $winlogon.Path; Name = $item.Name; Ensure = 'Absent'; Sensitive = [bool]$item.Sensitive; Req = $winlogon.Req }
    }
}

function Get-UdlMachineEntry {
    <#
    .SYNOPSIS
      Voci di macchina (HKLM) del par. 5.4 più la Scancode Map (Q122 = A).
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject[]])]
    param([Parameter(Mandatory)][hashtable]$Settings)
    foreach ($entry in $Settings.RegistryEntries) {
        if ($entry.Scope -eq 'Machine') {
            ConvertTo-UdlEntry -Entry $entry
        }
    }
    $map = $Settings.ScancodeMap
    ConvertTo-UdlEntry -Entry @{ Id = $map.Id; Scope = 'Machine'; Path = $map.Path; Name = $map.Name; Type = $map.Type; Value = $map.Value; Req = $map.Req }
}

function Get-UdlDefaultUserEntry {
    <#
    .SYNOPSIS
      Voci dell'hive del profilo predefinito: criterio della shell (AG-06) e voci DefaultUser del par. 5.4.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject[]])]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][string]$SessionHostPath
    )
    $shell = $Settings.Shell
    ConvertTo-UdlEntry -Entry @{ Id = 'Shell.SessionHost'; Scope = 'DefaultUser'; Path = $shell.Path; Name = $shell.Name; Type = 'String'; Value = $SessionHostPath; Req = $shell.Req }
    foreach ($entry in $Settings.RegistryEntries) {
        if ($entry.Scope -eq 'DefaultUser') {
            ConvertTo-UdlEntry -Entry $entry
        }
    }
}

function Test-UdlRegistryValueMatch {
    <#
    .SYNOPSIS
      Vero se il valore attuale è già quello desiderato (tipo e dato; stringhe senza distinzione di maiuscole).
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)][pscustomobject]$Current,
        [Parameter(Mandatory)][pscustomobject]$Entry
    )
    if ($Entry.Ensure -eq 'Absent') {
        return -not $Current.Exists
    }
    if (-not $Current.Exists -or [string]$Current.Kind -ne $Entry.Type) {
        return $false
    }
    switch ($Entry.Type) {
        'Binary' { return ((@($Current.Value) -join ',') -eq (@($Entry.Value) -join ',')) }
        'MultiString' { return ((@($Current.Value) -join "`n") -eq (@($Entry.Value) -join "`n")) }
        'DWord' { return ([long]$Current.Value -eq [long]$Entry.Value) }
        'QWord' { return ([long]$Current.Value -eq [long]$Entry.Value) }
        default { return [string]::Equals([string]$Current.Value, [string]$Entry.Value, [System.StringComparison]::OrdinalIgnoreCase) }
    }
}

function Format-UdlRegistryValue {
    <#
    .SYNOPSIS
      Testo leggibile di un valore (binario in esadecimale). Mai per i valori sensibili.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([AllowNull()][object]$Value, [string]$Kind = '')
    if ($null -eq $Value) {
        return '(assente)'
    }
    if ($Kind -eq 'Binary' -or $Value -is [byte[]]) {
        return (@($Value) | ForEach-Object { '{0:X2}' -f [int]$_ }) -join ' '
    }
    if ($Value -is [array]) {
        return (@($Value) -join '; ')
    }
    [string]$Value
}

# --- Backup (piano 072, par. 5.3) ------------------------------------------------------------------------------------

function Get-UdlProgramDataFolder {
    <#
    .SYNOPSIS
      ProgramData letta dal sistema (CommonApplicationData), non dalle variabili d'ambiente.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param()
    [Environment]::GetFolderPath([Environment+SpecialFolder]::CommonApplicationData)
}

function Get-UdlBackupPath {
    <#
    .SYNOPSIS
      Percorso di backup.json (ProgramData\Underdome\Lockdown\backup.json).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][hashtable]$Settings)
    Join-Path -Path (Join-Path -Path (Get-UdlProgramDataFolder) -ChildPath $Settings.BackupFolder) -ChildPath $Settings.BackupFile
}

function New-UdlBackup {
    <#
    .SYNOPSIS
      Backup vuoto in memoria.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Crea solo un oggetto in memoria.')]
    [CmdletBinding()]
    [OutputType([hashtable])]
    param()
    @{
        Version  = 1
        Registry = @{}
        KeyAcl   = @{}
        Services = @{}
    }
}

function Read-UdlBackup {
    <#
    .SYNOPSIS
      Backup letto da file, o un backup vuoto se il file non c'è. Un file illeggibile ferma lo script.
    #>
    [CmdletBinding()]
    [OutputType([System.Collections.IDictionary])]
    param([Parameter(Mandatory)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        return (New-UdlBackup)
    }
    try {
        $backup = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable
    }
    catch {
        throw (Get-UdlMessage -Key 'BackupUnreadable' -Arguments $Path, $_.Exception.Message)
    }
    if ($null -eq $backup -or $backup -isnot [System.Collections.IDictionary]) {
        throw (Get-UdlMessage -Key 'BackupUnreadable' -Arguments $Path, 'formato')
    }
    foreach ($section in @('Registry', 'KeyAcl', 'Services')) {
        if (-not $backup.Contains($section) -or $backup[$section] -isnot [System.Collections.IDictionary]) {
            $backup[$section] = @{}
        }
    }
    # Soglia di blocco (piano 080): assente se mai cambiata; se c'è deve essere un oggetto.
    if ($backup.Contains('AccountLockout') -and $null -ne $backup['AccountLockout'] -and $backup['AccountLockout'] -isnot [System.Collections.IDictionary]) {
        throw (Get-UdlMessage -Key 'BackupUnreadable' -Arguments $Path, 'AccountLockout')
    }
    $backup
}

function Get-UdlDirectoryProblem {
    <#
    .SYNOPSIS
      Motivo per cui una cartella esistente non è sicura (collegamento, file, proprietario non fidato), $null se è
      assente o sicura. Non segue i collegamenti.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string[]]$TrustedOwnerSids
    )
    $attributes = [System.IO.FileInfo]::new($Path).Attributes
    if ([int]$attributes -eq -1) {
        return $null
    }
    if (($attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
        return 'collegamento'
    }
    if (($attributes -band [System.IO.FileAttributes]::Directory) -eq 0) {
        return 'non è una cartella'
    }
    $owner = (Get-Acl -LiteralPath $Path).GetOwner([System.Security.Principal.SecurityIdentifier])
    $ownerSid = if ($null -ne $owner) { $owner.Value } else { '' }
    if ($TrustedOwnerSids -notcontains $ownerSid) {
        return "proprietario '$ownerSid'"
    }
    $null
}

function New-UdlProtectedDirectory {
    <#
    .SYNOPSIS
      Crea la cartella già protetta: proprietario e controllo completo come indicato, nessuna voce ereditata (come il 055).
      La conferma la chiede il chiamante.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'La conferma la chiede il chiamante (Save-UdlBackup dentro ShouldProcess).')]
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$OwnerSid,
        [Parameter(Mandatory)][string[]]$FullControlSids
    )
    $security = [System.Security.AccessControl.DirectorySecurity]::new()
    $security.SetOwner([System.Security.Principal.SecurityIdentifier]::new($OwnerSid))
    $security.SetAccessRuleProtection($true, $false)
    foreach ($sid in $FullControlSids) {
        $security.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
                [System.Security.Principal.SecurityIdentifier]::new($sid),
                [System.Security.AccessControl.FileSystemRights]::FullControl,
                [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit',
                [System.Security.AccessControl.PropagationFlags]::None,
                [System.Security.AccessControl.AccessControlType]::Allow))
    }
    $parent = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $parent -PathType Container)) {
        throw (Get-UdlMessage -Key 'BackupFolderUnsafe' -Arguments $Path, "cartella padre '$parent' assente")
    }
    [System.IO.FileSystemAclExtensions]::Create([System.IO.DirectoryInfo]::new($Path), $security)
}

function Save-UdlBackup {
    <#
    .SYNOPSIS
      Scrive backup.json (prima in un file temporaneo, poi sostituzione). Crea la cartella protetta se manca.
      Si chiama solo dentro un ShouldProcess già confermato, subito prima della modifica. Nessun segreto nel file.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$Backup,
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][hashtable]$Settings
    )
    $folder = Split-Path -Parent $Path
    $problem = Get-UdlDirectoryProblem -Path $folder -TrustedOwnerSids $Settings.BackupTrustedOwnerSids
    if ($null -ne $problem) {
        throw (Get-UdlMessage -Key 'BackupFolderUnsafe' -Arguments $folder, $problem)
    }
    if (-not (Test-Path -LiteralPath $folder -PathType Container)) {
        New-UdlProtectedDirectory -Path $folder -OwnerSid $Settings.BackupOwnerSid -FullControlSids $Settings.BackupFullControlSids
    }
    $Backup['UpdatedUtc'] = [DateTime]::UtcNow.ToString('o', [System.Globalization.CultureInfo]::InvariantCulture)
    $temporary = "$Path.tmp"
    Set-Content -LiteralPath $temporary -Value ($Backup | ConvertTo-Json -Depth 8) -Encoding utf8NoBOM
    Move-Item -LiteralPath $temporary -Destination $Path -Force
}

function Get-UdlBackupKey {
    <#
    .SYNOPSIS
      Chiave di una voce nel backup: Scope|Path|Name.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$Scope,
        [Parameter(Mandatory)][string]$Path,
        [AllowEmptyString()][string]$Name = ''
    )
    "$Scope|$Path|$Name"
}

function ConvertTo-UdlBackupData {
    <#
    .SYNOPSIS
      Valore serializzabile in JSON (binario in Base64).
    #>
    [CmdletBinding()]
    param([AllowNull()][object]$Value, [string]$Kind = '')
    if ($null -eq $Value) {
        return $null
    }
    if ($Kind -eq 'Binary') {
        return [Convert]::ToBase64String([byte[]]@($Value))
    }
    if ($Kind -eq 'MultiString') {
        return , [string[]]@($Value)
    }
    $Value
}

function ConvertFrom-UdlBackupData {
    <#
    .SYNOPSIS
      Valore dal backup nel tipo del registro (Base64 → byte[]).
    #>
    [CmdletBinding()]
    param([AllowNull()][object]$Value, [string]$Kind = '')
    if ($Kind -eq 'Binary') {
        return , [Convert]::FromBase64String([string]$Value)
    }
    ConvertTo-UdlRegistryData -Kind $Kind -Value $Value
}

function Add-UdlRegistryBackupEntry {
    <#
    .SYNOPSIS
      Registra nel backup il valore precedente (o "assente") la prima volta che una voce cambia. Vero se aggiunta.
      Per le voci sensibili salva solo se esisteva, mai il dato.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$Backup,
        [Parameter(Mandatory)][pscustomobject]$Entry,
        [Parameter(Mandatory)][pscustomobject]$Current
    )
    $key = Get-UdlBackupKey -Scope $Entry.Scope -Path $Entry.Path -Name $Entry.Name
    if ($Backup['Registry'].Contains($key)) {
        return $false
    }
    $Backup['Registry'][$key] = [ordered]@{
        Id        = $Entry.Id
        Scope     = $Entry.Scope
        Path      = $Entry.Path
        Name      = $Entry.Name
        Existed   = [bool]$Current.Exists
        Kind      = if ($Current.Exists) { [string]$Current.Kind } else { '' }
        Value     = if ($Current.Exists -and -not $Entry.Sensitive) { ConvertTo-UdlBackupData -Value $Current.Value -Kind ([string]$Current.Kind) } else { $null }
        Sensitive = [bool]$Entry.Sensitive
    }
    $true
}

# --- Passi idempotenti (ogni modifica passa dal $PSCmdlet dello script) ------------------------------------------------

function Set-UdlDesiredRegistryValue {
    <#
    .SYNOPSIS
      Porta una voce al valore desiderato solo se diverso: ShouldProcess, backup del valore precedente la prima
      volta (scritto prima della modifica), poi scrittura o eliminazione. Vero se ha scritto (NF-08, criterio 3).
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Usa ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet).')]
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][pscustomobject]$Entry,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Backup,
        [Parameter(Mandatory)][string]$BackupPath
    )
    $path = ConvertTo-UdlProviderPath -Scope $Entry.Scope -Path $Entry.Path -MountName $Settings.DefaultHiveMountName
    $current = Get-UdlRegistryValue -Path $path -Name $Entry.Name
    if (Test-UdlRegistryValueMatch -Current $current -Entry $Entry) {
        return $false
    }
    $action = if ($Entry.Ensure -eq 'Absent') {
        "Eliminazione del valore [$($Entry.Req -join ', ')]"
    }
    elseif ($Entry.Sensitive) {
        "Impostazione del valore ($($Entry.Type)) [$($Entry.Req -join ', ')]"
    }
    else {
        "Impostazione a '$(Format-UdlRegistryValue -Value $Entry.Value -Kind $Entry.Type)' ($($Entry.Type)) [$($Entry.Req -join ', ')]"
    }
    if (-not $Cmdlet.ShouldProcess("$path\$($Entry.Name)", $action)) {
        return $false
    }
    if (Add-UdlRegistryBackupEntry -Backup $Backup -Entry $Entry -Current $current) {
        Save-UdlBackup -Backup $Backup -Path $BackupPath -Settings $Settings
    }
    if ($Entry.Ensure -eq 'Absent') {
        Remove-UdlRegistryValue -Path $path -Name $Entry.Name
    }
    else {
        Set-UdlRegistryValue -Path $path -Name $Entry.Name -Kind $Entry.Type -Value $Entry.Value
    }
    $true
}

function Invoke-UdlRegistryEntrySet {
    <#
    .SYNOPSIS
      Applica un elenco di voci con Set-UdlDesiredRegistryValue. Restituisce il numero di valori scritti.
    #>
    [CmdletBinding()]
    [OutputType([int])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Entries,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Backup,
        [Parameter(Mandatory)][string]$BackupPath
    )
    $written = 0
    foreach ($entry in $Entries) {
        if (Set-UdlDesiredRegistryValue -Cmdlet $Cmdlet -Settings $Settings -Entry $entry -Backup $Backup -BackupPath $BackupPath) {
            $written++
        }
    }
    $written
}

function Get-UdlPolicyKeySddl {
    <#
    .SYNOPSIS
      SDDL atteso per le chiavi dei criteri dell'hive predefinito: proprietario Administrators, protetta, SYSTEM e
      Administrators controllo completo, Users, RESTRICTED e ALL APPLICATION PACKAGES sola lettura (SC-01).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][hashtable]$Settings)
    $security = [System.Security.AccessControl.RegistrySecurity]::new()
    $security.SetOwner([System.Security.Principal.SecurityIdentifier]::new($Settings.PolicyKeyOwnerSid))
    $security.SetAccessRuleProtection($true, $false)
    $inherit = [System.Security.AccessControl.InheritanceFlags]::ContainerInherit
    $none = [System.Security.AccessControl.PropagationFlags]::None
    $allow = [System.Security.AccessControl.AccessControlType]::Allow
    foreach ($sid in $Settings.PolicyKeyFullControlSids) {
        $security.AddAccessRule([System.Security.AccessControl.RegistryAccessRule]::new([System.Security.Principal.SecurityIdentifier]::new($sid),
                [System.Security.AccessControl.RegistryRights]::FullControl, $inherit, $none, $allow))
    }
    foreach ($sid in $Settings.PolicyKeyReaderSids) {
        $security.AddAccessRule([System.Security.AccessControl.RegistryAccessRule]::new([System.Security.Principal.SecurityIdentifier]::new($sid),
                [System.Security.AccessControl.RegistryRights]::ReadKey, $inherit, $none, $allow))
    }
    $security.GetSecurityDescriptorSddlForm([System.Security.AccessControl.AccessControlSections]'Owner, Access')
}

function Test-UdlPolicyKeySddl {
    <#
    .SYNOPSIS
      Vero se l'SDDL rende la chiave di sola lettura per chi non è SYSTEM o Administrators: DACL protetta, proprietario
      fidato, nessuna voce Allow con diritti di scrittura (valori, sottochiavi, link, Delete, WriteDac, WriteOwner,
      GenericWrite, GenericAll) per altri SID.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)][string]$Sddl,
        [Parameter(Mandatory)][hashtable]$Settings
    )
    $security = [System.Security.AccessControl.RegistrySecurity]::new()
    $security.SetSecurityDescriptorSddlForm($Sddl)
    if (-not $security.AreAccessRulesProtected) {
        return $false
    }
    $sidType = [System.Security.Principal.SecurityIdentifier]
    $owner = $security.GetOwner($sidType)
    if ($null -eq $owner -or $Settings.PolicyKeyFullControlSids -notcontains $owner.Value) {
        return $false
    }
    # KEY_SET_VALUE 0x2, KEY_CREATE_SUB_KEY 0x4, KEY_CREATE_LINK 0x20, DELETE 0x10000, WRITE_DAC 0x40000,
    # WRITE_OWNER 0x80000, GENERIC_ALL 0x10000000, GENERIC_WRITE 0x40000000.
    $writeMask = [long]0x2 -bor 0x4 -bor 0x20 -bor 0x10000 -bor 0x40000 -bor 0x80000 -bor 0x10000000 -bor 0x40000000
    foreach ($rule in $security.GetAccessRules($true, $true, $sidType)) {
        if ($rule.AccessControlType -ne [System.Security.AccessControl.AccessControlType]::Allow) {
            continue
        }
        if ($Settings.PolicyKeyFullControlSids -contains $rule.IdentityReference.Value) {
            continue
        }
        $mask = [long]([int]$rule.RegistryRights) -band 0xFFFFFFFFL
        if (($mask -band $writeMask) -ne 0) {
            return $false
        }
    }
    $true
}

function Invoke-UdlPolicyKeyAclStep {
    <#
    .SYNOPSIS
      Dopo la scrittura nell'hive predefinito: chiavi dei criteri in sola lettura per gli utenti, riallineate se no
      (SC-01). Backup dell'SDDL precedente. Restituisce il numero di chiavi modificate.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([int])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Backup,
        [Parameter(Mandatory)][string]$BackupPath
    )
    $changed = 0
    $desired = Get-UdlPolicyKeySddl -Settings $Settings
    foreach ($keyPath in $Settings.PolicyKeys) {
        $path = ConvertTo-UdlProviderPath -Scope 'DefaultUser' -Path $keyPath -MountName $Settings.DefaultHiveMountName
        $current = Get-UdlRegistryKeySddl -Path $path
        if ($null -eq $current) {
            Write-Verbose (Get-UdlMessage -Key 'PolicyKeyMissing' -Arguments $keyPath)
            continue
        }
        if (Test-UdlPolicyKeySddl -Sddl $current -Settings $Settings) {
            continue
        }
        if (-not $Cmdlet.ShouldProcess($path, 'ACL: proprietario Administrators, SYSTEM e Administrators controllo completo, Users sola lettura, ereditarietà disattivata [SC-01]')) {
            continue
        }
        $backupKey = Get-UdlBackupKey -Scope 'DefaultUser' -Path $keyPath
        if (-not $Backup['KeyAcl'].Contains($backupKey)) {
            $Backup['KeyAcl'][$backupKey] = [ordered]@{ Scope = 'DefaultUser'; Path = $keyPath; Sddl = $current }
            Save-UdlBackup -Backup $Backup -Path $BackupPath -Settings $Settings
        }
        Set-UdlRegistryKeySddl -Path $path -Sddl $desired
        $changed++
    }
    $changed
}

function Invoke-UdlDefaultUserStep {
    <#
    .SYNOPSIS
      Monta l'hive del profilo predefinito, applica shell e criteri per il cliente, controlla le ACL dei criteri e
      smonta sempre (finally), anche se una scrittura fallisce (Q121 = A, AG-06, AG-13).
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([int])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][object[]]$Entries,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Backup,
        [Parameter(Mandatory)][string]$BackupPath
    )
    $names = ($Entries | ForEach-Object { $_.Name }) -join ', '
    if (-not $Cmdlet.ShouldProcess("HKU\$($Settings.DefaultHiveMountName)", "Montaggio temporaneo dell'hive del profilo predefinito e controllo di $(@($Entries).Count) valori ($names) e delle ACL dei criteri")) {
        return 0
    }
    Mount-UdlDefaultUserHive -Settings $Settings
    try {
        $written = Invoke-UdlRegistryEntrySet -Cmdlet $Cmdlet -Settings $Settings -Entries $Entries -Backup $Backup -BackupPath $BackupPath
        $written += Invoke-UdlPolicyKeyAclStep -Cmdlet $Cmdlet -Settings $Settings -Backup $Backup -BackupPath $BackupPath
        $written
    }
    finally {
        Dismount-UdlDefaultUserHive -Settings $Settings
    }
}

function Invoke-UdlClientAccountStep {
    <#
    .SYNOPSIS
      Passo 1 (SC-01): gruppo dei clienti, utente standard con password casuale se manca (o nuova con -RotatePassword),
      PasswordNeverExpires e UserMayNotChangePassword, membro di Users e del gruppo dei clienti.
      Restituisce la password (SecureString) se generata in questa esecuzione, altrimenti $null.
    .DESCRIPTION
      Il controllo "non amministratore" lo fa lo script prima di qualunque modifica (Test-UdlClientUserIsAdministrator).
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Usa ShouldProcess del $PSCmdlet dello script chiamante.')]
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([securestring])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][string]$Name,
        [switch]$RotatePassword
    )
    $groupName = $Settings.ClientGroupName
    $group = Get-LocalGroup -Name $groupName -ErrorAction SilentlyContinue
    if ($null -eq $group -and $Cmdlet.ShouldProcess($groupName, 'Creazione del gruppo locale dei clienti [SC-01]')) {
        $group = New-LocalGroup -Name $groupName -Description $Settings.ClientGroupDescription
    }

    $clientPassword = $null
    $user = Get-UdlClientUser -Name $Name
    if ($null -eq $user) {
        if ($Cmdlet.ShouldProcess($Name, 'Creazione dell''utente standard del cliente con password casuale non mostrata, che non scade e non si può cambiare [SC-01]')) {
            $clientPassword = New-UdlClientPassword -Length $Settings.PasswordLength
            $user = New-LocalUser -Name $Name -Password $clientPassword -FullName $Settings.ClientUserFullName `
                -Description $Settings.ClientUserDescription -PasswordNeverExpires -UserMayNotChangePassword -AccountNeverExpires
        }
    }
    else {
        $expires = $user.PSObject.Properties['PasswordExpires']
        $mayChange = $user.PSObject.Properties['UserMayChangePassword']
        $needsFlags = ($null -ne $expires -and $null -ne $expires.Value) -or ($null -ne $mayChange -and [bool]$mayChange.Value)
        if ($needsFlags -and $Cmdlet.ShouldProcess($Name, 'Password che non scade e non si può cambiare [SC-01]')) {
            Set-LocalUser -Name $Name -PasswordNeverExpires $true -UserMayChangePassword $false
        }
        if ($RotatePassword -and $Cmdlet.ShouldProcess($Name, 'Nuova password casuale non mostrata (-RotateClientPassword) [SC-01]')) {
            $clientPassword = New-UdlClientPassword -Length $Settings.PasswordLength
            Set-LocalUser -Name $Name -Password $clientPassword
        }
    }

    if ($null -ne $user) {
        $sid = [string]$user.SID
        if (-not (Test-UdlLocalGroupMember -GroupSid 'S-1-5-32-545' -MemberName $Name -MemberSid $sid) -and
            $Cmdlet.ShouldProcess($Name, 'Aggiunta al gruppo Users (S-1-5-32-545) [SC-01]')) {
            Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $Name
        }
        if ($null -ne $group -and
            -not (Test-UdlLocalGroupMember -GroupName $groupName -MemberName $Name -MemberSid $sid) -and
            $Cmdlet.ShouldProcess($Name, "Aggiunta al gruppo $groupName [SC-01]")) {
            Add-LocalGroupMember -Name $groupName -Member $Name
        }
    }
    $clientPassword
}

function Invoke-UdlAutoLogonStep {
    <#
    .SYNOPSIS
      Passo 2 (Q120 = A, AG-05): password nel segreto LSA, poi AutoAdminLogon, ForceAutoLogon, DefaultUserName,
      DefaultDomainName; DefaultPassword in chiaro e AutoLogonCount eliminati.
    .DESCRIPTION
      Senza una password generata in questa esecuzione configura Winlogon solo se il segreto LSA c'è già e
      DefaultUserName è già il cliente (seconda esecuzione: nessuna scrittura); altrimenti avvisa e non fa nulla.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([int])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][string]$Name,
        [AllowNull()][securestring]$Password,
        [switch]$ExistingUser,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Backup,
        [Parameter(Mandatory)][string]$BackupPath
    )
    $winlogonPath = ConvertTo-UdlProviderPath -Scope 'Machine' -Path $Settings.Winlogon.Path -MountName $Settings.DefaultHiveMountName
    if ($null -ne $Password) {
        if (-not $Cmdlet.ShouldProcess("LSA $($Settings.Winlogon.LsaSecretName)", 'Memorizzazione della password del cliente nel segreto LSA (mai nel registro) [AG-05, SC-01]')) {
            # Senza segreto l'accesso automatico fallirebbe all'avvio: Winlogon resta com'è.
            return 0
        }
        Set-LsaDefaultPassword -Password $Password
    }
    else {
        $configuredUser = Get-UdlRegistryValue -Path $winlogonPath -Name 'DefaultUserName'
        $sameUser = $configuredUser.Exists -and [string]::Equals([string]$configuredUser.Value, $Name, [System.StringComparison]::OrdinalIgnoreCase)
        if (-not $sameUser -or (Test-LsaDefaultPassword) -ne 'Present') {
            $key = if ($ExistingUser) { 'ExistingUserNoPassword' } else { 'AutoLogonSkipped' }
            Write-Warning (Get-UdlMessage -Key $key -Arguments $Name)
            return 0
        }
    }
    $entries = @(Get-UdlWinlogonEntry -Settings $Settings -ClientUserName $Name -ComputerName $env:COMPUTERNAME)
    Invoke-UdlRegistryEntrySet -Cmdlet $Cmdlet -Settings $Settings -Entries $entries -Backup $Backup -BackupPath $BackupPath
}

function Invoke-UdlServiceStep {
    <#
    .SYNOPSIS
      Servizi del psd1 (WebClient): tipo d'avvio desiderato (backup del precedente) e arresto. Numero di modifiche.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([int])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Backup,
        [Parameter(Mandatory)][string]$BackupPath
    )
    $changed = 0
    foreach ($item in $Settings.Services) {
        $service = Get-Service -Name $item.Name -ErrorAction SilentlyContinue
        if ($null -eq $service) {
            Write-Verbose (Get-UdlMessage -Key 'ServiceMissing' -Arguments $item.Name)
            continue
        }
        if ([string]$service.StartType -ne $item.StartupType -and
            $Cmdlet.ShouldProcess($item.Name, "Tipo d'avvio $($item.StartupType) [$($item.Req -join ', ')]")) {
            if (-not $Backup['Services'].Contains($item.Name)) {
                $Backup['Services'][$item.Name] = [ordered]@{ StartType = [string]$service.StartType }
                Save-UdlBackup -Backup $Backup -Path $BackupPath -Settings $Settings
            }
            Set-Service -Name $item.Name -StartupType $item.StartupType
            $changed++
        }
        if ($item.Stop -and [string]$service.Status -ne 'Stopped' -and
            $Cmdlet.ShouldProcess($item.Name, "Arresto del servizio [$($item.Req -join ', ')]")) {
            Stop-Service -Name $item.Name -Force
            $changed++
        }
    }
    $changed
}

# --- Soglia di blocco degli account con secedit (piano 080, M-3; SC-02) ---------------------------------------------------

function Get-UdlAccountLockoutKey {
    <#
    .SYNOPSIS
      Chiavi della sezione [System Access] gestite dal lockdown, nell'ordine in cui le scrive secedit /export.
    #>
    [CmdletBinding()]
    [OutputType([string[]])]
    param()
    @('LockoutBadCount', 'ResetLockoutCount', 'LockoutDuration')
}

function Get-UdlAccountLockoutSetting {
    <#
    .SYNOPSIS
      Valori desiderati della soglia di blocco (AccountLockout del psd1), convalidati: interi negli intervalli di Windows
      e ResetLockoutCount <= LockoutDuration (salvo LockoutDuration = 0, blocco fino allo sblocco). Errore se non validi.
    #>
    [CmdletBinding()]
    [OutputType([System.Collections.Specialized.OrderedDictionary])]
    param([Parameter(Mandatory)][hashtable]$Settings)
    $source = if ($Settings.ContainsKey('AccountLockout')) { $Settings['AccountLockout'] } else { $null }
    if ($source -isnot [System.Collections.IDictionary]) {
        throw (Get-UdlMessage -Key 'AccountLockoutInvalid' -Arguments 'sezione assente')
    }
    # Intervalli ammessi da Windows (secpol.msc): soglia 0-999, durata 0-99999, azzeramento 1-99999 minuti.
    $limits = @{ LockoutBadCount = @(0, 999); ResetLockoutCount = @(1, 99999); LockoutDuration = @(0, 99999) }
    $values = [ordered]@{}
    foreach ($key in Get-UdlAccountLockoutKey) {
        if (-not $source.Contains($key) -or $source[$key] -isnot [int]) {
            throw (Get-UdlMessage -Key 'AccountLockoutInvalid' -Arguments "$key mancante o non intero")
        }
        $value = [int]$source[$key]
        if ($value -lt $limits[$key][0] -or $value -gt $limits[$key][1]) {
            throw (Get-UdlMessage -Key 'AccountLockoutInvalid' -Arguments "$key = $value fuori dall'intervallo $($limits[$key][0])-$($limits[$key][1])")
        }
        $values[$key] = $value
    }
    if ($values['LockoutDuration'] -ne 0 -and $values['ResetLockoutCount'] -gt $values['LockoutDuration']) {
        throw (Get-UdlMessage -Key 'AccountLockoutInvalid' -Arguments "ResetLockoutCount ($($values['ResetLockoutCount'])) maggiore di LockoutDuration ($($values['LockoutDuration']))")
    }
    $values
}

function Format-UdlAccountLockout {
    <#
    .SYNOPSIS
      Testo leggibile dei valori della soglia di blocco ('(assente)' per una chiave non presente).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][System.Collections.IDictionary]$Values)
    (@(Get-UdlAccountLockoutKey | ForEach-Object {
                $value = if ($Values.Contains($_) -and $null -ne $Values[$_]) { [string]$Values[$_] } else { '(assente)' }
                "$_ = $value"
            }) -join ', ')
}

function ConvertFrom-UdlSeceditInf {
    <#
    .SYNOPSIS
      Legge da un INF di secedit /export solo le tre chiavi della soglia di blocco nella sezione indicata. Una chiave
      assente vale $null (Windows può ometterle quando la soglia è 0).
    #>
    [CmdletBinding()]
    [OutputType([System.Collections.Specialized.OrderedDictionary])]
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][AllowEmptyString()][string[]]$Lines,
        [Parameter(Mandatory)][string]$Section
    )
    $keys = @(Get-UdlAccountLockoutKey)
    $values = [ordered]@{}
    foreach ($key in $keys) {
        $values[$key] = $null
    }
    $inSection = $false
    foreach ($line in $Lines) {
        $text = $line.Trim()
        if ($text -match '^\[(.+)\]$') {
            $inSection = [string]::Equals($Matches[1].Trim(), $Section, [System.StringComparison]::OrdinalIgnoreCase)
            continue
        }
        if ($inSection -and $text -match '^([A-Za-z]+)\s*=\s*(-?\d+)$') {
            $name = $Matches[1]
            $number = [int]$Matches[2]
            $key = @($keys | Where-Object { [string]::Equals($_, $name, [System.StringComparison]::OrdinalIgnoreCase) })
            if ($key.Count -eq 1) {
                $values[$key[0]] = $number
            }
        }
    }
    $values
}

function ConvertTo-UdlSeceditInf {
    <#
    .SYNOPSIS
      INF minimo per secedit /configure: [Unicode], la sezione con le sole chiavi non nulle, [Version].
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$Values,
        [Parameter(Mandatory)][string]$Section
    )
    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add('[Unicode]')
    $lines.Add('Unicode=yes')
    $lines.Add("[$Section]")
    foreach ($key in Get-UdlAccountLockoutKey) {
        if ($Values.Contains($key) -and $null -ne $Values[$key]) {
            $lines.Add("$key = $([int]$Values[$key])")
        }
    }
    $lines.Add('[Version]')
    $lines.Add('signature="$CHICAGO$"')
    $lines.Add('Revision=1')
    $lines -join "`r`n"
}

function Test-UdlAccountLockoutMatch {
    <#
    .SYNOPSIS
      Vero se i valori attuali coincidono con quelli attesi. Con una soglia attesa di 0 (blocco disattivato) conta solo la
      soglia: durata e azzeramento non si applicano e Windows può ometterli. Le chiavi attese nulle non si confrontano.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$Current,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Desired
    )
    $keys = @(Get-UdlAccountLockoutKey)
    if ($Desired.Contains('LockoutBadCount') -and $null -ne $Desired['LockoutBadCount'] -and [int]$Desired['LockoutBadCount'] -eq 0) {
        $keys = @('LockoutBadCount')
    }
    foreach ($key in $keys) {
        if (-not $Desired.Contains($key) -or $null -eq $Desired[$key]) {
            continue
        }
        if (-not $Current.Contains($key) -or $null -eq $Current[$key] -or [int]$Current[$key] -ne [int]$Desired[$key]) {
            return $false
        }
    }
    $true
}

function Invoke-UdlSeceditExe {
    <#
    .SYNOPSIS
      Esegue secedit.exe solo con '/export /cfg <file> /areas SECURITYPOLICY' o
      '/configure /db <file> /cfg <file> /areas SECURITYPOLICY /quiet' (percorsi assoluti) e si ferma se il codice di
      uscita non è 0. La conferma ShouldProcess la chiede il chiamante.
    .DESCRIPTION
      DA VERIFICARE SUL PC PILOTA: codici di uscita di secedit (0 = riuscito) e assenza di richieste interattive con /quiet.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][string[]]$Arguments)
    $isPath = { param($value) -not [string]::IsNullOrWhiteSpace($value) -and -not $value.StartsWith('/') -and [System.IO.Path]::IsPathFullyQualified($value) }
    $export = $Arguments.Count -eq 5 -and $Arguments[0] -eq '/export' -and $Arguments[1] -eq '/cfg' -and (& $isPath $Arguments[2]) -and
    $Arguments[3] -eq '/areas' -and $Arguments[4] -eq 'SECURITYPOLICY'
    $configure = $Arguments.Count -eq 8 -and $Arguments[0] -eq '/configure' -and $Arguments[1] -eq '/db' -and (& $isPath $Arguments[2]) -and
    $Arguments[3] -eq '/cfg' -and (& $isPath $Arguments[4]) -and $Arguments[5] -eq '/areas' -and $Arguments[6] -eq 'SECURITYPOLICY' -and $Arguments[7] -eq '/quiet'
    if (-not ($export -or $configure)) {
        throw (Get-UdlMessage -Key 'SeceditRejected' -Arguments ($Arguments -join ' '))
    }
    $output = & secedit.exe @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw (Get-UdlMessage -Key 'SeceditFailed' -Arguments $Arguments[0], $LASTEXITCODE, (($output | Out-String).Trim()))
    }
}

function New-UdlSeceditWorkFolder {
    <#
    .SYNOPSIS
      Cartella temporanea per i file di secedit dentro la cartella protetta del lockdown (creata con le regole del 055 se
      manca): <ProgramData>\Underdome\Lockdown\secedit-<casuale>. La conferma la chiede il chiamante.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'La conferma la chiede il chiamante con il $PSCmdlet dello script (parametro Cmdlet).')]
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][hashtable]$Settings)
    $folder = Split-Path -Parent (Get-UdlBackupPath -Settings $Settings)
    $problem = Get-UdlDirectoryProblem -Path $folder -TrustedOwnerSids $Settings.BackupTrustedOwnerSids
    if ($null -ne $problem) {
        throw (Get-UdlMessage -Key 'BackupFolderUnsafe' -Arguments $folder, $problem)
    }
    if (-not (Test-Path -LiteralPath $folder -PathType Container)) {
        New-UdlProtectedDirectory -Path $folder -OwnerSid $Settings.BackupOwnerSid -FullControlSids $Settings.BackupFullControlSids
    }
    $work = Join-Path -Path $folder -ChildPath "$($Settings.SeceditWorkFolderPrefix)$([guid]::NewGuid().ToString('N'))"
    $null = New-Item -ItemType Directory -Path $work
    $work
}

function Remove-UdlSeceditWorkFolder {
    <#
    .SYNOPSIS
      Cancella la cartella temporanea di secedit (anche i file del database creati da /configure). Solo una cartella
      secedit-* direttamente dentro la cartella del lockdown; se la cancellazione fallisce, avviso con il percorso.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Pulizia in finally della cartella temporanea creata dallo stesso passo, già confermato.')]
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][string]$Path
    )
    $folder = Split-Path -Parent (Get-UdlBackupPath -Settings $Settings)
    $parent = Split-Path -Parent $Path
    $leaf = Split-Path -Leaf $Path
    if (-not [string]::Equals($parent, $folder, [System.StringComparison]::OrdinalIgnoreCase) -or
        -not $leaf.StartsWith([string]$Settings.SeceditWorkFolderPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Cartella temporanea di secedit inattesa: '$Path'."
    }
    if (-not (Test-Path -LiteralPath $Path)) {
        return
    }
    try {
        Remove-Item -LiteralPath $Path -Recurse -Force
    }
    catch {
        Write-Warning "Cartella temporanea di secedit non cancellata ('$Path'): $($_.Exception.Message). Cancellala a mano."
    }
}

function Read-UdlAccountLockout {
    <#
    .SYNOPSIS
      Soglia di blocco attuale: secedit /export della sola area SECURITYPOLICY nella cartella temporanea, poi lettura
      delle tre chiavi di [System Access] (file Unicode scritto da secedit).
    #>
    [CmdletBinding()]
    [OutputType([System.Collections.Specialized.OrderedDictionary])]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][string]$WorkFolder
    )
    $file = Join-Path -Path $WorkFolder -ChildPath 'export.inf'
    Invoke-UdlSeceditExe -Arguments @('/export', '/cfg', $file, '/areas', 'SECURITYPOLICY')
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
        throw (Get-UdlMessage -Key 'SeceditExportMissing' -Arguments $file)
    }
    $lines = @(Get-Content -LiteralPath $file -Encoding Unicode)
    ConvertFrom-UdlSeceditInf -Lines $lines -Section $Settings.SeceditSection
}

function Write-UdlAccountLockout {
    <#
    .SYNOPSIS
      Scrive la soglia di blocco: INF minimo nella cartella temporanea, poi secedit /configure con un database temporaneo
      e la sola area SECURITYPOLICY. La conferma la chiede il chiamante.
    .DESCRIPTION
      DA VERIFICARE SUL PC PILOTA: secedit applica le tre chiavi insieme (ResetLockoutCount <= LockoutDuration anche
      quando i valori precedenti erano più piccoli di quelli nuovi).
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][string]$WorkFolder,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Values
    )
    $inf = Join-Path -Path $WorkFolder -ChildPath 'configure.inf'
    $database = Join-Path -Path $WorkFolder -ChildPath 'configure.sdb'
    Set-Content -LiteralPath $inf -Value (ConvertTo-UdlSeceditInf -Values $Values -Section $Settings.SeceditSection) -Encoding Unicode
    Invoke-UdlSeceditExe -Arguments @('/configure', '/db', $database, '/cfg', $inf, '/areas', 'SECURITYPOLICY', '/quiet')
}

function Invoke-UdlAccountLockoutStep {
    <#
    .SYNOPSIS
      Soglia di blocco degli account (piano 080, M-3; SC-02): lettura con secedit e scrittura solo se diversa, con il
      backup dei valori precedenti la prima volta (tipo di voce AccountLockout). File temporanei sempre cancellati.
      Restituisce 1 se ha scritto, altrimenti 0.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([int])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Backup,
        [Parameter(Mandatory)][string]$BackupPath
    )
    $desired = Get-UdlAccountLockoutSetting -Settings $Settings
    $target = 'Criterio di sicurezza locale: blocco degli account'
    $summary = Format-UdlAccountLockout -Values $desired
    $req = ($Settings.AccountLockoutReq -join ', ')
    if (-not $Cmdlet.ShouldProcess($target, "Lettura con secedit /export (file temporanei nella cartella del backup) e, se diversa, impostazione a $summary [$req]")) {
        return 0
    }
    $work = New-UdlSeceditWorkFolder -Settings $Settings
    try {
        $current = Read-UdlAccountLockout -Settings $Settings -WorkFolder $work
        if (Test-UdlAccountLockoutMatch -Current $current -Desired $desired) {
            return 0
        }
        if (-not $Cmdlet.ShouldProcess($target, "Impostazione con secedit /configure: $summary (prima: $(Format-UdlAccountLockout -Values $current)) [$req]")) {
            return 0
        }
        if (-not $Backup.Contains('AccountLockout') -or $null -eq $Backup['AccountLockout']) {
            $previous = [ordered]@{}
            foreach ($key in Get-UdlAccountLockoutKey) {
                $previous[$key] = $current[$key]
            }
            $Backup['AccountLockout'] = $previous
            Save-UdlBackup -Backup $Backup -Path $BackupPath -Settings $Settings
        }
        Write-UdlAccountLockout -Settings $Settings -WorkFolder $work -Values $desired
        1
    }
    finally {
        Remove-UdlSeceditWorkFolder -Settings $Settings -Path $work
    }
}

function Get-UdlAccountLockoutReportRow {
    <#
    .SYNOPSIS
      Tre righe OK/KO (una per chiave) della soglia di blocco, lette con secedit /export (sola lettura; la cartella
      temporanea si crea solo con la conferma del chiamante, altrimenti NON VERIFICATO). Un errore di secedit dà KO.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([pscustomobject[]])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings
    )
    $desired = Get-UdlAccountLockoutSetting -Settings $Settings
    $req = @($Settings.AccountLockoutReq)
    if (-not $Cmdlet.ShouldProcess('Criterio di sicurezza locale: blocco degli account', 'Lettura temporanea con secedit /export per la verifica')) {
        foreach ($key in Get-UdlAccountLockoutKey) {
            New-UdlReportRow -Item "Blocco degli account: $key" -Status 'NotChecked' -Req $req
        }
        return
    }
    $current = $null
    $failure = ''
    $work = $null
    try {
        $work = New-UdlSeceditWorkFolder -Settings $Settings
        $current = Read-UdlAccountLockout -Settings $Settings -WorkFolder $work
    }
    catch {
        $failure = $_.Exception.Message
    }
    finally {
        if ($null -ne $work) {
            Remove-UdlSeceditWorkFolder -Settings $Settings -Path $work
        }
    }
    $disabled = [int]$desired['LockoutBadCount'] -eq 0
    foreach ($key in Get-UdlAccountLockoutKey) {
        $item = "Blocco degli account: $key"
        if ($null -eq $current) {
            New-UdlReportRow -Item $item -Status 'Ko' -Req $req -Detail $failure
            continue
        }
        $actual = if ($null -ne $current[$key]) { [string]$current[$key] } else { '(assente)' }
        if ($disabled -and $key -ne 'LockoutBadCount') {
            New-UdlReportRow -Item $item -Status 'Info' -Req $req -Detail "$actual (soglia 0: non si applica)"
            continue
        }
        $ok = $null -ne $current[$key] -and [int]$current[$key] -eq [int]$desired[$key]
        $detail = if ($ok) { $actual } else { "$actual, atteso $($desired[$key])" }
        New-UdlReportRow -Item $item -Status $(if ($ok) { 'Ok' } else { 'Ko' }) -Req $req -Detail $detail
    }
}

function Restore-UdlAccountLockout {
    <#
    .SYNOPSIS
      Riporta la soglia di blocco ai valori del backup (Remove-UnderdomeLockdown.ps1): Restored se già uguali o riscritti,
      Skipped se rifiutato con -Confirm o -WhatIf. Con una soglia precedente di 0 si riscrive solo la soglia.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Usa ShouldProcess del $PSCmdlet dello script chiamante.')]
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Item
    )
    $target = [ordered]@{}
    foreach ($key in Get-UdlAccountLockoutKey) {
        $target[$key] = if ($Item.Contains($key) -and $null -ne $Item[$key]) { [int]$Item[$key] } else { $null }
    }
    if ($null -ne $target['LockoutBadCount'] -and $target['LockoutBadCount'] -eq 0) {
        $target['ResetLockoutCount'] = $null
        $target['LockoutDuration'] = $null
    }
    if (@($target.Values | Where-Object { $null -ne $_ }).Count -eq 0) {
        return 'Restored'
    }
    $name = 'Criterio di sicurezza locale: blocco degli account'
    $summary = Format-UdlAccountLockout -Values $target
    if (-not $Cmdlet.ShouldProcess($name, "Lettura con secedit /export e, se diversa, ripristino dei valori precedenti ($summary)")) {
        return 'Skipped'
    }
    $work = New-UdlSeceditWorkFolder -Settings $Settings
    try {
        $current = Read-UdlAccountLockout -Settings $Settings -WorkFolder $work
        if (Test-UdlAccountLockoutMatch -Current $current -Desired $target) {
            return 'Restored'
        }
        if (-not $Cmdlet.ShouldProcess($name, "Ripristino con secedit /configure: $summary")) {
            return 'Skipped'
        }
        Write-UdlAccountLockout -Settings $Settings -WorkFolder $work -Values $target
        'Restored'
    }
    finally {
        Remove-UdlSeceditWorkFolder -Settings $Settings -Path $work
    }
}

# --- Browser (SC-12, Q124 = A) ----------------------------------------------------------------------------------------

function Get-UdlUninstallDisplayName {
    <#
    .SYNOPSIS
      DisplayName dei programmi installati per la macchina (chiavi Uninstall a 64 e 32 bit).
    #>
    [CmdletBinding()]
    [OutputType([string[]])]
    param()
    foreach ($root in @(
            'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'
            'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall'
        )) {
        foreach ($key in @(Get-ChildItem -LiteralPath $root -ErrorAction SilentlyContinue)) {
            try {
                $name = $key.GetValue('DisplayName')
                if (-not [string]::IsNullOrWhiteSpace([string]$name)) {
                    [string]$name
                }
            }
            finally {
                $key.Dispose()
            }
        }
    }
}

function Test-UdlAppPath {
    <#
    .SYNOPSIS
      Vero se l'eseguibile è registrato in App Paths (64 o 32 bit).
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param([Parameter(Mandatory)][string]$Executable)
    foreach ($root in @(
            'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths'
            'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths'
        )) {
        if (Test-Path -LiteralPath "$root\$Executable") {
            return $true
        }
    }
    $false
}

function Get-UdlProgramFilesFolder {
    <#
    .SYNOPSIS
      Program Files e Program Files (x86), letti dal sistema.
    #>
    [CmdletBinding()]
    [OutputType([string[]])]
    param()
    foreach ($folder in @('ProgramFiles', 'ProgramFilesX86')) {
        $value = [Environment]::GetFolderPath([Environment+SpecialFolder]::$folder)
        if (-not [string]::IsNullOrWhiteSpace($value)) {
            $value
        }
    }
}

function Get-UdlBrowserFinding {
    <#
    .SYNOPSIS
      Browser installati per la macchina secondo l'elenco del psd1: nome, indizi (App Paths, Uninstall, file) e se
      sono ammessi quando bloccati da AppLocker (Edge, piano 073). Sola lettura, nessuna disinstallazione.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject[]])]
    param([Parameter(Mandatory)][hashtable]$Settings)
    $installed = @(Get-UdlUninstallDisplayName)
    $folders = @(Get-UdlProgramFilesFolder)
    foreach ($browser in $Settings.Browsers) {
        $evidence = [System.Collections.Generic.List[string]]::new()
        foreach ($exe in @($browser.Executables)) {
            if (Test-UdlAppPath -Executable $exe) {
                $evidence.Add("App Paths\$exe")
            }
        }
        foreach ($pattern in @($browser.UninstallPatterns)) {
            foreach ($name in $installed) {
                if ($name -like $pattern -and -not $evidence.Contains("Uninstall: $name")) {
                    $evidence.Add("Uninstall: $name")
                }
            }
        }
        foreach ($relative in @($browser.KnownPaths)) {
            foreach ($folder in $folders) {
                $file = Join-Path -Path $folder -ChildPath $relative
                if (Test-Path -LiteralPath $file -PathType Leaf) {
                    $evidence.Add($file)
                }
            }
        }
        if ($evidence.Count -gt 0) {
            [pscustomobject]@{
                Name                   = [string]$browser.Name
                Evidence               = $evidence.ToArray()
                AppLockerBlockAccepted = [bool]$browser.AppLockerBlockAccepted
            }
        }
    }
}

function Write-UdlBrowserWarning {
    <#
    .SYNOPSIS
      Un avviso per ogni browser trovato (SC-12, Q124 = A). Restituisce i risultati.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject[]])]
    param([Parameter(Mandatory)][hashtable]$Settings)
    $findings = @(Get-UdlBrowserFinding -Settings $Settings)
    foreach ($finding in $findings) {
        $key = if ($finding.AppLockerBlockAccepted) { 'BrowserFoundAppLocker' } else { 'BrowserFound' }
        Write-Warning (Get-UdlMessage -Key $key -Arguments $finding.Name, ($finding.Evidence -join '; '))
    }
    $findings
}

function Write-UdlScancodeMapWarning {
    <#
    .SYNOPSIS
      Avviso se esiste già una Scancode Map diversa da quella del lockdown (verrà sostituita; il backup la conserva).
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][hashtable]$Settings)
    $entry = @(Get-UdlMachineEntry -Settings $Settings | Where-Object { $_.Id -eq $Settings.ScancodeMap.Id })[0]
    $current = Get-UdlRegistryValue -Path (ConvertTo-UdlProviderPath -Scope 'Machine' -Path $entry.Path -MountName $Settings.DefaultHiveMountName) -Name $entry.Name
    if ($current.Exists -and -not (Test-UdlRegistryValueMatch -Current $current -Entry $entry)) {
        Write-Warning (Get-UdlMessage -Key 'ScancodeMapReplaced')
    }
}

function Write-UdlExistingProfileWarning {
    <#
    .SYNOPSIS
      Avviso se il profilo dell'utente cliente esiste (testo indicato da MessageKey, con il percorso). Vero se esiste.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$MessageKey
    )
    $user = Get-UdlClientUser -Name $Name
    if ($null -eq $user) {
        return $false
    }
    $userProfile = Get-UdlUserProfile -Sid ([string]$user.SID)
    if ($null -eq $userProfile) {
        return $false
    }
    Write-Warning (Get-UdlMessage -Key $MessageKey -Arguments ([string]$userProfile.LocalPath))
    $true
}

# --- Ripristino (Remove-UnderdomeLockdown.ps1) -----------------------------------------------------------------------

function New-UdlRestoreOutcome {
    <#
    .SYNOPSIS
      Esito del ripristino di una voce (piano 080, M-4): Key (chiave della voce, mai il valore), Outcome (Restored |
      Skipped | Failed).
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Crea solo un oggetto in memoria.')]
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)][string]$Key,
        [Parameter(Mandatory)][ValidateSet('Restored', 'Skipped', 'Failed')][string]$Outcome
    )
    [pscustomobject]@{ Key = $Key; Outcome = $Outcome }
}

function Restore-UdlRegistryBackupEntry {
    <#
    .SYNOPSIS
      Riporta una voce al valore salvato nel backup, o la elimina se prima non c'era. Restituisce Restored (già al valore
      salvato o riscritta) o Skipped (rifiutata con -Confirm o -WhatIf); un errore di scrittura si propaga al chiamante.
      Le voci sensibili esistenti non si possono ripristinare (il dato non è nel backup): avviso ed esito Restored, così
      non bloccano l'archiviazione del backup.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Usa ShouldProcess del $PSCmdlet dello script chiamante.')]
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Item
    )
    $path = ConvertTo-UdlProviderPath -Scope $Item['Scope'] -Path $Item['Path'] -MountName $Settings.DefaultHiveMountName
    $name = [string]$Item['Name']
    if ([bool]$Item['Existed'] -and [bool]$Item['Sensitive']) {
        Write-Warning (Get-UdlMessage -Key 'SensitiveNotRestored' -Arguments $name)
        return 'Restored'
    }
    $current = Get-UdlRegistryValue -Path $path -Name $name
    if ([bool]$Item['Existed']) {
        $kind = [string]$Item['Kind']
        $value = ConvertFrom-UdlBackupData -Value $Item['Value'] -Kind $kind
        $target = [pscustomobject]@{ Ensure = 'Present'; Type = $kind; Value = $value }
        if (Test-UdlRegistryValueMatch -Current $current -Entry $target) {
            return 'Restored'
        }
        if (-not $Cmdlet.ShouldProcess("$path\$name", "Ripristino del valore precedente '$(Format-UdlRegistryValue -Value $value -Kind $kind)' ($kind)")) {
            return 'Skipped'
        }
        Set-UdlRegistryValue -Path $path -Name $name -Kind $kind -Value $value
        return 'Restored'
    }
    if (-not $current.Exists) {
        return 'Restored'
    }
    if (-not $Cmdlet.ShouldProcess("$path\$name", 'Eliminazione del valore creato dal lockdown')) {
        return 'Skipped'
    }
    Remove-UdlRegistryValue -Path $path -Name $name
    'Restored'
}

function Restore-UdlKeyAclBackupEntry {
    <#
    .SYNOPSIS
      Riapplica l'SDDL salvato di una chiave dei criteri, se la chiave esiste e l'ACL è diversa. Restored o Skipped; un
      errore si propaga al chiamante.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Usa ShouldProcess del $PSCmdlet dello script chiamante.')]
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Item
    )
    $path = ConvertTo-UdlProviderPath -Scope $Item['Scope'] -Path $Item['Path'] -MountName $Settings.DefaultHiveMountName
    $current = Get-UdlRegistryKeySddl -Path $path
    if ($null -eq $current -or $current -eq [string]$Item['Sddl']) {
        return 'Restored'
    }
    if (-not $Cmdlet.ShouldProcess($path, 'Ripristino dell''ACL precedente')) {
        return 'Skipped'
    }
    Set-UdlRegistryKeySddl -Path $path -Sddl ([string]$Item['Sddl'])
    'Restored'
}

function Restore-UdlServiceBackupEntry {
    <#
    .SYNOPSIS
      Riporta un servizio al tipo d'avvio salvato. Restored (già uguale, riscritto o servizio non più presente) o
      Skipped; un errore si propaga al chiamante.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Usa ShouldProcess del $PSCmdlet dello script chiamante.')]
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Item
    )
    $previous = [string]$Item['StartType']
    $service = Get-Service -Name $Name -ErrorAction SilentlyContinue
    if ($null -eq $service -or [string]$service.StartType -eq $previous) {
        return 'Restored'
    }
    if (-not $Cmdlet.ShouldProcess($Name, "Tipo d'avvio precedente $previous")) {
        return 'Skipped'
    }
    Set-Service -Name $Name -StartupType $previous
    'Restored'
}

function Invoke-UdlRestoreItem {
    <#
    .SYNOPSIS
      Ripristina una voce del backup (Registry, KeyAcl, Service, AccountLockout) e ne restituisce l'esito; un errore
      diventa Failed con un avviso che riporta la chiave e il messaggio (mai il valore salvato).
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][ValidateSet('Registry', 'KeyAcl', 'Service', 'AccountLockout')][string]$Kind,
        [Parameter(Mandatory)][string]$Key,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Item
    )
    try {
        $outcome = switch ($Kind) {
            'Registry' { Restore-UdlRegistryBackupEntry -Cmdlet $Cmdlet -Settings $Settings -Item $Item }
            'KeyAcl' { Restore-UdlKeyAclBackupEntry -Cmdlet $Cmdlet -Settings $Settings -Item $Item }
            'Service' { Restore-UdlServiceBackupEntry -Cmdlet $Cmdlet -Name $Key -Item $Item }
            'AccountLockout' { Restore-UdlAccountLockout -Cmdlet $Cmdlet -Settings $Settings -Item $Item }
        }
        New-UdlRestoreOutcome -Key "${Kind}:$Key" -Outcome ([string]$outcome)
    }
    catch {
        Write-Warning (Get-UdlMessage -Key 'RestoreEntryFailed' -Arguments "${Kind}:$Key", $_.Exception.Message)
        New-UdlRestoreOutcome -Key "${Kind}:$Key" -Outcome 'Failed'
    }
}

function Invoke-UdlRestore {
    <#
    .SYNOPSIS
      Ripristina dal backup tutte le voci di registro (HKLM e hive predefinito, smontato in finally), le ACL delle
      chiavi dei criteri, i tipi d'avvio dei servizi e la soglia di blocco degli account (NF-08). AutoAdminLogon non si
      ripristina: lo imposta a 0 lo script.
    .DESCRIPTION
      Piano 080, M-4: restituisce l'esito di ogni voce (New-UdlRestoreOutcome): Restored, Skipped (rifiutata con
      -Confirm o -WhatIf) o Failed (errore, con avviso). Un errore su una voce non ferma le altre. Se l'hive non si monta,
      tutte le voci dell'hive sono Failed; se non si smonta, c'è un esito Failed in più con la chiave dell'hive.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([pscustomobject[]])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Backup
    )
    $outcomes = [System.Collections.Generic.List[object]]::new()
    $autoAdminKey = Get-UdlBackupKey -Scope 'Machine' -Path $Settings.Winlogon.Path -Name 'AutoAdminLogon'
    $machine = @($Backup['Registry'].Keys | Sort-Object | Where-Object { $Backup['Registry'][$_]['Scope'] -eq 'Machine' -and $_ -ne $autoAdminKey })
    foreach ($key in $machine) {
        $outcomes.Add((Invoke-UdlRestoreItem -Cmdlet $Cmdlet -Settings $Settings -Kind 'Registry' -Key $key -Item $Backup['Registry'][$key]))
    }

    $defaultUser = @($Backup['Registry'].Keys | Sort-Object | Where-Object { $Backup['Registry'][$_]['Scope'] -eq 'DefaultUser' })
    $acl = @($Backup['KeyAcl'].Keys | Sort-Object)
    if (($defaultUser.Count + $acl.Count) -gt 0) {
        $hiveKeys = @($defaultUser | ForEach-Object { "Registry:$_" }) + @($acl | ForEach-Object { "KeyAcl:$_" })
        if ($Cmdlet.ShouldProcess("HKU\$($Settings.DefaultHiveMountName)", "Montaggio temporaneo dell'hive del profilo predefinito e ripristino di $($defaultUser.Count) valori e $($acl.Count) ACL")) {
            $mounted = $false
            try {
                Mount-UdlDefaultUserHive -Settings $Settings
                $mounted = $true
            }
            catch {
                Write-Warning (Get-UdlMessage -Key 'RestoreEntryFailed' -Arguments "HKU\$($Settings.DefaultHiveMountName)", $_.Exception.Message)
                foreach ($hiveKey in $hiveKeys) {
                    $outcomes.Add((New-UdlRestoreOutcome -Key $hiveKey -Outcome 'Failed'))
                }
            }
            if ($mounted) {
                try {
                    foreach ($key in $defaultUser) {
                        $outcomes.Add((Invoke-UdlRestoreItem -Cmdlet $Cmdlet -Settings $Settings -Kind 'Registry' -Key $key -Item $Backup['Registry'][$key]))
                    }
                    foreach ($key in $acl) {
                        $outcomes.Add((Invoke-UdlRestoreItem -Cmdlet $Cmdlet -Settings $Settings -Kind 'KeyAcl' -Key $key -Item $Backup['KeyAcl'][$key]))
                    }
                }
                finally {
                    try {
                        Dismount-UdlDefaultUserHive -Settings $Settings
                    }
                    catch {
                        Write-Warning $_.Exception.Message
                        $outcomes.Add((New-UdlRestoreOutcome -Key "HKU\$($Settings.DefaultHiveMountName)" -Outcome 'Failed'))
                    }
                }
            }
        }
        else {
            foreach ($hiveKey in $hiveKeys) {
                $outcomes.Add((New-UdlRestoreOutcome -Key $hiveKey -Outcome 'Skipped'))
            }
        }
    }

    foreach ($name in @($Backup['Services'].Keys | Sort-Object)) {
        $outcomes.Add((Invoke-UdlRestoreItem -Cmdlet $Cmdlet -Settings $Settings -Kind 'Service' -Key $name -Item $Backup['Services'][$name]))
    }

    if ($Backup.Contains('AccountLockout') -and $Backup['AccountLockout'] -is [System.Collections.IDictionary]) {
        $outcomes.Add((Invoke-UdlRestoreItem -Cmdlet $Cmdlet -Settings $Settings -Kind 'AccountLockout' -Key 'System Access' -Item $Backup['AccountLockout']))
    }
    $outcomes.ToArray()
}

function Invoke-UdlAutoLogonRemoval {
    <#
    .SYNOPSIS
      AutoAdminLogon = 0 e segreto LSA DefaultPassword cancellato (piano 072, par. 5.6). Restituisce l'esito dei due passi
      (piano 080, M-4): Restored, Skipped o Failed (errore, con avviso).
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([pscustomobject[]])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings
    )
    $path = ConvertTo-UdlProviderPath -Scope 'Machine' -Path $Settings.Winlogon.Path -MountName $Settings.DefaultHiveMountName
    $autoAdminKey = 'Winlogon:AutoAdminLogon'
    try {
        $disabled = [pscustomobject]@{ Ensure = 'Present'; Type = 'String'; Value = [string]$Settings.Winlogon.DisabledAutoAdminLogon }
        $current = Get-UdlRegistryValue -Path $path -Name 'AutoAdminLogon'
        if (Test-UdlRegistryValueMatch -Current $current -Entry $disabled) {
            New-UdlRestoreOutcome -Key $autoAdminKey -Outcome 'Restored'
        }
        elseif ($Cmdlet.ShouldProcess("$path\AutoAdminLogon", "Impostazione a '$($disabled.Value)' (accesso automatico disattivato)")) {
            Set-UdlRegistryValue -Path $path -Name 'AutoAdminLogon' -Kind 'String' -Value $disabled.Value
            New-UdlRestoreOutcome -Key $autoAdminKey -Outcome 'Restored'
        }
        else {
            New-UdlRestoreOutcome -Key $autoAdminKey -Outcome 'Skipped'
        }
    }
    catch {
        Write-Warning (Get-UdlMessage -Key 'RestoreEntryFailed' -Arguments $autoAdminKey, $_.Exception.Message)
        New-UdlRestoreOutcome -Key $autoAdminKey -Outcome 'Failed'
    }

    $lsaKey = "LSA:$($Settings.Winlogon.LsaSecretName)"
    try {
        if ((Test-LsaDefaultPassword) -eq 'Absent') {
            New-UdlRestoreOutcome -Key $lsaKey -Outcome 'Restored'
        }
        elseif ($Cmdlet.ShouldProcess("LSA $($Settings.Winlogon.LsaSecretName)", 'Cancellazione del segreto con la password del cliente')) {
            Clear-LsaDefaultPassword
            New-UdlRestoreOutcome -Key $lsaKey -Outcome 'Restored'
        }
        else {
            New-UdlRestoreOutcome -Key $lsaKey -Outcome 'Skipped'
        }
    }
    catch {
        Write-Warning (Get-UdlMessage -Key 'RestoreEntryFailed' -Arguments $lsaKey, $_.Exception.Message)
        New-UdlRestoreOutcome -Key $lsaKey -Outcome 'Failed'
    }
}

function Invoke-UdlClientUserRemoval {
    <#
    .SYNOPSIS
      Elimina profilo (Win32_UserProfile) e utente del cliente (-RemoveClientUser). Con il profilo in uso non elimina
      nulla e chiede di ripetere dopo il riavvio. Il gruppo dei clienti resta.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][string]$Name
    )
    $user = Get-UdlClientUser -Name $Name
    if ($null -eq $user) {
        Write-Verbose (Get-UdlMessage -Key 'UserNotFound' -Arguments $Name)
        return
    }
    $userProfile = Get-UdlUserProfile -Sid ([string]$user.SID)
    if ($null -ne $userProfile) {
        $loaded = $userProfile.PSObject.Properties['Loaded']
        if ($null -ne $loaded -and [bool]$loaded.Value) {
            Write-Warning (Get-UdlMessage -Key 'ProfileLoaded')
            return
        }
        if ($Cmdlet.ShouldProcess([string]$userProfile.LocalPath, 'Eliminazione del profilo del cliente')) {
            Remove-CimInstance -InputObject $userProfile
        }
    }
    if ($Cmdlet.ShouldProcess($Name, 'Eliminazione dell''utente del cliente')) {
        Remove-LocalUser -Name $Name
    }
}

function Invoke-UdlBackupArchive {
    <#
    .SYNOPSIS
      Rinomina backup.json in backup-<data UTC>.json. Lo script la chiama solo se tutte le voci sono state ripristinate
      (piano 080, M-4).
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][string]$Path
    )
    $stamp = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ', [System.Globalization.CultureInfo]::InvariantCulture)
    $target = Join-Path -Path (Split-Path -Parent $Path) -ChildPath "backup-$stamp.json"
    if ($Cmdlet.ShouldProcess($Path, "Archiviazione del backup in '$target'")) {
        Move-Item -LiteralPath $Path -Destination $target
        Write-Information (Get-UdlMessage -Key 'BackupArchived' -Arguments $target) -InformationAction Continue
    }
}

# --- Verifica (Test-UnderdomeLockdown.ps1) ---------------------------------------------------------------------------

function New-UdlReportRow {
    <#
    .SYNOPSIS
      Riga della tabella di verifica: Voce, Esito, Req, Dettaglio.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Crea solo un oggetto in memoria.')]
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)][string]$Item,
        [Parameter(Mandatory)][ValidateSet('Ok', 'Ko', 'Warning', 'Info', 'NotChecked', 'Absent')][string]$Status,
        [AllowEmptyCollection()][string[]]$Req = @(),
        [AllowEmptyString()][string]$Detail = ''
    )
    [pscustomobject]@{
        Voce      = $Item
        Esito     = Get-UdlStatus -Name $Status
        Req       = ($Req -join ', ')
        Dettaglio = $Detail
    }
}

function Get-UdlRegistryReportRow {
    <#
    .SYNOPSIS
      Righe OK/KO per un elenco di voci di registro (valori sensibili mai mostrati).
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject[]])]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][object[]]$Entries
    )
    foreach ($entry in $Entries) {
        $path = ConvertTo-UdlProviderPath -Scope $entry.Scope -Path $entry.Path -MountName $Settings.DefaultHiveMountName
        $current = Get-UdlRegistryValue -Path $path -Name $entry.Name
        $ok = Test-UdlRegistryValueMatch -Current $current -Entry $entry
        $detail = if ($entry.Ensure -eq 'Absent') {
            if ($ok) { 'assente' } elseif ($entry.Sensitive) { 'presente (deve essere assente)' } else { "presente: '$(Format-UdlRegistryValue -Value $current.Value -Kind $current.Kind)' (deve essere assente)" }
        }
        else {
            $actual = if ($current.Exists) { "'$(Format-UdlRegistryValue -Value $current.Value -Kind $current.Kind)' ($($current.Kind))" } else { '(assente)' }
            if ($ok) { $actual } else { "$actual, atteso '$(Format-UdlRegistryValue -Value $entry.Value -Kind $entry.Type)' ($($entry.Type))" }
        }
        New-UdlReportRow -Item "$($entry.Scope): $($entry.Path)\$($entry.Name)" -Status $(if ($ok) { 'Ok' } else { 'Ko' }) -Req $entry.Req -Detail $detail
    }
}

function Get-UdlLockdownReport {
    <#
    .SYNOPSIS
      Tabella di verifica del lockdown (sola lettura; l'hive predefinito si monta solo con la conferma del chiamante):
      voci di registro, ACL dei criteri, utente, accesso automatico (solo presenza del segreto), segnaposto,
      servizi, browser, profilo esistente, edizione di Windows.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([pscustomobject[]])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][string]$ClientUserName,
        [Parameter(Mandatory)][string]$InstallRoot
    )
    $sessionHost = Join-Path -Path $InstallRoot -ChildPath $Settings.SessionHostRelativePath

    # Utente (SC-01, D-04)
    $user = Get-UdlClientUser -Name $ClientUserName
    if ($null -eq $user) {
        New-UdlReportRow -Item "Utente $ClientUserName" -Status 'Ko' -Req 'SC-01' -Detail (Get-UdlMessage -Key 'UserNotFound' -Arguments $ClientUserName)
    }
    else {
        $sid = [string]$user.SID
        New-UdlReportRow -Item "Utente $ClientUserName" -Status 'Ok' -Req 'SC-01' -Detail $sid
        $isAdmin = Test-UdlClientUserIsAdministrator -Name $ClientUserName -Sid $sid
        New-UdlReportRow -Item 'Utente non amministratore' -Status $(if ($isAdmin) { 'Ko' } else { 'Ok' }) -Req 'SC-01', 'D-04' -Detail $(if ($isAdmin) { 'membro di Administrators' } else { '' })
        $inUsers = Test-UdlLocalGroupMember -GroupSid 'S-1-5-32-545' -MemberName $ClientUserName -MemberSid $sid
        New-UdlReportRow -Item 'Utente in Users' -Status $(if ($inUsers) { 'Ok' } else { 'Ko' }) -Req 'SC-01'
        $group = Get-LocalGroup -Name $Settings.ClientGroupName -ErrorAction SilentlyContinue
        $inGroup = $null -ne $group -and (Test-UdlLocalGroupMember -GroupName $Settings.ClientGroupName -MemberName $ClientUserName -MemberSid $sid)
        New-UdlReportRow -Item "Utente in $($Settings.ClientGroupName)" -Status $(if ($inGroup) { 'Ok' } else { 'Ko' }) -Req 'SC-01'
        $userProfile = Get-UdlUserProfile -Sid $sid
        if ($null -ne $userProfile) {
            New-UdlReportRow -Item 'Profilo del cliente' -Status 'Info' -Req 'SC-06' -Detail (Get-UdlMessage -Key 'ExistingProfile' -Arguments ([string]$userProfile.LocalPath))
        }
    }

    # Gruppo dei manutentori (piano 079, I-5; SC-02, SC-01)
    Get-UdlMaintainerReportRow -Settings $Settings -ClientUser $user

    # Accesso automatico (AG-05): solo presenza del segreto, mai il valore.
    $lsa = Test-LsaDefaultPassword
    $lsaStatus = switch ($lsa) { 'Present' { 'Ok' } 'Absent' { 'Ko' } default { 'Warning' } }
    New-UdlReportRow -Item "Segreto LSA $($Settings.Winlogon.LsaSecretName)" -Status $lsaStatus -Req 'AG-05', 'SC-01' -Detail $lsa
    $winlogon = @(Get-UdlWinlogonEntry -Settings $Settings -ClientUserName $ClientUserName -ComputerName $env:COMPUTERNAME)
    Get-UdlRegistryReportRow -Settings $Settings -Entries $winlogon

    # Voci di macchina e Scancode Map (AG-13, SC-12, AG-05, SC-02, SC-04)
    Get-UdlRegistryReportRow -Settings $Settings -Entries @(Get-UdlMachineEntry -Settings $Settings)

    # Soglia di blocco degli account (piano 080, M-3; SC-02)
    Get-UdlAccountLockoutReportRow -Cmdlet $Cmdlet -Settings $Settings

    # Segnaposto (AG-06)
    $hostExists = Test-Path -LiteralPath $sessionHost -PathType Leaf
    New-UdlReportRow -Item 'Segnaposto della shell' -Status $(if ($hostExists) { 'Ok' } else { 'Ko' }) -Req 'AG-06' -Detail $sessionHost

    # Hive del profilo predefinito (AG-06, AG-13, SC-01)
    $defaultEntries = @(Get-UdlDefaultUserEntry -Settings $Settings -SessionHostPath $sessionHost)
    if ($Cmdlet.ShouldProcess("HKU\$($Settings.DefaultHiveMountName)", 'Montaggio temporaneo in sola lettura dell''hive del profilo predefinito per la verifica')) {
        Mount-UdlDefaultUserHive -Settings $Settings
        try {
            Get-UdlRegistryReportRow -Settings $Settings -Entries $defaultEntries
            foreach ($keyPath in $Settings.PolicyKeys) {
                $path = ConvertTo-UdlProviderPath -Scope 'DefaultUser' -Path $keyPath -MountName $Settings.DefaultHiveMountName
                $sddl = Get-UdlRegistryKeySddl -Path $path
                if ($null -eq $sddl) {
                    New-UdlReportRow -Item "ACL DefaultUser: $keyPath" -Status 'Info' -Req 'SC-01' -Detail (Get-UdlMessage -Key 'PolicyKeyMissing' -Arguments $keyPath)
                }
                else {
                    $aclOk = Test-UdlPolicyKeySddl -Sddl $sddl -Settings $Settings
                    New-UdlReportRow -Item "ACL DefaultUser: $keyPath" -Status $(if ($aclOk) { 'Ok' } else { 'Ko' }) -Req 'SC-01' -Detail $sddl
                }
            }
        }
        finally {
            Dismount-UdlDefaultUserHive -Settings $Settings
        }
    }
    else {
        foreach ($entry in $defaultEntries) {
            New-UdlReportRow -Item "$($entry.Scope): $($entry.Path)\$($entry.Name)" -Status 'NotChecked' -Req $entry.Req
        }
    }

    # Servizi (SC-12)
    foreach ($item in $Settings.Services) {
        $service = Get-Service -Name $item.Name -ErrorAction SilentlyContinue
        if ($null -eq $service) {
            New-UdlReportRow -Item "Servizio $($item.Name)" -Status 'Ok' -Req $item.Req -Detail 'non presente'
            continue
        }
        $ok = [string]$service.StartType -eq $item.StartupType -and (-not $item.Stop -or [string]$service.Status -eq 'Stopped')
        New-UdlReportRow -Item "Servizio $($item.Name)" -Status $(if ($ok) { 'Ok' } else { 'Ko' }) -Req $item.Req -Detail "$($service.StartType), $($service.Status)"
    }

    # Browser (SC-12, Q124 = A)
    $findings = @(Get-UdlBrowserFinding -Settings $Settings)
    if ($findings.Count -eq 0) {
        New-UdlReportRow -Item 'Browser' -Status 'Ok' -Req 'SC-12' -Detail 'nessuno trovato'
    }
    foreach ($finding in $findings) {
        $status = if ($finding.AppLockerBlockAccepted) { 'Warning' } else { 'Ko' }
        $key = if ($finding.AppLockerBlockAccepted) { 'BrowserFoundAppLocker' } else { 'BrowserFound' }
        New-UdlReportRow -Item "Browser $($finding.Name)" -Status $status -Req 'SC-12' -Detail (Get-UdlMessage -Key $key -Arguments $finding.Name, ($finding.Evidence -join '; '))
    }

    New-UdlReportRow -Item 'Edizione di Windows' -Status 'Info' -Detail (Get-UdlWindowsEdition)
}

# --- AppLocker per il cliente (piano 073) ------------------------------------------------------------------------------
# Dati in UnderdomeAppLocker.psd1 (NF-09). AppLocker è un controllo di Windows: nessun hook, driver o iniezione (AG-11).
# Le uniche funzioni che toccano il sistema sono i wrapper Get-/Set-UdlLocalAppLockerPolicy, Invoke-UdlScExe,
# Write-UdlLockdownFile, Get-UdlAppLockerEvent e Get-UdlAppLockerFileInformation (sola lettura), oltre ai cmdlet dei
# gruppi locali del piano 079 (Invoke-UdlMaintainerGroupStep): nei test sono tutte simulate.

$script:UdlAppLockerSettingsCache = $null
$script:UdlAppLockerCollections = @('Appx', 'Dll', 'Exe', 'Msi', 'Script')

function Get-UdlAppLockerSetting {
    <#
    .SYNOPSIS
      Dati e testi di UnderdomeAppLocker.psd1 accanto al modulo (NF-09, NF-10), letti una volta.
    #>
    [CmdletBinding()]
    [OutputType([hashtable])]
    param()
    if ($null -eq $script:UdlAppLockerSettingsCache) {
        $path = Join-Path -Path $PSScriptRoot -ChildPath 'UnderdomeAppLocker.psd1'
        $script:UdlAppLockerSettingsCache = Import-PowerShellDataFile -LiteralPath $path
    }
    $script:UdlAppLockerSettingsCache
}

function Get-UdlAppLockerMessage {
    <#
    .SYNOPSIS
      Testo di UnderdomeAppLocker.psd1 (Messages) con i segnaposto sostituiti.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$Key,
        [object[]]$Arguments = @()
    )
    $messages = (Get-UdlAppLockerSetting).Messages
    if (-not $messages.ContainsKey($Key)) {
        throw "Testo '$Key' mancante in UnderdomeAppLocker.psd1."
    }
    [string]::Format([System.Globalization.CultureInfo]::InvariantCulture, [string]$messages[$Key], $Arguments)
}

function Get-UdlAppLockerPathProblem {
    <#
    .SYNOPSIS
      Motivo per cui un percorso non può diventare una regola per il cliente, $null se è ammesso (par. 5.3, criterio 2).
    .DESCRIPTION
      Ammessi solo percorsi di cartella che finiscono con \*, assoluti (lettera di unità) o che iniziano con una variabile
      di AppLocker dell'elenco AllowedPathVariables. Rifiutati: tutto (*), radice di un disco, %OSDRIVE%\*, tutto Program
      Files (Q126 = A), caratteri jolly in mezzo, '..', variabili dell'utente o non supportate da AppLocker, cartelle del
      profilo, di ProgramData, temporanee o di Windows (ForbiddenPathFragments).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][AllowEmptyString()][string]$Path,
        [Parameter(Mandatory)][hashtable]$Settings
    )
    $candidate = $Path.Trim()
    if ([string]::IsNullOrEmpty($candidate)) {
        return 'vuoto'
    }
    if ($candidate -eq '*') {
        return 'tutti i file'
    }
    if (-not $candidate.EndsWith('\*', [System.StringComparison]::Ordinal)) {
        return 'deve indicare una cartella e finire con \*'
    }
    $body = $candidate.Substring(0, $candidate.Length - 2)
    if ($body.Contains('*') -or $body.Contains('?')) {
        return 'caratteri jolly ammessi solo alla fine'
    }
    if ($body -match '(^|\\)\.\.(\\|$)') {
        return 'segmento ..'
    }
    foreach ($fragment in $Settings.ForbiddenPathFragments) {
        if ($candidate.IndexOf([string]$fragment, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
            return "contiene '$fragment'"
        }
    }
    $variables = [regex]::Matches($body, '%[^%\\]+%')
    if ($variables.Count -gt 0) {
        if ($variables.Count -gt 1 -or $variables[0].Index -ne 0) {
            return 'variabile ammessa solo all''inizio'
        }
        $variable = $variables[0].Value
        if (@($Settings.AllowedPathVariables) -notcontains $variable) {
            return "variabile non ammessa '$variable'"
        }
        if ($body.Substring($variable.Length) -notmatch '^\\[^\\]') {
            return 'manca la cartella dopo la variabile'
        }
        return $null
    }
    if ($body -match '^[A-Za-z]:\\?$') {
        return 'radice di un disco'
    }
    if ($body -notmatch '^[A-Za-z]:\\[^\\]') {
        return 'percorso non assoluto (lettera di unità o variabile di AppLocker)'
    }
    if ($body -match '^[A-Za-z]:\\Program Files( \(x86\))?$') {
        return 'tutto Program Files'
    }
    $null
}

function New-UdlAppLockerRuleId {
    <#
    .SYNOPSIS
      Id di regola deterministico (GUID dai primi 16 byte di SHA-256 del seme): lo stesso criterio produce lo stesso XML.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Funzione pura: calcola solo una stringa.')]
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][string]$Seed)
    $hash = [System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($Seed))
    [guid]::new([byte[]]$hash[0..15]).ToString()
}

function Get-UdlAppLockerWindowsException {
    <#
    .SYNOPSIS
      Eccezioni della regola %WINDIR%\* del cliente: cartelle scrivibili (Exe e Dll) più strumenti vietati (solo Exe),
      ciascuno in %WINDIR% e %SYSTEM32% (System32 e SysWOW64). Senza doppioni.
    #>
    [CmdletBinding()]
    [OutputType([string[]])]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][ValidateSet('Exe', 'Dll')][string]$Collection
    )
    $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $list = [System.Collections.Generic.List[string]]::new()
    $candidates = [System.Collections.Generic.List[string]]::new()
    foreach ($folder in $Settings.WritableWindowsFolders) {
        $candidates.Add([string]$folder)
    }
    if ($Collection -eq 'Exe') {
        foreach ($tool in $Settings.DeniedWindowsTools) {
            $candidates.Add("%WINDIR%\$tool")
            $candidates.Add("%SYSTEM32%\$tool")
        }
        foreach ($path in $Settings.DeniedWindowsToolPaths) {
            $candidates.Add([string]$path)
        }
    }
    foreach ($candidate in $candidates) {
        if ($seen.Add($candidate)) {
            $list.Add($candidate)
        }
    }
    , $list.ToArray()
}

function Add-UdlAppLockerRule {
    <#
    .SYNOPSIS
      Aggiunge a una RuleCollection una regola per percorso o per editore (Allow, o Deny per i divieti del piano 079), con
      eventuali eccezioni per percorso.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][System.Xml.XmlDocument]$Document,
        [Parameter(Mandatory)][System.Xml.XmlElement]$Collection,
        [Parameter(Mandatory)][ValidateSet('Path', 'Publisher')][string]$Kind,
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$Description,
        [Parameter(Mandatory)][string]$Sid,
        [string]$Path = '',
        [string]$PublisherName = '',
        [string]$ProductName = '*',
        [string]$BinaryName = '*',
        [AllowEmptyCollection()][string[]]$Exceptions = @(),
        [ValidateSet('Allow', 'Deny')][string]$Action = 'Allow'
    )
    $elementName = if ($Kind -eq 'Path') { 'FilePathRule' } else { 'FilePublisherRule' }
    $rule = $Document.CreateElement($elementName)
    $rule.SetAttribute('Id', (New-UdlAppLockerRuleId -Seed "$($Collection.GetAttribute('Type'))|$Name|$Sid"))
    $rule.SetAttribute('Name', $Name)
    $rule.SetAttribute('Description', $Description)
    $rule.SetAttribute('UserOrGroupSid', $Sid)
    $rule.SetAttribute('Action', $Action)
    $conditions = $Document.CreateElement('Conditions')
    if ($Kind -eq 'Path') {
        $condition = $Document.CreateElement('FilePathCondition')
        $condition.SetAttribute('Path', $Path)
    }
    else {
        $condition = $Document.CreateElement('FilePublisherCondition')
        $condition.SetAttribute('PublisherName', $PublisherName)
        $condition.SetAttribute('ProductName', $ProductName)
        $condition.SetAttribute('BinaryName', $BinaryName)
        $range = $Document.CreateElement('BinaryVersionRange')
        $range.SetAttribute('LowSection', '*')
        $range.SetAttribute('HighSection', '*')
        $null = $condition.AppendChild($range)
    }
    $null = $conditions.AppendChild($condition)
    $null = $rule.AppendChild($conditions)
    if (@($Exceptions).Count -gt 0) {
        $exceptionsElement = $Document.CreateElement('Exceptions')
        foreach ($exception in $Exceptions) {
            $item = $Document.CreateElement('FilePathCondition')
            $item.SetAttribute('Path', $exception)
            $null = $exceptionsElement.AppendChild($item)
        }
        $null = $rule.AppendChild($exceptionsElement)
    }
    $null = $Collection.AppendChild($rule)
}

function Get-UdlAppLockerClientFolder {
    <#
    .SYNOPSIS
      Cartelle consentite al cliente (Underdome, AllowedFolders, LibraryFolders) come Name, Path, Collections, Req;
      ogni percorso controllato con Get-UdlAppLockerPathProblem (errore al primo non ammesso).
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject[]])]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][string]$InstallRoot
    )
    $folders = [System.Collections.Generic.List[object]]::new()
    foreach ($folder in $Settings.InstallFolders) {
        $folders.Add([pscustomobject]@{ Name = "Underdome $folder"; Path = (Join-Path -Path $InstallRoot -ChildPath $folder) + '\*'; Collections = @('Exe', 'Dll'); Req = @('AG-06', 'SC-03') })
    }
    foreach ($entry in $Settings.AllowedFolders) {
        foreach ($path in @($entry.Paths)) {
            $folders.Add([pscustomobject]@{ Name = [string]$entry.Name; Path = [string]$path; Collections = @($entry.Collections); Req = @($entry.Req) })
        }
    }
    foreach ($path in @($Settings.LibraryFolders)) {
        $folders.Add([pscustomobject]@{ Name = 'Libreria'; Path = [string]$path; Collections = @('Exe', 'Dll'); Req = @('SC-05', 'DL-01') })
    }
    foreach ($folder in $folders) {
        $problem = Get-UdlAppLockerPathProblem -Path $folder.Path -Settings $Settings
        if ($null -ne $problem) {
            throw (Get-UdlAppLockerMessage -Key 'PathRejected' -Arguments $folder.Name, $folder.Path, $problem)
        }
    }
    , $folders.ToArray()
}

function Assert-UdlAppLockerPublisher {
    <#
    .SYNOPSIS
      Controlla editori (Exe, Dll) e pacchetti (Appx) consentiti al cliente: mai editore '*'; per i pacchetti mai
      prodotto '*' né uno di ForbiddenPackages (Impostazioni, Store, Game Bar, ...).
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][hashtable]$Settings)
    foreach ($publisher in @($Settings.AllowedPublishers)) {
        $name = [string]$publisher.PublisherName
        if ([string]::IsNullOrWhiteSpace($name) -or $name.Contains('*')) {
            throw (Get-UdlAppLockerMessage -Key 'PublisherRejected' -Arguments $publisher.Name, $name)
        }
    }
    foreach ($package in @($Settings.AllowedPackages)) {
        $name = [string]$package.PublisherName
        $product = [string]$package.ProductName
        if ([string]::IsNullOrWhiteSpace($name) -or $name.Contains('*')) {
            throw (Get-UdlAppLockerMessage -Key 'PublisherRejected' -Arguments $package.Name, $name)
        }
        $forbidden = @($Settings.ForbiddenPackages | Where-Object { $product -like $_ })
        if ([string]::IsNullOrWhiteSpace($product) -or $product.Contains('*') -or $forbidden.Count -gt 0) {
            throw (Get-UdlAppLockerMessage -Key 'PackageRejected' -Arguments $package.Name, $product)
        }
    }
}

function Assert-UdlAppLockerDeniedBinary {
    <#
    .SYNOPSIS
      Controlla i divieti per editore (piano 079, I-4): editore Microsoft preciso (mai '*'), ogni voce con BinaryName
      non vuoto e senza '*', raccolte Exe o Dll, nessun doppione per raccolta.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][hashtable]$Settings)
    $publisher = [string]$Settings.MicrosoftPublisherName
    if ([string]::IsNullOrWhiteSpace($publisher) -or $publisher.Contains('*')) {
        throw (Get-UdlAppLockerMessage -Key 'DeniedBinaryRejected' -Arguments 'MicrosoftPublisherName', 'editore vuoto o con *')
    }
    $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in @($Settings.DeniedMicrosoftBinaries)) {
        $name = [string]$entry.BinaryName
        if ([string]::IsNullOrWhiteSpace($name) -or $name.Contains('*') -or $name.Contains('?')) {
            throw (Get-UdlAppLockerMessage -Key 'DeniedBinaryRejected' -Arguments $name, 'BinaryName vuoto o con caratteri jolly')
        }
        $collections = @($entry.Collections)
        if ($collections.Count -eq 0) {
            throw (Get-UdlAppLockerMessage -Key 'DeniedBinaryRejected' -Arguments $name, 'nessuna raccolta')
        }
        foreach ($collection in $collections) {
            if ($collection -notin @('Exe', 'Dll')) {
                throw (Get-UdlAppLockerMessage -Key 'DeniedBinaryRejected' -Arguments $name, "raccolta '$collection' (solo Exe o Dll)")
            }
            if (-not $seen.Add("$collection|$name")) {
                throw (Get-UdlAppLockerMessage -Key 'DeniedBinaryRejected' -Arguments $name, "doppione in $collection")
            }
        }
    }
}

function Assert-UdlAppLockerSetting {
    <#
    .SYNOPSIS
      Tutti i controlli sui dati di UnderdomeAppLocker.psd1 (percorsi del cliente, editori e pacchetti, divieti per editore),
      senza SID: lo script li esegue prima di qualunque modifica. Restituisce le cartelle consentite al cliente.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject[]])]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][string]$InstallRoot
    )
    if (-not [System.IO.Path]::IsPathFullyQualified($InstallRoot)) {
        throw (Get-UdlAppLockerMessage -Key 'PathRejected' -Arguments 'InstallRoot', $InstallRoot, 'percorso non assoluto')
    }
    $root = [System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetFullPath($InstallRoot))
    $folders = Get-UdlAppLockerClientFolder -Settings $Settings -InstallRoot $root
    Assert-UdlAppLockerPublisher -Settings $Settings
    Assert-UdlAppLockerDeniedBinary -Settings $Settings
    , $folders
}

function Test-UdlAppLockerGroupSid {
    <#
    .SYNOPSIS
      Vero se il SID è di un gruppo locale (S-1-5-21-...) e non è Administrators né uno dei SID vietati.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)][AllowEmptyString()][string]$Sid,
        [Parameter(Mandatory)][hashtable]$Settings
    )
    $Sid -match '^S-1-5-21-\d+-\d+-\d+-\d+$' -and @($Settings.ForbiddenRuleSids) -notcontains $Sid -and $Sid -ne $Settings.AdministratorsSid
}

function New-UnderdomeAppLockerPolicyXml {
    <#
    .SYNOPSIS
      Criterio AppLocker del piano 073 (funzione pura: dati + SID → XML). Nessun accesso al sistema.
    .DESCRIPTION
      Cinque raccolte (Appx, Dll, Exe, Msi, Script) con EnforcementMode AuditOnly (-Mode Audit) o Enabled (-Mode Enforce).
      Administrators e gruppo dei manutentori (piano 079, I-5): tutto in ogni raccolta. Gruppo dei clienti: %WINDIR%\*
      senza cartelle scrivibili e (Exe) senza strumenti vietati; cartelle di Underdome sotto -InstallRoot; cartelle
      dell'elenco (Q126 = A); librerie (SC-05); editori consentiti (Discord, Q127 = A); pacchetti consentiti (Appx); in Exe e
      Dll una regola Deny per editore Microsoft e nome binario per ogni voce di DeniedMicrosoftBinaries (piano 079, I-4: una
      Deny prevale sulle Allow, anche nelle librerie). Nessuna regola del cliente per Script e Msi. Nessuna regola per
      Everyone, Users, Authenticated Users, Interactive (SC-03). Id deterministici.
    .PARAMETER Settings
      Contenuto di UnderdomeAppLocker.psd1.
    .PARAMETER ClientGroupSid
      SID del gruppo dei clienti (UnderdomeClients), letto sul momento da chi chiama.
    .PARAMETER MaintainerGroupSid
      SID del gruppo dei manutentori (UnderdomeMaintainers), letto sul momento da chi chiama.
    .PARAMETER InstallRoot
      Cartella d'installazione di shell e segnaposto (percorso assoluto).
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Funzione pura: crea solo una stringa XML.')]
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][string]$ClientGroupSid,
        [Parameter(Mandatory)][string]$MaintainerGroupSid,
        [Parameter(Mandatory)][ValidateSet('Audit', 'Enforce')][string]$Mode,
        [Parameter(Mandatory)][string]$InstallRoot
    )
    if (-not (Test-UdlAppLockerGroupSid -Sid $ClientGroupSid -Settings $Settings)) {
        throw (Get-UdlAppLockerMessage -Key 'ClientGroupSidInvalid' -Arguments $ClientGroupSid)
    }
    if (-not (Test-UdlAppLockerGroupSid -Sid $MaintainerGroupSid -Settings $Settings) -or $MaintainerGroupSid -eq $ClientGroupSid) {
        throw (Get-UdlAppLockerMessage -Key 'MaintainerGroupSidInvalid' -Arguments $MaintainerGroupSid)
    }
    $folders = Assert-UdlAppLockerSetting -Settings $Settings -InstallRoot $InstallRoot

    $enforcement = if ($Mode -eq 'Enforce') { 'Enabled' } else { 'AuditOnly' }
    $admin = [string]$Settings.AdministratorsSid
    $document = [System.Xml.XmlDocument]::new()
    $policy = $document.CreateElement('AppLockerPolicy')
    $policy.SetAttribute('Version', '1')
    $null = $document.AppendChild($policy)

    foreach ($type in $script:UdlAppLockerCollections) {
        $collection = $document.CreateElement('RuleCollection')
        $collection.SetAttribute('Type', $type)
        $collection.SetAttribute('EnforcementMode', $enforcement)
        $null = $policy.AppendChild($collection)

        $everything = @(
            @{ Name = "Underdome: Administrators, tutto ($type)"; Description = 'Piano 073: amministratori e manutenzione senza restrizioni [SC-02]'; Sid = $admin }
            @{ Name = "Underdome: manutentori, tutto ($type)"; Description = 'Piano 079: gruppo dei manutentori senza restrizioni, anche senza elevazione [SC-02]'; Sid = $MaintainerGroupSid }
        )
        foreach ($item in $everything) {
            if ($type -eq 'Appx') {
                Add-UdlAppLockerRule -Document $document -Collection $collection -Kind 'Publisher' -Name $item.Name -Description $item.Description -Sid $item.Sid -PublisherName '*'
            }
            else {
                Add-UdlAppLockerRule -Document $document -Collection $collection -Kind 'Path' -Name $item.Name -Description $item.Description -Sid $item.Sid -Path '*'
            }
        }

        if ($type -in @('Exe', 'Dll')) {
            $exceptions = Get-UdlAppLockerWindowsException -Settings $Settings -Collection $type
            Add-UdlAppLockerRule -Document $document -Collection $collection -Kind 'Path' -Name "Cliente: Windows ($type)" `
                -Description 'Piano 073: componenti di Windows senza cartelle scrivibili e strumenti vietati [SC-03, SC-04, SC-12]' `
                -Sid $ClientGroupSid -Path $Settings.WindowsFolderPath -Exceptions $exceptions
            foreach ($folder in $folders) {
                if (@($folder.Collections) -contains $type) {
                    Add-UdlAppLockerRule -Document $document -Collection $collection -Kind 'Path' -Name "Cliente: $($folder.Name) ($($folder.Path))" `
                        -Description "Piano 073: $($folder.Name) [$(@($folder.Req) -join ', ')]" -Sid $ClientGroupSid -Path $folder.Path
                }
            }
            foreach ($publisher in @($Settings.AllowedPublishers)) {
                if (@($publisher.Collections) -contains $type) {
                    Add-UdlAppLockerRule -Document $document -Collection $collection -Kind 'Publisher' -Name "Cliente: editore $($publisher.Name) ($type)" `
                        -Description "Piano 073: codice firmato da $($publisher.Name) (Q127) [$(@($publisher.Req) -join ', ')]" -Sid $ClientGroupSid `
                        -PublisherName $publisher.PublisherName -ProductName $publisher.ProductName -BinaryName $publisher.BinaryName
                }
            }
            foreach ($denied in @($Settings.DeniedMicrosoftBinaries)) {
                if (@($denied.Collections) -contains $type) {
                    Add-UdlAppLockerRule -Document $document -Collection $collection -Kind 'Publisher' -Action 'Deny' -Name "Cliente: vietato $($denied.BinaryName) ($type)" `
                        -Description "Piano 079: strumento Microsoft vietato per firma e nome binario, in qualunque cartella ($($denied.Source)) [SC-03, SC-04, SC-05]" `
                        -Sid $ClientGroupSid -PublisherName $Settings.MicrosoftPublisherName -ProductName '*' -BinaryName $denied.BinaryName
                }
            }
        }
        if ($type -eq 'Appx') {
            foreach ($package in @($Settings.AllowedPackages)) {
                Add-UdlAppLockerRule -Document $document -Collection $collection -Kind 'Publisher' -Name "Cliente: pacchetto $($package.Name)" `
                    -Description "Piano 073: pacchetto consentito dall'Audit [$(@($package.Req) -join ', ')]" -Sid $ClientGroupSid `
                    -PublisherName $package.PublisherName -ProductName $package.ProductName -BinaryName $(if ($package.ContainsKey('BinaryName')) { $package.BinaryName } else { '*' })
            }
        }
    }
    $document.OuterXml
}

function Get-UdlAppLockerPolicyProblem {
    <#
    .SYNOPSIS
      Controlli sul criterio generato prima di applicarlo (piano 073, par. 5.2, criterio 2; piano 079, par. 5.2 e 5.4).
      Elenco dei problemi, vuoto se il criterio è conforme.
    .DESCRIPTION
      Regole solo per Administrators, per il gruppo dei manutentori (S-1-5-21-..., diverso dai clienti) e per il gruppo dei
      clienti; regola '*' per Administrators e per i manutentori in tutte e cinque le raccolte. Regole Deny solo per il
      gruppo dei clienti, per editore Microsoft (MicrosoftPublisherName), prodotto '*', BinaryName preciso presente in
      DeniedMicrosoftBinaries per quella raccolta (Exe o Dll), senza eccezioni; ogni voce dell'elenco deve avere la sua.
    #>
    [CmdletBinding()]
    [OutputType([string[]])]
    param(
        [Parameter(Mandatory)][string]$Xml,
        [Parameter(Mandatory)][ValidateSet('Audit', 'Enforce')][string]$Mode,
        [Parameter(Mandatory)][string]$ClientGroupSid,
        [Parameter(Mandatory)][string]$MaintainerGroupSid,
        [Parameter(Mandatory)][hashtable]$Settings
    )
    $problems = [System.Collections.Generic.List[string]]::new()
    try {
        $document = [xml]$Xml
    }
    catch {
        return "XML non valido: $($_.Exception.Message)"
    }
    if ($null -eq $document.DocumentElement -or $document.DocumentElement.LocalName -ne 'AppLockerPolicy') {
        return 'radice AppLockerPolicy mancante'
    }
    $expectedMode = if ($Mode -eq 'Enforce') { 'Enabled' } else { 'AuditOnly' }
    $admin = [string]$Settings.AdministratorsSid
    if (-not (Test-UdlAppLockerGroupSid -Sid $MaintainerGroupSid -Settings $Settings) -or $MaintainerGroupSid -eq $ClientGroupSid) {
        $problems.Add("SID del gruppo dei manutentori non ammesso: $MaintainerGroupSid")
    }
    $everythingSids = @(@{ Sid = $admin; Label = 'Administrators' }, @{ Sid = $MaintainerGroupSid; Label = 'il gruppo dei manutentori' })
    $collections = @($document.DocumentElement.SelectNodes('RuleCollection'))
    foreach ($type in $script:UdlAppLockerCollections) {
        $matching = @($collections | Where-Object { $_.GetAttribute('Type') -eq $type })
        if ($matching.Count -ne 1) {
            $problems.Add("raccolta $type presente $($matching.Count) volte")
            continue
        }
        $collection = $matching[0]
        if ($collection.GetAttribute('EnforcementMode') -ne $expectedMode) {
            $problems.Add("raccolta ${type}: modalità '$($collection.GetAttribute('EnforcementMode'))' invece di '$expectedMode'")
        }
        foreach ($item in $everythingSids) {
            $condition = if ($type -eq 'Appx') {
                "FilePublisherRule[@UserOrGroupSid='$($item.Sid)' and @Action='Allow']/Conditions/FilePublisherCondition[@PublisherName='*']"
            }
            else {
                "FilePathRule[@UserOrGroupSid='$($item.Sid)' and @Action='Allow']/Conditions/FilePathCondition[@Path='*']"
            }
            if ($null -eq $collection.SelectSingleNode($condition)) {
                $problems.Add("raccolta ${type}: manca la regola '*' per $($item.Label)")
            }
        }
    }
    foreach ($collection in $collections) {
        if ($script:UdlAppLockerCollections -notcontains $collection.GetAttribute('Type')) {
            $problems.Add("raccolta inattesa '$($collection.GetAttribute('Type'))'")
        }
    }
    $foundDenied = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($rule in @($document.SelectNodes('/AppLockerPolicy/RuleCollection/*'))) {
        $type = $rule.ParentNode.GetAttribute('Type')
        $sid = $rule.GetAttribute('UserOrGroupSid')
        $label = "$type '$($rule.GetAttribute('Name'))'"
        $action = $rule.GetAttribute('Action')
        if (@($Settings.ForbiddenRuleSids) -contains $sid) {
            $problems.Add("${label}: regola per il SID vietato $sid")
            continue
        }
        if ($sid -ne $admin -and $sid -ne $MaintainerGroupSid -and $sid -ne $ClientGroupSid) {
            $problems.Add("${label}: SID inatteso $sid")
            continue
        }
        if ($sid -ne $ClientGroupSid) {
            if ($action -ne 'Allow') {
                $problems.Add("${label}: azione '$action'")
            }
            continue
        }
        if ($action -eq 'Deny') {
            $denied = Get-UdlAppLockerDenyRuleProblem -Rule $rule -Settings $Settings
            if ($null -ne $denied.Problem) {
                $problems.Add("${label}: $($denied.Problem)")
            }
            else {
                $null = $foundDenied.Add("$type|$($denied.BinaryName)")
            }
            continue
        }
        if ($action -ne 'Allow') {
            $problems.Add("${label}: azione '$action'")
            continue
        }
        if ($type -in @('Script', 'Msi')) {
            $problems.Add("${label}: nessuna regola del cliente è ammessa per $type")
            continue
        }
        switch ($rule.LocalName) {
            'FilePathRule' {
                $path = [string]$rule.SelectSingleNode('Conditions/FilePathCondition').GetAttribute('Path')
                if ($type -eq 'Appx') {
                    $problems.Add("${label}: regola per percorso in Appx")
                }
                elseif ($path -eq $Settings.WindowsFolderPath) {
                    $actual = @($rule.SelectNodes('Exceptions/FilePathCondition') | ForEach-Object { $_.GetAttribute('Path') })
                    foreach ($expected in (Get-UdlAppLockerWindowsException -Settings $Settings -Collection $type)) {
                        if ($actual -notcontains $expected) {
                            $problems.Add("${label}: manca l'eccezione '$expected'")
                        }
                    }
                }
                else {
                    $problem = Get-UdlAppLockerPathProblem -Path $path -Settings $Settings
                    if ($null -ne $problem) {
                        $problems.Add("${label}: percorso '$path' ($problem)")
                    }
                }
            }
            'FilePublisherRule' {
                $condition = $rule.SelectSingleNode('Conditions/FilePublisherCondition')
                $publisher = [string]$condition.GetAttribute('PublisherName')
                if ([string]::IsNullOrWhiteSpace($publisher) -or $publisher.Contains('*')) {
                    $problems.Add("${label}: editore '$publisher'")
                }
                if ($type -eq 'Appx' -and ([string]$condition.GetAttribute('ProductName')).Contains('*')) {
                    $problems.Add("${label}: pacchetto '*'")
                }
            }
            default {
                $problems.Add("${label}: tipo di regola inatteso $($rule.LocalName)")
            }
        }
    }
    foreach ($entry in @($Settings.DeniedMicrosoftBinaries)) {
        foreach ($type in @($entry.Collections)) {
            if (-not $foundDenied.Contains("$type|$($entry.BinaryName)")) {
                $problems.Add("raccolta ${type}: manca la regola Deny per editore di '$($entry.BinaryName)'")
            }
        }
    }
    # Elenco srotolato: nessun problema = nessun output (@() dà 0 elementi).
    $problems.ToArray()
}

function Get-UdlAppLockerDenyRuleProblem {
    <#
    .SYNOPSIS
      Controlla una regola Deny del gruppo dei clienti (piano 079, par. 5.2): Problem ($null se ammessa) e BinaryName.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)][System.Xml.XmlElement]$Rule,
        [Parameter(Mandatory)][hashtable]$Settings
    )
    $type = $Rule.ParentNode.GetAttribute('Type')
    $result = { param($problem, $binary) [pscustomobject]@{ Problem = $problem; BinaryName = $binary } }
    if ($type -notin @('Exe', 'Dll')) {
        return (& $result "regola Deny nella raccolta $type (solo Exe o Dll)" '')
    }
    if ($Rule.LocalName -ne 'FilePublisherRule') {
        return (& $result "regola Deny $($Rule.LocalName) (solo per editore)" '')
    }
    if ($null -ne $Rule.SelectSingleNode('Exceptions')) {
        return (& $result 'regola Deny con eccezioni' '')
    }
    $conditions = @($Rule.SelectNodes('Conditions/*'))
    if ($conditions.Count -ne 1 -or $conditions[0].LocalName -ne 'FilePublisherCondition') {
        return (& $result 'condizione della regola Deny non valida' '')
    }
    $condition = $conditions[0]
    $publisher = [string]$condition.GetAttribute('PublisherName')
    if (-not [string]::Equals($publisher, [string]$Settings.MicrosoftPublisherName, [System.StringComparison]::OrdinalIgnoreCase)) {
        return (& $result "regola Deny per l'editore '$publisher' invece di quello Microsoft" '')
    }
    if ([string]$condition.GetAttribute('ProductName') -ne '*') {
        return (& $result "regola Deny con prodotto '$($condition.GetAttribute('ProductName'))' invece di '*'" '')
    }
    $binary = [string]$condition.GetAttribute('BinaryName')
    if ([string]::IsNullOrWhiteSpace($binary) -or $binary.Contains('*') -or $binary.Contains('?')) {
        return (& $result "regola Deny con nome binario '$binary'" '')
    }
    $listed = @($Settings.DeniedMicrosoftBinaries | Where-Object {
            [string]::Equals([string]$_.BinaryName, $binary, [System.StringComparison]::OrdinalIgnoreCase) -and @($_.Collections) -contains $type
        })
    if ($listed.Count -eq 0) {
        return (& $result "regola Deny per '$binary' non presente in DeniedMicrosoftBinaries ($type)" '')
    }
    & $result $null $binary
}

function ConvertTo-UdlCanonicalXmlElement {
    <#
    .SYNOPSIS
      Forma canonica di un elemento XML: nome, attributi in ordine alfabetico, figli nell'ordine.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][System.Xml.XmlElement]$Element)
    $attributes = @($Element.Attributes | Sort-Object -Property Name | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ';'
    $children = @($Element.ChildNodes | Where-Object { $_ -is [System.Xml.XmlElement] } | ForEach-Object { ConvertTo-UdlCanonicalXmlElement -Element $_ }) -join ''
    "$($Element.LocalName)[$attributes]{$children}"
}

function ConvertTo-UdlAppLockerCanonical {
    <#
    .SYNOPSIS
      Forma canonica di un criterio AppLocker per il confronto (NF-08): raccolte in ordine di tipo, regole in ordine di
      Id; le raccolte NotConfigured senza regole equivalgono a raccolte assenti. '' per un criterio vuoto.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Xml)
    if ([string]::IsNullOrWhiteSpace($Xml)) {
        return ''
    }
    $document = [xml]$Xml
    $lines = [System.Collections.Generic.List[string]]::new()
    $collections = @($document.DocumentElement.SelectNodes('RuleCollection')) | Sort-Object -Property { $_.GetAttribute('Type') }
    foreach ($collection in $collections) {
        $children = @($collection.ChildNodes | Where-Object { $_ -is [System.Xml.XmlElement] })
        $mode = $collection.GetAttribute('EnforcementMode')
        if ([string]::IsNullOrEmpty($mode)) {
            $mode = 'NotConfigured'
        }
        if ($mode -eq 'NotConfigured' -and $children.Count -eq 0) {
            continue
        }
        $lines.Add("RuleCollection|$($collection.GetAttribute('Type'))|$mode")
        foreach ($child in @($children | Sort-Object -Property { $_.GetAttribute('Id') }, { $_.LocalName })) {
            $lines.Add((ConvertTo-UdlCanonicalXmlElement -Element $child))
        }
    }
    $lines -join "`n"
}

function Test-UdlAppLockerPolicyEqual {
    <#
    .SYNOPSIS
      Vero se due criteri AppLocker sono equivalenti (forma canonica, senza distinzione di maiuscole).
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)][AllowEmptyString()][string]$First,
        [Parameter(Mandatory)][AllowEmptyString()][string]$Second
    )
    [string]::Equals((ConvertTo-UdlAppLockerCanonical -Xml $First), (ConvertTo-UdlAppLockerCanonical -Xml $Second), [System.StringComparison]::OrdinalIgnoreCase)
}

function Complete-UdlAppLockerRestorePolicy {
    <#
    .SYNOPSIS
      Criterio da ripristinare con tutte e cinque le raccolte: quelle assenti nel backup diventano NotConfigured senza
      regole, così Set-AppLockerPolicy (senza -Merge) toglie davvero le regole del piano 073. '' → criterio vuoto.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Xml)
    $document = if ([string]::IsNullOrWhiteSpace($Xml)) { [xml]'<AppLockerPolicy Version="1" />' } else { [xml]$Xml }
    $root = $document.DocumentElement
    foreach ($type in $script:UdlAppLockerCollections) {
        $present = @($root.SelectNodes('RuleCollection') | Where-Object { $_.GetAttribute('Type') -eq $type })
        if ($present.Count -eq 0) {
            $collection = $document.CreateElement('RuleCollection')
            $collection.SetAttribute('Type', $type)
            $collection.SetAttribute('EnforcementMode', 'NotConfigured')
            $null = $root.AppendChild($collection)
        }
    }
    $document.OuterXml
}

function Assert-UdlAppLockerEdition {
    <#
    .SYNOPSIS
      Si ferma su un'edizione che non applica AppLocker (Home, EditionID Core*) o non leggibile. Restituisce l'EditionID.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][hashtable]$Settings)
    $edition = Get-UdlWindowsEdition
    if ([string]::IsNullOrWhiteSpace($edition)) {
        throw (Get-UdlAppLockerMessage -Key 'EditionUnknown')
    }
    foreach ($pattern in @($Settings.UnsupportedEditions)) {
        if ($edition -like $pattern) {
            throw (Get-UdlAppLockerMessage -Key 'EditionUnsupported' -Arguments $edition)
        }
    }
    $edition
}

function Test-UdlAppLockerAvailable {
    <#
    .SYNOPSIS
      Vero se i cmdlet del modulo AppLocker di Windows sono disponibili.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param()
    $null -ne (Get-Command -Name 'Get-AppLockerPolicy' -ErrorAction SilentlyContinue) -and
    $null -ne (Get-Command -Name 'Set-AppLockerPolicy' -ErrorAction SilentlyContinue)
}

function Get-UdlLocalAppLockerPolicyXml {
    <#
    .SYNOPSIS
      Criterio AppLocker locale attuale in XML (Get-AppLockerPolicy -Local -Xml). Sola lettura.
    .DESCRIPTION
      DA VERIFICARE SUL PC PILOTA: il modulo AppLocker in PowerShell 7 (se non si carica: Import-Module AppLocker
      -UseWindowsPowerShell).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param()
    [string](Get-AppLockerPolicy -Local -Xml)
}

function Set-UdlLocalAppLockerPolicy {
    <#
    .SYNOPSIS
      Sostituisce il criterio AppLocker locale con quello del file (Set-AppLockerPolicy -XmlPolicy, senza -Merge).
      La conferma ShouldProcess la chiede il chiamante.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Primitiva: la conferma la chiede il chiamante con il $PSCmdlet dello script.')]
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Path)
    Set-AppLockerPolicy -XmlPolicy $Path
}

function Invoke-UdlScExe {
    <#
    .SYNOPSIS
      Esegue sc.exe (solo 'config <servizio> start= <tipo>') e si ferma se il codice di uscita non è 0.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][string[]]$Arguments)
    if ($Arguments.Count -ne 4 -or $Arguments[0] -ne 'config' -or $Arguments[2] -ne 'start=') {
        throw "sc.exe: comando non ammesso '$($Arguments -join ' ')' (solo config <servizio> start= <tipo>)."
    }
    $output = & sc.exe @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw (Get-UdlAppLockerMessage -Key 'ScExeFailed' -Arguments ($Arguments -join ' '), $LASTEXITCODE, (($output | Out-String).Trim()))
    }
}

function ConvertTo-UdlScStartType {
    <#
    .SYNOPSIS
      Tipo d'avvio di Get-Service → valore di 'sc.exe config start='.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][string]$StartType)
    switch ($StartType) {
        'Automatic' { 'auto' }
        'AutomaticDelayedStart' { 'delayed-auto' }
        'Manual' { 'demand' }
        'Disabled' { 'disabled' }
        'Boot' { 'boot' }
        'System' { 'system' }
        default { throw "Tipo d'avvio sconosciuto '$StartType'." }
    }
}

function Get-UdlAppIdService {
    <#
    .SYNOPSIS
      Servizio Identità applicazione (AppIDSvc) o $null se non esiste. Sola lettura.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][hashtable]$Settings)
    Get-Service -Name $Settings.AppIdServiceName -ErrorAction SilentlyContinue
}

function Get-UdlClientGroupSid {
    <#
    .SYNOPSIS
      SID del gruppo dei clienti (ClientGroupName di UnderdomeLockdown.psd1), '' se il gruppo non esiste.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][hashtable]$Settings)
    Get-UdlLocalGroupSid -Name $Settings.ClientGroupName
}

function Get-UdlAppLockerFilePath {
    <#
    .SYNOPSIS
      Percorso di un file di AppLocker (BackupFile, PolicyFile, RestorePolicyFile) nella cartella protetta del piano 072.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][hashtable]$AppLockerSettings,
        [Parameter(Mandatory)][ValidateSet('BackupFile', 'PolicyFile', 'RestorePolicyFile')][string]$File
    )
    Join-Path -Path (Split-Path -Parent (Get-UdlBackupPath -Settings $Settings)) -ChildPath $AppLockerSettings[$File]
}

function Read-UdlAppLockerBackup {
    <#
    .SYNOPSIS
      Backup di AppLocker (criterio precedente e tipo d'avvio di AppIDSvc), $null se il file non c'è. Un file illeggibile
      ferma lo script.
    #>
    [CmdletBinding()]
    [OutputType([System.Collections.IDictionary])]
    param([Parameter(Mandatory)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        return $null
    }
    try {
        $backup = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable
    }
    catch {
        throw (Get-UdlAppLockerMessage -Key 'BackupUnreadable' -Arguments $Path, $_.Exception.Message)
    }
    if ($null -eq $backup -or $backup -isnot [System.Collections.IDictionary] -or -not $backup.Contains('PolicyXml')) {
        throw (Get-UdlAppLockerMessage -Key 'BackupUnreadable' -Arguments $Path, 'formato')
    }
    $backup
}

function Save-UdlAppLockerBackupOnce {
    <#
    .SYNOPSIS
      Salva il criterio AppLocker precedente e il tipo d'avvio di AppIDSvc solo se il backup non esiste ancora (il primo
      stato prima del piano 073 resta). Si chiama dentro un ShouldProcess già confermato, prima della modifica.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][hashtable]$AppLockerSettings,
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][AllowEmptyString()][string]$PolicyXml,
        [Parameter(Mandatory)][string]$AppIdStartType
    )
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        return
    }
    $backup = [ordered]@{
        Version      = 1
        PolicyXml    = $PolicyXml
        AppIdService = [ordered]@{ Name = [string]$AppLockerSettings.AppIdServiceName; StartType = $AppIdStartType }
    }
    Save-UdlBackup -Backup $backup -Path $Path -Settings $Settings
}

function Write-UdlLockdownFile {
    <#
    .SYNOPSIS
      Scrive un file nella cartella protetta del lockdown (creata con le regole del 055 se manca). Conferma a carico del
      chiamante.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Content
    )
    $folder = Split-Path -Parent $Path
    $problem = Get-UdlDirectoryProblem -Path $folder -TrustedOwnerSids $Settings.BackupTrustedOwnerSids
    if ($null -ne $problem) {
        throw (Get-UdlMessage -Key 'BackupFolderUnsafe' -Arguments $folder, $problem)
    }
    if (-not (Test-Path -LiteralPath $folder -PathType Container)) {
        New-UdlProtectedDirectory -Path $folder -OwnerSid $Settings.BackupOwnerSid -FullControlSids $Settings.BackupFullControlSids
    }
    Set-Content -LiteralPath $Path -Value $Content -Encoding utf8NoBOM
}

function Invoke-UdlAppLockerPolicyStep {
    <#
    .SYNOPSIS
      Applica il criterio generato solo se diverso da quello locale (NF-08): ShouldProcess, backup del precedente la
      prima volta, file XML nella cartella protetta, Set-AppLockerPolicy senza -Merge. Vero se ha applicato.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][hashtable]$AppLockerSettings,
        [Parameter(Mandatory)][string]$PolicyXml,
        [Parameter(Mandatory)][ValidateSet('Audit', 'Enforce')][string]$Mode,
        [Parameter(Mandatory)][AllowEmptyString()][string]$CurrentPolicyXml,
        [Parameter(Mandatory)][string]$AppIdStartType
    )
    if (Test-UdlAppLockerPolicyEqual -First $CurrentPolicyXml -Second $PolicyXml) {
        Write-Information (Get-UdlAppLockerMessage -Key 'PolicyUnchanged' -Arguments $Mode) -InformationAction Continue
        return $false
    }
    $action = "Sostituzione con il criterio Underdome in modalità $Mode (Exe, Dll, Script, Msi, Appx; solo il gruppo dei clienti è ristretto) [SC-03, SC-04, SC-05, SC-12]"
    if (-not $Cmdlet.ShouldProcess('Criterio AppLocker locale', $action)) {
        return $false
    }
    $backupPath = Get-UdlAppLockerFilePath -Settings $Settings -AppLockerSettings $AppLockerSettings -File 'BackupFile'
    $policyPath = Get-UdlAppLockerFilePath -Settings $Settings -AppLockerSettings $AppLockerSettings -File 'PolicyFile'
    Save-UdlAppLockerBackupOnce -Settings $Settings -AppLockerSettings $AppLockerSettings -Path $backupPath -PolicyXml $CurrentPolicyXml -AppIdStartType $AppIdStartType
    Write-UdlLockdownFile -Settings $Settings -Path $policyPath -Content $PolicyXml
    Set-UdlLocalAppLockerPolicy -Path $policyPath
    Write-Information (Get-UdlAppLockerMessage -Key 'PolicyApplied' -Arguments $Mode, $policyPath, $backupPath) -InformationAction Continue
    $true
}

function Invoke-UdlAppIdServiceStep {
    <#
    .SYNOPSIS
      AppIDSvc automatico (sc.exe config, servizio protetto) e avviato; backup del tipo d'avvio precedente la prima volta.
      Numero di modifiche.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([int])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][hashtable]$AppLockerSettings,
        [Parameter(Mandatory)][AllowEmptyString()][string]$CurrentPolicyXml,
        [Parameter(Mandatory)][string]$AppIdStartType
    )
    $name = [string]$AppLockerSettings.AppIdServiceName
    $desired = [string]$AppLockerSettings.AppIdServiceStartupType
    $changed = 0
    $service = Get-Service -Name $name -ErrorAction SilentlyContinue
    if ($null -eq $service) {
        throw (Get-UdlAppLockerMessage -Key 'ServiceMissing' -Arguments $name)
    }
    if ([string]$service.StartType -ne $desired -and
        $Cmdlet.ShouldProcess($name, "Tipo d'avvio $desired (sc.exe config) [SC-03]")) {
        $backupPath = Get-UdlAppLockerFilePath -Settings $Settings -AppLockerSettings $AppLockerSettings -File 'BackupFile'
        Save-UdlAppLockerBackupOnce -Settings $Settings -AppLockerSettings $AppLockerSettings -Path $backupPath -PolicyXml $CurrentPolicyXml -AppIdStartType $AppIdStartType
        Invoke-UdlScExe -Arguments @('config', $name, 'start=', (ConvertTo-UdlScStartType -StartType $desired))
        $changed++
    }
    if ([string]$service.Status -ne 'Running' -and $Cmdlet.ShouldProcess($name, 'Avvio del servizio Identità applicazione [SC-03]')) {
        Start-Service -Name $name
        $changed++
    }
    $changed
}

function Invoke-UdlAppLockerRestore {
    <#
    .SYNOPSIS
      Ripristina il criterio AppLocker salvato (o un criterio vuoto senza backup) e il tipo d'avvio precedente di AppIDSvc
      (NF-08). Numero di modifiche.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    [OutputType([int])]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][hashtable]$AppLockerSettings,
        [AllowNull()][System.Collections.IDictionary]$Backup,
        [Parameter(Mandatory)][AllowEmptyString()][string]$CurrentPolicyXml
    )
    $changed = 0
    $saved = if ($null -ne $Backup) { [string]$Backup['PolicyXml'] } else { '' }
    $target = Complete-UdlAppLockerRestorePolicy -Xml $saved
    $action = if ($null -ne $Backup) { 'Ripristino del criterio salvato prima del piano 073 (senza -Merge)' } else { 'Criterio vuoto: nessuna regola in nessuna raccolta (senza -Merge)' }
    if (-not (Test-UdlAppLockerPolicyEqual -First $CurrentPolicyXml -Second $target) -and
        $Cmdlet.ShouldProcess('Criterio AppLocker locale', $action)) {
        $path = Get-UdlAppLockerFilePath -Settings $Settings -AppLockerSettings $AppLockerSettings -File 'RestorePolicyFile'
        Write-UdlLockdownFile -Settings $Settings -Path $path -Content $target
        Set-UdlLocalAppLockerPolicy -Path $path
        $changed++
    }
    if ($null -eq $Backup) {
        return $changed
    }
    $serviceBackup = $Backup['AppIdService']
    $previous = if ($serviceBackup -is [System.Collections.IDictionary]) { [string]$serviceBackup['StartType'] } else { '' }
    $name = [string]$AppLockerSettings.AppIdServiceName
    $service = Get-Service -Name $name -ErrorAction SilentlyContinue
    if (-not [string]::IsNullOrEmpty($previous) -and $null -ne $service -and [string]$service.StartType -ne $previous -and
        $Cmdlet.ShouldProcess($name, "Tipo d'avvio precedente $previous (sc.exe config)")) {
        Invoke-UdlScExe -Arguments @('config', $name, 'start=', (ConvertTo-UdlScStartType -StartType $previous))
        $changed++
    }
    $changed
}

function Invoke-UdlAppLockerBackupArchive {
    <#
    .SYNOPSIS
      Rinomina applocker-backup.json in applocker-backup-<data UTC>.json dopo un ripristino riuscito.
    #>
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess del $PSCmdlet dello script chiamante (parametro Cmdlet): -WhatIf e -Confirm dello script valgono qui.')]
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][System.Management.Automation.PSCmdlet]$Cmdlet,
        [Parameter(Mandatory)][string]$Path
    )
    $stamp = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ', [System.Globalization.CultureInfo]::InvariantCulture)
    $name = [System.IO.Path]::GetFileNameWithoutExtension($Path)
    $target = Join-Path -Path (Split-Path -Parent $Path) -ChildPath "$name-$stamp.json"
    if ($Cmdlet.ShouldProcess($Path, "Archiviazione del backup in '$target'")) {
        Move-Item -LiteralPath $Path -Destination $target
        Write-Information (Get-UdlAppLockerMessage -Key 'BackupArchived' -Arguments $target) -InformationAction Continue
    }
}

# --- Verifica dei nomi dei divieti per editore (Test-UnderdomeAppLockerDenyList.ps1, piano 079, par. 5.3) ---------------
# Sola lettura: cerca i file dell'elenco DeniedMicrosoftBinaries e ne legge editore e nome binario originale con
# Get-AppLockerFileInformation (wrapper Get-UdlAppLockerFileInformation, simulato nei test).

function ConvertFrom-UdlAppLockerPathVariable {
    <#
    .SYNOPSIS
      Percorsi reali di un percorso di AppLocker: %WINDIR%, %SYSTEM32% (System32 e SysWOW64), %PROGRAMFILES% (Program Files
      e Program Files (x86)), %OSDRIVE%. Gli altri restano come sono.
    #>
    [CmdletBinding()]
    [OutputType([string[]])]
    param([Parameter(Mandatory)][string]$Path)
    $windows = [System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::Windows)
    $expansions = [ordered]@{
        '%WINDIR%'       = @($windows)
        '%SYSTEM32%'     = @((Join-Path -Path $windows -ChildPath 'System32'), (Join-Path -Path $windows -ChildPath 'SysWOW64'))
        '%PROGRAMFILES%' = @([System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::ProgramFiles), [System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::ProgramFilesX86))
        '%OSDRIVE%'      = @([System.IO.Path]::GetPathRoot($windows).TrimEnd('\'))
    }
    foreach ($variable in $expansions.Keys) {
        if ($Path.StartsWith($variable, [System.StringComparison]::OrdinalIgnoreCase)) {
            $rest = $Path.Substring($variable.Length)
            return @($expansions[$variable] | Where-Object { -not [string]::IsNullOrEmpty($_) } | ForEach-Object { "$_$rest" } | Select-Object -Unique)
        }
    }
    $Path
}

function Get-UdlDenyListSearchFolder {
    <#
    .SYNOPSIS
      Cartelle esistenti di DenyListSearchFolders (variabili d'ambiente di Windows espanse, '*' risolto). Sola lettura.
    #>
    [CmdletBinding()]
    [OutputType([string[]])]
    param([Parameter(Mandatory)][hashtable]$Settings)
    $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $folders = [System.Collections.Generic.List[string]]::new()
    foreach ($pattern in @($Settings.DenyListSearchFolders)) {
        $expanded = [System.Environment]::ExpandEnvironmentVariables([string]$pattern)
        $candidates = if ($expanded.Contains('*')) {
            @(Get-Item -Path $expanded -ErrorAction SilentlyContinue | Where-Object { $_.PSIsContainer } | ForEach-Object { $_.FullName })
        }
        elseif (Test-Path -LiteralPath $expanded -PathType Container) {
            @($expanded)
        }
        else {
            @()
        }
        foreach ($candidate in $candidates) {
            if ($seen.Add($candidate)) {
                $folders.Add($candidate)
            }
        }
    }
    $folders.ToArray()
}

function Find-UdlDenyListFile {
    <#
    .SYNOPSIS
      File con quel nome nelle cartelle indicate e nei percorsi di DeniedWindowsToolPaths che finiscono con quel nome.
      Sola lettura; senza doppioni.
    #>
    [CmdletBinding()]
    [OutputType([string[]])]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$Folders,
        [Parameter(Mandatory)][string]$FileName
    )
    $candidates = [System.Collections.Generic.List[string]]::new()
    foreach ($folder in $Folders) {
        $candidates.Add((Join-Path -Path $folder -ChildPath $FileName))
    }
    foreach ($toolPath in @($Settings.DeniedWindowsToolPaths)) {
        if ([string]::Equals((Split-Path -Leaf ([string]$toolPath)), $FileName, [System.StringComparison]::OrdinalIgnoreCase)) {
            foreach ($path in (ConvertFrom-UdlAppLockerPathVariable -Path ([string]$toolPath))) {
                $candidates.Add($path)
            }
        }
    }
    $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $found = [System.Collections.Generic.List[string]]::new()
    foreach ($candidate in $candidates) {
        if ($seen.Add($candidate) -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            $found.Add($candidate)
        }
    }
    $found.ToArray()
}

function Get-UdlAppLockerFileInformation {
    <#
    .SYNOPSIS
      Editore e nome binario originale di un file come li vede AppLocker (Get-AppLockerFileInformation). Signed = $false se
      il file non è firmato. Sola lettura.
    .DESCRIPTION
      DA VERIFICARE SUL PC PILOTA: il modulo AppLocker in PowerShell 7 (se serve, Import-Module AppLocker -UseWindowsPowerShell).
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory)][string]$Path)
    $info = Get-AppLockerFileInformation -Path $Path -ErrorAction Stop
    $publisher = $info.Publisher
    if ($null -eq $publisher) {
        return [pscustomobject]@{ Signed = $false; PublisherName = ''; BinaryName = '' }
    }
    [pscustomobject]@{ Signed = $true; PublisherName = [string]$publisher.PublisherName; BinaryName = [string]$publisher.BinaryName }
}

function Get-UdlDenyListReport {
    <#
    .SYNOPSIS
      Tabella di verifica dei divieti per editore: per ogni file trovato OK (editore e nome binario uguali al psd1) o KO
      (con il valore letto); ASSENTE se nessun file ha quel nome. Colonne Voce, Raccolta, Esito, File, Letto, Dettaglio.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject[]])]
    param([Parameter(Mandatory)][hashtable]$Settings)
    $folders = @(Get-UdlDenyListSearchFolder -Settings $Settings)
    $expectedPublisher = [string]$Settings.MicrosoftPublisherName
    foreach ($entry in @($Settings.DeniedMicrosoftBinaries)) {
        $binary = [string]$entry.BinaryName
        $fileName = if ($entry.ContainsKey('FileName') -and -not [string]::IsNullOrWhiteSpace([string]$entry.FileName)) { [string]$entry.FileName } else { $binary }
        $collections = @($entry.Collections) -join ', '
        $files = @(Find-UdlDenyListFile -Settings $Settings -Folders $folders -FileName $fileName)
        if ($files.Count -eq 0) {
            [pscustomobject]@{ Voce = $binary; Raccolta = $collections; Esito = (Get-UdlStatus -Name 'Absent'); File = ''; Letto = ''; Dettaglio = (Get-UdlAppLockerMessage -Key 'DenyListAbsent' -Arguments $fileName) }
            continue
        }
        foreach ($file in $files) {
            $problems = [System.Collections.Generic.List[string]]::new()
            $read = ''
            try {
                $info = Get-UdlAppLockerFileInformation -Path $file
                if (-not $info.Signed) {
                    $problems.Add((Get-UdlAppLockerMessage -Key 'DenyListUnsigned'))
                }
                else {
                    $read = "$($info.PublisherName) | $($info.BinaryName)"
                    if (-not [string]::Equals($info.PublisherName, $expectedPublisher, [System.StringComparison]::OrdinalIgnoreCase)) {
                        $problems.Add((Get-UdlAppLockerMessage -Key 'DenyListPublisherMismatch' -Arguments $info.PublisherName, $expectedPublisher))
                    }
                    if (-not [string]::Equals($info.BinaryName, $binary, [System.StringComparison]::OrdinalIgnoreCase)) {
                        $problems.Add((Get-UdlAppLockerMessage -Key 'DenyListBinaryMismatch' -Arguments $info.BinaryName, $binary))
                    }
                }
            }
            catch {
                $problems.Add((Get-UdlAppLockerMessage -Key 'DenyListUnreadable' -Arguments $_.Exception.Message))
            }
            $status = if ($problems.Count -eq 0) { 'Ok' } else { 'Ko' }
            [pscustomobject]@{ Voce = $binary; Raccolta = $collections; Esito = (Get-UdlStatus -Name $status); File = $file; Letto = $read; Dettaglio = ($problems -join '; ') }
        }
    }
}

# --- Rapporto degli eventi AppLocker (Get-UnderdomeAppLockerReport.ps1) ---------------------------------------------------

function Get-UdlAppLockerEvent {
    <#
    .SYNOPSIS
      Eventi AppLocker del periodo (registri e Id di UnderdomeAppLocker.psd1). Sola lettura. Registri vuoti o assenti
      non sono un errore.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][hashtable]$Settings,
        [Parameter(Mandatory)][datetime]$Since,
        [Parameter(Mandatory)][datetime]$Until
    )
    $ids = [int[]]@($Settings.EventIds.Keys | ForEach-Object { [int]$_ } | Sort-Object)
    foreach ($log in $Settings.EventLogs) {
        try {
            Get-WinEvent -FilterHashtable @{ LogName = $log; Id = $ids; StartTime = $Since; EndTime = $Until } -ErrorAction Stop
        }
        catch {
            $errorId = [string]$_.FullyQualifiedErrorId
            if ($errorId -like 'NoMatchingEventsFound*' -or $errorId -like 'NoMatchingLogsFound*') {
                Write-Verbose "${log}: nessun evento ($errorId)."
                continue
            }
            throw
        }
    }
}

function ConvertFrom-UdlAppLockerEvent {
    <#
    .SYNOPSIS
      Campi utili di un evento AppLocker (dal suo XML): Id, ora, raccolta, percorso, editore, prodotto, file, versione,
      SID dell'utente.
    .DESCRIPTION
      DA VERIFICARE SUL PC PILOTA: nomi dei campi degli eventi dei pacchetti (8021, 8022); se manca il percorso si usa il
      prodotto del nome binario completo (Fqbn).
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory)][object]$EventRecord)
    $document = [xml]$EventRecord.ToXml()
    $data = @{}
    foreach ($node in @($document.SelectNodes("//*[local-name()='UserData']/*/*"))) {
        $data[$node.LocalName] = [string]$node.InnerText
    }
    $pick = {
        param([string[]]$Names)
        foreach ($candidate in $Names) {
            if ($data.ContainsKey($candidate) -and -not [string]::IsNullOrWhiteSpace($data[$candidate]) -and $data[$candidate] -ne '-') {
                return $data[$candidate]
            }
        }
        ''
    }
    $id = [int]$EventRecord.Id
    $collection = & $pick @('PolicyName', 'PolicyNameBuffer')
    if ([string]::IsNullOrEmpty($collection)) {
        $collection = switch ($id) { { $_ -in 8003, 8004 } { 'EXE/DLL' } { $_ -in 8006, 8007 } { 'MSI/SCRIPT' } default { 'APPX' } }
    }
    $userSid = & $pick @('TargetUser')
    if ([string]::IsNullOrEmpty($userSid)) {
        $security = $document.SelectSingleNode("//*[local-name()='System']/*[local-name()='Security']")
        $userSid = if ($null -ne $security) { [string]$security.GetAttribute('UserID') } else { '' }
    }
    $fqbn = & $pick @('Fqbn', 'FqbnBuffer')
    $parts = [string[]]@(if (-not [string]::IsNullOrEmpty($fqbn)) { $fqbn.Split('\') })
    $path = & $pick @('FilePath', 'FilePathBuffer', 'PackageFullName', 'Package', 'PackageName')
    if ([string]::IsNullOrEmpty($path) -and $parts.Count -ge 2) {
        $path = $parts[1]
    }
    [pscustomobject]@{
        EventId    = $id
        Time       = [datetime]$EventRecord.TimeCreated
        Collection = $collection
        Path       = $path
        Publisher  = if ($parts.Count -ge 1) { $parts[0] } else { '' }
        Product    = if ($parts.Count -ge 2) { $parts[1] } else { '' }
        Binary     = if ($parts.Count -ge 3) { $parts[2] } else { '' }
        Version    = if ($parts.Count -ge 4) { $parts[3] } else { '' }
        UserSid    = $userSid
    }
}

function Resolve-UdlAccountName {
    <#
    .SYNOPSIS
      'NOME (SID)' per un SID, o il SID da solo se non si traduce.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Sid)
    if ($Sid -notmatch '^S-1-[0-9-]+$') {
        return $Sid
    }
    try {
        $account = [System.Security.Principal.SecurityIdentifier]::new($Sid).Translate([System.Security.Principal.NTAccount]).Value
        "$account ($Sid)"
    }
    catch {
        $Sid
    }
}

function Get-UdlAppLockerSuggestion {
    <#
    .SYNOPSIS
      Suggerimento per correggere UnderdomeAppLocker.psd1 da una riga del rapporto (testi nel psd1, NF-10).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][AllowEmptyString()][string]$Path,
        [Parameter(Mandatory)][AllowEmptyString()][string]$Publisher
    )
    $clientFolder = $Path -match '(?i)(^%OSDRIVE%\\USERS\\|\\USERS\\|\\APPDATA\\|\\TEMP\\|%PROGRAMDATA%|\\PROGRAMDATA\\)'
    $signed = -not [string]::IsNullOrWhiteSpace($Publisher)
    $key = if ($clientFolder -and $signed) { 'SuggestClientFolderSigned' } elseif ($clientFolder) { 'SuggestClientFolderUnsigned' } elseif ($signed) { 'SuggestSigned' } else { 'SuggestUnsigned' }
    Get-UdlAppLockerMessage -Key $key
}

function Group-UdlAppLockerEvent {
    <#
    .SYNOPSIS
      Righe del rapporto: eventi raggruppati per raccolta, Id, percorso, editore e utente, con conteggio, prima e ultima
      volta, versioni viste e suggerimento. Ordinate per conteggio decrescente.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject[]])]
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Records,
        [Parameter(Mandatory)][hashtable]$Settings
    )
    $groups = [System.Collections.Generic.Dictionary[string, object]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $order = [System.Collections.Generic.List[string]]::new()
    foreach ($record in $Records) {
        $key = "$($record.Collection)|$($record.EventId)|$($record.Path)|$($record.Publisher)|$($record.UserSid)"
        if (-not $groups.ContainsKey($key)) {
            $groups[$key] = [pscustomobject]@{
                Record   = $record
                Hits     = 0
                First    = $record.Time
                Last     = $record.Time
                Versions = [System.Collections.Generic.SortedSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
            }
            $order.Add($key)
        }
        $group = $groups[$key]
        $group.Hits++
        if ($record.Time -lt $group.First) { $group.First = $record.Time }
        if ($record.Time -gt $group.Last) { $group.Last = $record.Time }
        if (-not [string]::IsNullOrEmpty($record.Version)) { $null = $group.Versions.Add($record.Version) }
    }
    $format = 'yyyy-MM-dd HH:mm:ss'
    $culture = [System.Globalization.CultureInfo]::InvariantCulture
    $rows = foreach ($key in $order) {
        $group = $groups[$key]
        $record = $group.Record
        $outcome = if ($Settings.EventIds.ContainsKey([string]$record.EventId)) { [string]$Settings.EventIds[[string]$record.EventId] } else { '' }
        [pscustomobject][ordered]@{
            Raccolta     = $record.Collection
            Evento       = $record.EventId
            Esito        = $outcome
            Percorso     = $record.Path
            Editore      = $record.Publisher
            Prodotto     = $record.Product
            File         = $record.Binary
            Versioni     = @($group.Versions) -join ', '
            Utente       = Resolve-UdlAccountName -Sid $record.UserSid
            Conteggio    = $group.Hits
            Primo        = $group.First.ToString($format, $culture)
            Ultimo       = $group.Last.ToString($format, $culture)
            Suggerimento = Get-UdlAppLockerSuggestion -Path $record.Path -Publisher $record.Publisher
        }
    }
    @($rows | Sort-Object -Property @{ Expression = 'Conteggio'; Descending = $true }, @{ Expression = 'Percorso'; Descending = $false })
}

Export-ModuleMember -Function @(
    'Get-UdlSetting', 'Get-UdlMessage', 'Get-UdlStatus'
    'Test-UdlIsAdministrator', 'Get-UdlInstalledSessionMode', 'Test-UdlDefaultHiveMounted', 'Assert-UdlPrerequisite'
    'Get-UdlClientUser', 'Test-UdlLocalGroupMember', 'Test-UdlClientUserIsAdministrator', 'New-UdlClientPassword'
    'Get-UdlLocalGroupSid', 'Get-UdlMaintainerMemberReport', 'Get-UdlMaintainerAdministrator', 'Get-UdlMaintainerPlan', 'Invoke-UdlMaintainerGroupStep', 'Get-UdlMaintainerReportRow'
    'Get-UdlUserProfile', 'Get-UdlWindowsEdition'
    'Initialize-UdlLsaInterop', 'Set-LsaDefaultPassword', 'Clear-LsaDefaultPassword', 'Test-LsaDefaultPassword'
    'ConvertTo-UdlProviderPath', 'Get-UdlRegistryValue', 'ConvertTo-UdlRegistryData', 'Set-UdlRegistryValue', 'Remove-UdlRegistryValue'
    'Get-UdlRegistryKeySddl', 'Set-UdlRegistryKeySddl', 'Invoke-UdlRegExe'
    'Get-UdlDefaultUserHivePath', 'Mount-UdlDefaultUserHive', 'Dismount-UdlDefaultUserHive'
    'ConvertTo-UdlEntry', 'Get-UdlWinlogonEntry', 'Get-UdlMachineEntry', 'Get-UdlDefaultUserEntry'
    'Test-UdlRegistryValueMatch', 'Format-UdlRegistryValue'
    'Get-UdlProgramDataFolder', 'Get-UdlBackupPath', 'New-UdlBackup', 'Read-UdlBackup', 'Get-UdlDirectoryProblem'
    'New-UdlProtectedDirectory', 'Save-UdlBackup', 'Get-UdlBackupKey', 'ConvertTo-UdlBackupData', 'ConvertFrom-UdlBackupData'
    'Add-UdlRegistryBackupEntry', 'Set-UdlDesiredRegistryValue', 'Invoke-UdlRegistryEntrySet'
    'Get-UdlPolicyKeySddl', 'Test-UdlPolicyKeySddl', 'Invoke-UdlPolicyKeyAclStep', 'Invoke-UdlDefaultUserStep'
    'Invoke-UdlClientAccountStep', 'Invoke-UdlAutoLogonStep', 'Invoke-UdlServiceStep'
    'Get-UdlAccountLockoutKey', 'Get-UdlAccountLockoutSetting', 'Format-UdlAccountLockout', 'ConvertFrom-UdlSeceditInf', 'ConvertTo-UdlSeceditInf'
    'Test-UdlAccountLockoutMatch', 'Invoke-UdlSeceditExe', 'New-UdlSeceditWorkFolder', 'Remove-UdlSeceditWorkFolder', 'Read-UdlAccountLockout'
    'Write-UdlAccountLockout', 'Invoke-UdlAccountLockoutStep', 'Get-UdlAccountLockoutReportRow', 'Restore-UdlAccountLockout'
    'Get-UdlUninstallDisplayName', 'Test-UdlAppPath', 'Get-UdlProgramFilesFolder', 'Get-UdlBrowserFinding', 'Write-UdlBrowserWarning', 'Write-UdlScancodeMapWarning', 'Write-UdlExistingProfileWarning'
    'New-UdlRestoreOutcome', 'Restore-UdlRegistryBackupEntry', 'Restore-UdlKeyAclBackupEntry', 'Restore-UdlServiceBackupEntry', 'Invoke-UdlRestoreItem', 'Invoke-UdlRestore', 'Invoke-UdlAutoLogonRemoval', 'Invoke-UdlClientUserRemoval', 'Invoke-UdlBackupArchive'
    'New-UdlReportRow', 'Get-UdlRegistryReportRow', 'Get-UdlLockdownReport'
    'Get-UdlAppLockerSetting', 'Get-UdlAppLockerMessage', 'Get-UdlAppLockerPathProblem', 'New-UdlAppLockerRuleId', 'Get-UdlAppLockerWindowsException'
    'Add-UdlAppLockerRule', 'Get-UdlAppLockerClientFolder', 'Assert-UdlAppLockerPublisher', 'Assert-UdlAppLockerDeniedBinary', 'Assert-UdlAppLockerSetting'
    'Test-UdlAppLockerGroupSid', 'New-UnderdomeAppLockerPolicyXml', 'Get-UdlAppLockerPolicyProblem', 'Get-UdlAppLockerDenyRuleProblem'
    'ConvertTo-UdlCanonicalXmlElement', 'ConvertTo-UdlAppLockerCanonical', 'Test-UdlAppLockerPolicyEqual', 'Complete-UdlAppLockerRestorePolicy'
    'Assert-UdlAppLockerEdition', 'Test-UdlAppLockerAvailable', 'Get-UdlLocalAppLockerPolicyXml', 'Set-UdlLocalAppLockerPolicy', 'Invoke-UdlScExe', 'ConvertTo-UdlScStartType'
    'Get-UdlAppIdService', 'Get-UdlClientGroupSid', 'Get-UdlAppLockerFilePath', 'Read-UdlAppLockerBackup', 'Save-UdlAppLockerBackupOnce', 'Write-UdlLockdownFile'
    'Invoke-UdlAppLockerPolicyStep', 'Invoke-UdlAppIdServiceStep', 'Invoke-UdlAppLockerRestore', 'Invoke-UdlAppLockerBackupArchive'
    'ConvertFrom-UdlAppLockerPathVariable', 'Get-UdlDenyListSearchFolder', 'Find-UdlDenyListFile', 'Get-UdlAppLockerFileInformation', 'Get-UdlDenyListReport'
    'Get-UdlAppLockerEvent', 'ConvertFrom-UdlAppLockerEvent', 'Resolve-UdlAccountName', 'Get-UdlAppLockerSuggestion', 'Group-UdlAppLockerEvent'
)
