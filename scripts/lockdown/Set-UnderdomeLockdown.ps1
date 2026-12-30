#Requires -Version 7.4
<#
.SYNOPSIS
  Applica il lockdown della postazione: utente cliente, accesso automatico, shell di Winlogon, criteri e registro per
  le scorciatoie, tasti Windows, WebClient, controllo dei browser (piano 072; SC-01, AG-06, AG-13, SC-12).
.DESCRIPTION
  SOLO PC PILOTA, da PowerShell 7 avviato come amministratore, seguendo docs/guides/pilot-m6-lockdown.md.
  Non eseguire mai sul PC di sviluppo (regola 6 di CLAUDE.md): lì si prova solo con Pester e Mock.

  Prima di qualunque modifica: amministratore, -ConfirmComputerName uguale al nome del computer, servizio
  Underdome.Agent installato, Agent:SessionMode = Wts, hive predefinito non montato, utente cliente (se esiste) non
  amministratore, segnaposto Underdome.SessionHost.exe presente, AccountLockout del psd1 valido.

  Passi idempotenti (cambia solo ciò che è diverso; ogni modifica passa da ShouldProcess; con -WhatIf non cambia
  nulla). Prima di cambiare un valore la prima volta ne salva il precedente in %ProgramData%\Underdome\Lockdown\backup.json:
    1. gruppo UnderdomeClients; utente cliente standard con password casuale mai mostrata (SC-01);
    2. accesso automatico: password nel segreto LSA, AutoAdminLogon e ForceAutoLogon (Q120 = A, AG-05);
    3. shell dell'utente cliente = segnaposto, nell'hive del profilo predefinito (AG-06, Q112/Q121 = A);
    4. criteri e registro del piano 072, par. 5.4 (AG-13, SC-12, AG-05), ACL delle chiavi dei criteri, e del piano 080
       (schermata di accesso senza spegnimento né nomi utente, niente esecuzione automatica; AG-13, SC-02, SC-04);
    5. Scancode Map che annulla i tasti Windows (Q122 = A);
    5b. soglia di blocco degli account (piano 080, SC-02), letta e scritta solo con secedit (area SECURITYPOLICY),
        solo se diversa; file temporanei nella cartella del backup, sempre cancellati;
    6. servizio WebClient disattivato e fermo;
    7. avviso per ogni browser installato (SC-12, Q124 = A), nessuna disinstallazione;
    8. avviso se il profilo del cliente esiste già.
  Serve un riavvio alla fine. Rollback: Remove-UnderdomeLockdown.ps1.
.PARAMETER ConfirmComputerName
  Nome di questo computer, obbligatorio: lo script si ferma se non coincide (protezione contro l'esecuzione sul PC
  sbagliato).
.PARAMETER ClientUserName
  Utente del cliente. Predefinito: ClientUserName di UnderdomeLockdown.psd1.
.PARAMETER InstallRoot
  Cartella d'installazione di agente, shell e segnaposto (predefinita: %ProgramFiles%\Underdome).
.PARAMETER RotateClientPassword
  Genera una nuova password casuale per un utente cliente già esistente e la salva nel segreto LSA. Necessario la
  prima volta se l'utente è stato creato a mano (la sua password non è nota allo script).
.EXAMPLE
  ./Set-UnderdomeLockdown.ps1 -ConfirmComputerName $env:COMPUTERNAME -RotateClientPassword -WhatIf
.EXAMPLE
  ./Set-UnderdomeLockdown.ps1 -ConfirmComputerName POSTAZIONE01 -RotateClientPassword
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingPlainTextForPassword', 'RotateClientPassword', Justification = 'È un interruttore, non contiene una password.')]
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$ConfirmComputerName,
    # Nome SAM: niente caratteri vietati da Windows, al massimo 20 caratteri.
    [ValidatePattern('^$|^[^\\/"\[\]:;|=,+*?<>@]{1,20}$')][string]$ClientUserName = '',
    [ValidateNotNullOrEmpty()][string]$InstallRoot = (Join-Path -Path $env:ProgramFiles -ChildPath 'Underdome'),
    [switch]$RotateClientPassword
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module -Name (Join-Path -Path $PSScriptRoot -ChildPath 'UnderdomeLockdown.psm1') -ErrorAction Stop

