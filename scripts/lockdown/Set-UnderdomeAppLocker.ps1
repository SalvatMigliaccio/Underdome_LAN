#Requires -Version 7.4
<#
.SYNOPSIS
  Applica il criterio AppLocker del cliente in modalità Audit o Applica (piani 073 e 079; SC-02, SC-03, SC-04, SC-05, SC-12).
.DESCRIPTION
  SOLO PC PILOTA, da PowerShell 7 avviato come amministratore, dopo Set-UnderdomeLockdown.ps1 (piano 072), seguendo
  docs/guides/pilot-m6-lockdown.md, paragrafo 3. Non eseguire mai sul PC di sviluppo (regola 6 di CLAUDE.md): lì si
  prova solo con Pester e Mock.

  Prima di qualunque modifica: i controlli del piano 072 (amministratore, -ConfirmComputerName uguale al nome del
  computer, servizio Underdome.Agent installato, Agent:SessionMode = Wts); edizione di Windows che applica AppLocker
  (su Home, EditionID Core*, si ferma); modulo AppLocker disponibile; servizio AppIDSvc presente; gruppo dei clienti
  UnderdomeClients esistente (il suo SID si legge sul momento); dati di UnderdomeAppLocker.psd1 (percorsi, editori,
  divieti per editore); gruppo dei manutentori (piano 079): ogni utente di -MaintainerUserName è un utente locale membro
  di Administrators e non è il cliente, il cliente non è nel gruppo, con -Mode Enforce il gruppo (dopo le aggiunte)
  contiene almeno un amministratore locale abilitato.

  Passi (ognuno con ShouldProcess; con -WhatIf non cambia nulla):
    1. gruppo locale UnderdomeMaintainers creato se manca, con gli utenti di -MaintainerUserName (piano 079, I-5): riceve
       le regole "tutto" come Administrators, ma vale anche senza elevazione. Se il gruppo non esiste ancora (-WhatIf o
       creazione non confermata) lo script si ferma qui: il criterio ha bisogno del SID del gruppo;
    2. criterio generato e convalidato (Administrators e manutentori: tutto; clienti: elenco consentito e divieti per
       editore Microsoft, piano 079, I-4); se diverso da quello locale: backup del criterio precedente e del tipo d'avvio
       di AppIDSvc in %ProgramData%\Underdome\Lockdown\applocker-backup.json (solo la prima volta), XML in
       applocker-policy.xml, poi Set-AppLockerPolicy -XmlPolicy senza -Merge (sostituisce il criterio locale);
    3. AppIDSvc con avvio automatico (sc.exe config) e avviato.
  Rollback: Remove-UnderdomeAppLocker.ps1 (il gruppo dei manutentori resta).
.PARAMETER ConfirmComputerName
  Nome di questo computer, obbligatorio: lo script si ferma se non coincide.
.PARAMETER Mode
  Audit (AuditOnly: nulla viene bloccato, gli eventi 8003/8006/8021 dicono cosa lo sarebbe) oppure Enforce (Enabled).
  Prima Audit, poi Enforce (Q128 = A).
