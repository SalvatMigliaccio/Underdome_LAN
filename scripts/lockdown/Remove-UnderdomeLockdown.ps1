#Requires -Version 7.4
<#
.SYNOPSIS
  Annulla il lockdown della postazione ripristinando i valori salvati da Set-UnderdomeLockdown.ps1 (piano 072, NF-08).
.DESCRIPTION
  SOLO PC PILOTA, da PowerShell 7 avviato come amministratore. Non eseguire mai sul PC di sviluppo (regola 6 di
  CLAUDE.md): lì si prova solo con Pester e Mock. Stessi controlli iniziali di Set-UnderdomeLockdown.ps1.

  Passi, ognuno confermato con ShouldProcess (con -WhatIf non cambia nulla):
    1. per ogni voce di %ProgramData%\Underdome\Lockdown\backup.json: valore precedente ripristinato, oppure voce
       eliminata se prima non c'era (HKLM, Scancode Map compresa, e hive del profilo predefinito: shell e criteri);
       ACL precedenti delle chiavi dei criteri; tipo d'avvio precedente di WebClient; soglia di blocco degli account
       precedente (secedit, piano 080);
    2. AutoAdminLogon = 0 e segreto LSA DefaultPassword cancellato;
    3. con -RemoveClientUser: profilo del cliente (Win32_UserProfile) e utente eliminati. Senza, utente e gruppo restano;
    4. backup archiviato (backup-<data>.json) solo se tutte le voci dei passi 1 e 2 sono state ripristinate (piano 080,
       M-4): un nuovo Set- riparte dallo stato ripristinato. Se una voce non si ripristina (errore, oppure rifiutata con
       -Confirm) il backup resta al suo posto, gli avvisi elencano le voci (chiavi, mai valori) e lo script termina con un
       errore: corretta la causa, una nuova esecuzione ripristina solo ciò che manca. Con -WhatIf non archivia nulla.
  Serve un riavvio alla fine. Il valore in chiaro DefaultPassword eventualmente presente prima del lockdown non si
  ripristina (non è mai stato salvato).
.PARAMETER ConfirmComputerName
  Nome di questo computer, obbligatorio.
.PARAMETER ClientUserName
  Utente del cliente. Predefinito: ClientUserName di UnderdomeLockdown.psd1.
.PARAMETER InstallRoot
  Cartella d'installazione (predefinita: %ProgramFiles%\Underdome).
.PARAMETER RemoveClientUser
  Elimina anche il profilo e l'utente del cliente (il gruppo resta).
.EXAMPLE
  ./Remove-UnderdomeLockdown.ps1 -ConfirmComputerName $env:COMPUTERNAME -WhatIf
.EXAMPLE
  ./Remove-UnderdomeLockdown.ps1 -ConfirmComputerName POSTAZIONE01 -RemoveClientUser
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$ConfirmComputerName,
    [ValidatePattern('^$|^[^\\/"\[\]:;|=,+*?<>@]{1,20}$')][string]$ClientUserName = '',
    [ValidateNotNullOrEmpty()][string]$InstallRoot = (Join-Path -Path $env:ProgramFiles -ChildPath 'Underdome'),
    [switch]$RemoveClientUser
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module -Name (Join-Path -Path $PSScriptRoot -ChildPath 'UnderdomeLockdown.psm1') -ErrorAction Stop

# --- Controlli iniziali (sola lettura) -----------------------------------------------------------------------------

$settings = Get-UdlSetting
if ([string]::IsNullOrEmpty($ClientUserName)) {
    $ClientUserName = $settings.ClientUserName
}
$null = Assert-UdlPrerequisite -Settings $settings -ConfirmComputerName $ConfirmComputerName -InstallRoot $InstallRoot
$backupPath = Get-UdlBackupPath -Settings $settings
if (-not (Test-Path -LiteralPath $backupPath -PathType Leaf)) {
    throw (Get-UdlMessage -Key 'BackupMissing' -Arguments $backupPath)
}
$backup = Read-UdlBackup -Path $backupPath

# --- 1. Valori, ACL e servizi dal backup (NF-08) ---------------------------------------------------------------------

$outcomes = @(Invoke-UdlRestore -Cmdlet $PSCmdlet -Settings $settings -Backup $backup)

# --- 2. Accesso automatico disattivato e segreto LSA cancellato ------------------------------------------------------

$outcomes += @(Invoke-UdlAutoLogonRemoval -Cmdlet $PSCmdlet -Settings $settings)

# --- 3. Utente e profilo (solo con -RemoveClientUser) -----------------------------------------------------------------

if ($RemoveClientUser) {
    Invoke-UdlClientUserRemoval -Cmdlet $PSCmdlet -Name $ClientUserName
}
else {
    $null = Write-UdlExistingProfileWarning -Name $ClientUserName -MessageKey 'ProfileStillPresent'
}

# --- 4. Backup archiviato solo dopo un ripristino completo (piano 080, M-4; NF-08) ---------------------------------------

$pending = @($outcomes | Where-Object { $_.Outcome -ne 'Restored' })
if ($pending.Count -eq 0) {
    Invoke-UdlBackupArchive -Cmdlet $PSCmdlet -Path $backupPath
    Write-Information (Get-UdlMessage -Key 'RemoveRestartRequired') -InformationAction Continue
}
elseif ($WhatIfPreference) {
    Write-Information (Get-UdlMessage -Key 'RestoreWhatIf') -InformationAction Continue
}
else {
    $list = @($pending | ForEach-Object { "$($_.Key) [$($_.Outcome)]" }) -join '; '
    throw (Get-UdlMessage -Key 'RestoreIncomplete' -Arguments $pending.Count, $list, $backupPath)
}