# --- Controlli iniziali (sola lettura): errore prima di qualunque modifica ------------------------------------------

$settings = Get-UdlSetting
if ([string]::IsNullOrEmpty($ClientUserName)) {
    $ClientUserName = $settings.ClientUserName
}
$root = Assert-UdlPrerequisite -Settings $settings -ConfirmComputerName $ConfirmComputerName -InstallRoot $InstallRoot

$existingUser = Get-UdlClientUser -Name $ClientUserName
if ($null -ne $existingUser -and (Test-UdlClientUserIsAdministrator -Name $ClientUserName -Sid ([string]$existingUser.SID))) {
    throw (Get-UdlMessage -Key 'ClientUserIsAdmin' -Arguments $ClientUserName)
}
$sessionHost = Join-Path -Path $root -ChildPath $settings.SessionHostRelativePath
if (-not (Test-Path -LiteralPath $sessionHost -PathType Leaf)) {
    throw (Get-UdlMessage -Key 'SessionHostMissing' -Arguments $sessionHost)
}
$null = Get-UdlAccountLockoutSetting -Settings $settings
$backupPath = Get-UdlBackupPath -Settings $settings
$backup = Read-UdlBackup -Path $backupPath
Write-Information (Get-UdlMessage -Key 'WindowsEdition' -Arguments (Get-UdlWindowsEdition)) -InformationAction Continue

# --- 1. Gruppo e utente (SC-01) ------------------------------------------------------------------------------------

$clientPassword = Invoke-UdlClientAccountStep -Cmdlet $PSCmdlet -Settings $settings -Name $ClientUserName -RotatePassword:$RotateClientPassword

# --- 2. Accesso automatico (Q120 = A, AG-05) ------------------------------------------------------------------------

try {
    $null = Invoke-UdlAutoLogonStep -Cmdlet $PSCmdlet -Settings $settings -Name $ClientUserName -Password $clientPassword `
        -ExistingUser:($null -ne $existingUser) -Backup $backup -BackupPath $backupPath
}
finally {
    if ($null -ne $clientPassword) {
        $clientPassword.Dispose()
    }
    $clientPassword = $null
}

# --- 3-4. Shell e criteri del cliente nell'hive del profilo predefinito (AG-06, AG-13, Q121 = A) ---------------------

$defaultUserEntries = @(Get-UdlDefaultUserEntry -Settings $settings -SessionHostPath $sessionHost)
$null = Invoke-UdlDefaultUserStep -Cmdlet $PSCmdlet -Settings $settings -Entries $defaultUserEntries -Backup $backup -BackupPath $backupPath

# --- 4-5. Criteri di macchina e Scancode Map (AG-13, SC-12, AG-05, Q122 = A) -----------------------------------------

$machineEntries = @(Get-UdlMachineEntry -Settings $settings)
Write-UdlScancodeMapWarning -Settings $settings
$null = Invoke-UdlRegistryEntrySet -Cmdlet $PSCmdlet -Settings $settings -Entries $machineEntries -Backup $backup -BackupPath $backupPath

# --- 5b. Soglia di blocco degli account con secedit (piano 080, M-3; SC-02) ----------------------------------------------

$null = Invoke-UdlAccountLockoutStep -Cmdlet $PSCmdlet -Settings $settings -Backup $backup -BackupPath $backupPath

# --- 6. WebClient (SC-12) ----------------------------------------------------------------------------------------------

$null = Invoke-UdlServiceStep -Cmdlet $PSCmdlet -Settings $settings -Backup $backup -BackupPath $backupPath

# --- 7. Browser (SC-12, Q124 = A): solo avvisi -------------------------------------------------------------------------

$null = Write-UdlBrowserWarning -Settings $settings

# --- 8. Profilo esistente del cliente ------------------------------------------------------------------------------------

$null = Write-UdlExistingProfileWarning -Name $ClientUserName -MessageKey 'ExistingProfile'

Write-Information (Get-UdlMessage -Key 'RestartRequired') -InformationAction Continue