.PARAMETER MaintainerUserName
  Utenti locali amministratori da aggiungere al gruppo UnderdomeMaintainers (di solito l'account del gestore), alla prima
  esecuzione. Facoltativo: chi è già nel gruppo resta.
.PARAMETER InstallRoot
  Cartella d'installazione di shell e segnaposto (predefinita: %ProgramFiles%\Underdome).
.EXAMPLE
  ./Set-UnderdomeAppLocker.ps1 -ConfirmComputerName $env:COMPUTERNAME -Mode Audit -MaintainerUserName Gestore -WhatIf
.EXAMPLE
  ./Set-UnderdomeAppLocker.ps1 -ConfirmComputerName POSTAZIONE01 -Mode Enforce
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$ConfirmComputerName,
    [Parameter(Mandatory)][ValidateSet('Audit', 'Enforce')][string]$Mode,
    [ValidatePattern('^[^\\/"\[\]:;|=,+*?<>@]{1,20}$')][string[]]$MaintainerUserName = @(),
    [ValidateNotNullOrEmpty()][string]$InstallRoot = (Join-Path -Path $env:ProgramFiles -ChildPath 'Underdome')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module -Name (Join-Path -Path $PSScriptRoot -ChildPath 'UnderdomeLockdown.psm1') -ErrorAction Stop

# --- Controlli iniziali (sola lettura): errore prima di qualunque modifica ------------------------------------------

$settings = Get-UdlSetting
$appLocker = Get-UdlAppLockerSetting
$root = Assert-UdlPrerequisite -Settings $settings -ConfirmComputerName $ConfirmComputerName -InstallRoot $InstallRoot
$edition = Assert-UdlAppLockerEdition -Settings $appLocker
if (-not (Test-UdlAppLockerAvailable)) {
    throw (Get-UdlAppLockerMessage -Key 'AppLockerUnavailable')
}
$service = Get-UdlAppIdService -Settings $appLocker
if ($null -eq $service) {
    throw (Get-UdlAppLockerMessage -Key 'ServiceMissing' -Arguments $appLocker.AppIdServiceName)
}
$clientGroupSid = Get-UdlClientGroupSid -Settings $settings
if ([string]::IsNullOrEmpty($clientGroupSid)) {
    throw (Get-UdlAppLockerMessage -Key 'ClientGroupMissing' -Arguments $settings.ClientGroupName)
}
$null = Assert-UdlAppLockerSetting -Settings $appLocker -InstallRoot $root
$maintainerPlan = Get-UdlMaintainerPlan -Settings $settings -MaintainerUserName $MaintainerUserName -Mode $Mode
# Un backup illeggibile ferma lo script prima di qualunque modifica.
$null = Read-UdlAppLockerBackup -Path (Get-UdlAppLockerFilePath -Settings $settings -AppLockerSettings $appLocker -File 'BackupFile')
$currentPolicy = Get-UdlLocalAppLockerPolicyXml
$initialStartType = [string]$service.StartType
Write-Information (Get-UdlMessage -Key 'WindowsEdition' -Arguments $edition) -InformationAction Continue
if (@($appLocker.LibraryFolders).Count -eq 0) {
    Write-Warning (Get-UdlAppLockerMessage -Key 'LibraryFoldersEmpty')
}

# --- 1. Gruppo dei manutentori (SC-02, piano 079) ---------------------------------------------------------------------

$maintainerGroupSid = Invoke-UdlMaintainerGroupStep -Cmdlet $PSCmdlet -Settings $settings -Plan $maintainerPlan
if ([string]::IsNullOrEmpty($maintainerGroupSid)) {
    Write-Warning (Get-UdlMessage -Key 'MaintainerGroupPending' -Arguments $maintainerPlan.GroupName)
    return
}

# --- 2. Criterio AppLocker locale (SC-03, SC-04, SC-05, SC-12) --------------------------------------------------------

$policyXml = New-UnderdomeAppLockerPolicyXml -Settings $appLocker -ClientGroupSid $clientGroupSid -MaintainerGroupSid $maintainerGroupSid -Mode $Mode -InstallRoot $root
$problems = @(Get-UdlAppLockerPolicyProblem -Xml $policyXml -Mode $Mode -ClientGroupSid $clientGroupSid -MaintainerGroupSid $maintainerGroupSid -Settings $appLocker)
if ($problems.Count -gt 0) {
    throw (Get-UdlAppLockerMessage -Key 'PolicyInvalid' -Arguments ($problems -join '; '))
}
$null = Invoke-UdlAppLockerPolicyStep -Cmdlet $PSCmdlet -Settings $settings -AppLockerSettings $appLocker -PolicyXml $policyXml -Mode $Mode `
    -CurrentPolicyXml $currentPolicy -AppIdStartType $initialStartType

# --- 3. Servizio Identità applicazione (AppIDSvc) automatico e avviato ------------------------------------------------

$null = Invoke-UdlAppIdServiceStep -Cmdlet $PSCmdlet -Settings $settings -AppLockerSettings $appLocker -CurrentPolicyXml $currentPolicy `
    -AppIdStartType $initialStartType

$next = if ($Mode -eq 'Enforce') { 'NextStepEnforce' } else { 'NextStepAudit' }
Write-Information (Get-UdlAppLockerMessage -Key $next) -InformationAction Continue
