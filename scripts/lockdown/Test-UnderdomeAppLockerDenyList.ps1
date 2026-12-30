#Requires -Version 7.4
<#
.SYNOPSIS
  Verifica in sola lettura i nomi dei divieti per editore di UnderdomeAppLocker.psd1 (piano 079, par. 5.3; I-4; D-15).
.DESCRIPTION
  SOLO PC PILOTA, da PowerShell 7 avviato come amministratore, prima dell'Audit (guida docs/guides/pilot-m6-lockdown.md,
  paragrafo 3.1). Non modifica nulla: nessun criterio, gruppo, servizio o file.

  Per ogni voce di DeniedMicrosoftBinaries cerca i file con quel nome (FileName se indicato, altrimenti BinaryName) nelle
  cartelle di DenyListSearchFolders (Windows, System32, SysWOW64, Microsoft.NET\Framework*\v*, PowerShell 7, dotnet, Edge,
  Internet Explorer) e nei percorsi di DeniedWindowsToolPaths; per ciascun file legge editore e nome binario originale
  con Get-AppLockerFileInformation e li confronta con MicrosoftPublisherName e BinaryName.
  Tabella Voce, Raccolta, Esito, File, Letto, Dettaglio: OK (uguali), KO (editore o nome diversi, o file non firmato:
  la regola Deny non lo colpirebbe; nella colonna Letto il valore da riportare nel psd1), ASSENTE (nessun file: normale
  per gli strumenti non installati). Codice di uscita 1 con almeno un KO, altrimenti 0.

  Controlli iniziali come Test-UnderdomeLockdown.ps1 (amministratore, servizio dell'agente, Agent:SessionMode = Wts) e
  modulo AppLocker disponibile.
.PARAMETER InstallRoot
  Cartella d'installazione (predefinita: %ProgramFiles%\Underdome), per i controlli iniziali.
.EXAMPLE
  ./Test-UnderdomeAppLockerDenyList.ps1 | Where-Object Esito -ne 'ASSENTE' | Format-Table -AutoSize -Wrap
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'Script di sola lettura: SupportsShouldProcess solo per la convenzione della cartella (D-15).')]
[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateNotNullOrEmpty()][string]$InstallRoot = (Join-Path -Path $env:ProgramFiles -ChildPath 'Underdome')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module -Name (Join-Path -Path $PSScriptRoot -ChildPath 'UnderdomeLockdown.psm1') -ErrorAction Stop

$settings = Get-UdlSetting
$appLocker = Get-UdlAppLockerSetting
$null = Assert-UdlPrerequisite -Settings $settings -InstallRoot $InstallRoot -SkipComputerName
if (-not (Test-UdlAppLockerAvailable)) {
    throw (Get-UdlAppLockerMessage -Key 'AppLockerUnavailable')
}
Assert-UdlAppLockerDeniedBinary -Settings $appLocker

$rows = @(Get-UdlDenyListReport -Settings $appLocker)
$rows
$count = { param($name) @($rows | Where-Object { $_.Esito -eq (Get-UdlStatus -Name $name) }).Count }
$failed = & $count 'Ko'
Write-Information (Get-UdlAppLockerMessage -Key 'DenyListSummary' -Arguments (& $count 'Ok'), $failed, (& $count 'Absent')) -InformationAction Continue
if ($failed -gt 0) {
    exit 1
}
exit 0
