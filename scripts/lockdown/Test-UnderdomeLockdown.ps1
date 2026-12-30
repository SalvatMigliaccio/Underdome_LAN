#Requires -Version 7.4
<#
.SYNOPSIS
  Verifica in sola lettura il lockdown della postazione: tabella OK/KO per voce con il requisito (piano 072).
.DESCRIPTION
  SOLO PC PILOTA, da PowerShell 7 avviato come amministratore (serve per montare l'hive del profilo predefinito e
  per controllare la presenza del segreto LSA, mai il suo valore). Non modifica nulla: l'hive predefinito si monta
  temporaneamente e si smonta sempre; con -WhatIf non si monta e le voci del cliente risultano NON VERIFICATO.

  Controlla: utente cliente (esiste, non amministratore, in Users e UnderdomeClients), gruppo UnderdomeMaintainers del
  piano 079 (esiste, almeno un amministratore locale abilitato, nessun membro che non sia un utente locale abilitato e
  amministratore, cliente non membro; KO finché non si esegue
  Set-UnderdomeAppLocker.ps1 -MaintainerUserName), segreto LSA e valori di
  Winlogon, voci di macchina (comprese schermata di accesso ed esecuzione automatica del piano 080) e Scancode Map,
  soglia di blocco degli account (piano 080: secedit /export in una cartella temporanea della cartella del backup,
  cancellata subito; con -WhatIf NON VERIFICATO), segnaposto della shell, voci e ACL dell'hive predefinito, WebClient,
  browser installati (Edge e Internet Explorer: AVVISO finché il piano 073 non li blocca con AppLocker).
  Codice di uscita 1 se almeno una voce è KO, altrimenti 0.

  Per protezione verifica comunque amministratore, servizio dell'agente e Agent:SessionMode = Wts (non chiede
  -ConfirmComputerName perché non modifica nulla).
.PARAMETER ClientUserName
  Utente del cliente. Predefinito: ClientUserName di UnderdomeLockdown.psd1.
.PARAMETER InstallRoot
  Cartella d'installazione (predefinita: %ProgramFiles%\Underdome).
.EXAMPLE
  ./Test-UnderdomeLockdown.ps1 | Format-Table -AutoSize -Wrap
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'ShouldProcess si usa nel modulo (Get-UdlLockdownReport) per il solo montaggio temporaneo dell''hive e per la lettura temporanea con secedit.')]
[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidatePattern('^$|^[^\\/"\[\]:;|=,+*?<>@]{1,20}$')][string]$ClientUserName = '',
    [ValidateNotNullOrEmpty()][string]$InstallRoot = (Join-Path -Path $env:ProgramFiles -ChildPath 'Underdome')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module -Name (Join-Path -Path $PSScriptRoot -ChildPath 'UnderdomeLockdown.psm1') -ErrorAction Stop

$settings = Get-UdlSetting
if ([string]::IsNullOrEmpty($ClientUserName)) {
    $ClientUserName = $settings.ClientUserName
}
$root = Assert-UdlPrerequisite -Settings $settings -InstallRoot $InstallRoot -SkipComputerName

$rows = @(Get-UdlLockdownReport -Cmdlet $PSCmdlet -Settings $settings -ClientUserName $ClientUserName -InstallRoot $root)
$rows
$failed = @($rows | Where-Object { $_.Esito -eq (Get-UdlStatus -Name 'Ko') }).Count
Write-Information "KO: $failed su $($rows.Count) voci." -InformationAction Continue
if ($failed -gt 0) {
    exit 1
}
exit 0
