#Requires -Version 7.4
<#
.SYNOPSIS
  Annulla il criterio AppLocker del piano 073: ripristina il criterio salvato da Set-UnderdomeAppLocker.ps1 (o un
  criterio vuoto) e il tipo d'avvio precedente di AppIDSvc (NF-08).
.DESCRIPTION
  SOLO PC PILOTA, da PowerShell 7 avviato come amministratore. Non eseguire mai sul PC di sviluppo (regola 6 di
  CLAUDE.md): lì si prova solo con Pester e Mock. Stessi controlli iniziali del piano 072 (amministratore,
  -ConfirmComputerName, servizio dell'agente, SessionMode = Wts) e modulo AppLocker disponibile.

  Passi, ognuno confermato con ShouldProcess (con -WhatIf non cambia nulla):
    1. criterio locale = quello di %ProgramData%\Underdome\Lockdown\applocker-backup.json, con le raccolte assenti
       impostate a NotConfigured senza regole (Set-AppLockerPolicy senza -Merge); senza backup: criterio vuoto e avviso;
    2. AppIDSvc al tipo d'avvio salvato nel backup (senza backup resta com'è);
    3. backup archiviato (applocker-backup-<data>.json): un nuovo Set- riparte dallo stato ripristinato.
  Il gruppo UnderdomeMaintainers (piano 079) e i suoi membri restano, come il gruppo dei clienti: lo script lo dice.
  Non serve un riavvio (DA VERIFICARE SUL PC PILOTA).
.PARAMETER ConfirmComputerName
  Nome di questo computer, obbligatorio.
.PARAMETER InstallRoot
  Cartella d'installazione (predefinita: %ProgramFiles%\Underdome).
.EXAMPLE
  ./Remove-UnderdomeAppLocker.ps1 -ConfirmComputerName $env:COMPUTERNAME -WhatIf
.EXAMPLE
  ./Remove-UnderdomeAppLocker.ps1 -ConfirmComputerName POSTAZIONE01
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$ConfirmComputerName,
    [ValidateNotNullOrEmpty()][string]$InstallRoot = (Join-Path -Path $env:ProgramFiles -ChildPath 'Underdome')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module -Name (Join-Path -Path $PSScriptRoot -ChildPath 'UnderdomeLockdown.psm1') -ErrorAction Stop

# --- Controlli iniziali (sola lettura) -----------------------------------------------------------------------------

$settings = Get-UdlSetting
$appLocker = Get-UdlAppLockerSetting
$null = Assert-UdlPrerequisite -Settings $settings -ConfirmComputerName $ConfirmComputerName -InstallRoot $InstallRoot
if (-not (Test-UdlAppLockerAvailable)) {
    throw (Get-UdlAppLockerMessage -Key 'AppLockerUnavailable')
}
$backupPath = Get-UdlAppLockerFilePath -Settings $settings -AppLockerSettings $appLocker -File 'BackupFile'
$backup = Read-UdlAppLockerBackup -Path $backupPath
if ($null -eq $backup) {
    Write-Warning (Get-UdlAppLockerMessage -Key 'BackupMissing' -Arguments $backupPath)
}
$currentPolicy = Get-UdlLocalAppLockerPolicyXml

# --- 1-2. Criterio e tipo d'avvio di AppIDSvc (NF-08) ------------------------------------------------------------------

$null = Invoke-UdlAppLockerRestore -Cmdlet $PSCmdlet -Settings $settings -AppLockerSettings $appLocker -Backup $backup -CurrentPolicyXml $currentPolicy

# --- 3. Backup archiviato ------------------------------------------------------------------------------------------------

if ($null -ne $backup) {
    Invoke-UdlAppLockerBackupArchive -Cmdlet $PSCmdlet -Path $backupPath
}

Write-Information (Get-UdlAppLockerMessage -Key 'Restored') -InformationAction Continue
Write-Information (Get-UdlMessage -Key 'MaintainerGroupKept' -Arguments $settings.MaintainerGroupName) -InformationAction Continue
