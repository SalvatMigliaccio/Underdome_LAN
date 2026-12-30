#Requires -Version 7.4
<#
.SYNOPSIS
  Rapporto degli eventi AppLocker di un periodo, raggruppati per percorso, editore, utente e raccolta, in un file CSV:
  base per correggere UnderdomeAppLocker.psd1 dopo l'Audit (piano 073, par. 5.5; SC-03).
.DESCRIPTION
  SOLO PC PILOTA, da PowerShell 7 avviato come amministratore. Legge i registri Microsoft-Windows-AppLocker/*
  (eventi 8003/8004 EXE e DLL, 8006/8007 script e MSI, 8021/8022 pacchetti) e non modifica né criteri né registri.
  Scrive solo il CSV (con ShouldProcess). Controlli iniziali come Test-UnderdomeLockdown.ps1: amministratore, servizio
  dell'agente installato, Agent:SessionMode = Wts (così non gira sul PC di sviluppo).

  Colonne: Raccolta, Evento, Esito (Audit = sarebbe stato bloccato, Bloccato), Percorso, Editore, Prodotto, File,
  Versioni, Utente, Conteggio, Primo, Ultimo, Suggerimento. Separatore ';' e UTF-8 con BOM (si apre con Excel in
  italiano). Restituisce anche le righe.

  Regola per le correzioni: mai una regola per percorso su cartelle del profilo, di ProgramData o temporanee; per gli
  eseguibili firmati in cartelle scrivibili, regola per editore.
.PARAMETER Since
  Inizio del periodo (ora locale), per esempio l'ora in cui si è applicata la modalità Audit.
.PARAMETER Until
  Fine del periodo (predefinita: adesso).
.PARAMETER OutputPath
  Cartella in cui scrivere applocker-report-<data>.csv (creata se manca).
.PARAMETER InstallRoot
  Cartella d'installazione (predefinita: %ProgramFiles%\Underdome), per i controlli iniziali.
.EXAMPLE
  ./Get-UnderdomeAppLockerReport.ps1 -Since (Get-Date).AddHours(-6) -OutputPath C:\Collaudo
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][datetime]$Since,
    [datetime]$Until = (Get-Date),
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$OutputPath,
    [ValidateNotNullOrEmpty()][string]$InstallRoot = (Join-Path -Path $env:ProgramFiles -ChildPath 'Underdome')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module -Name (Join-Path -Path $PSScriptRoot -ChildPath 'UnderdomeLockdown.psm1') -ErrorAction Stop

# --- Controlli iniziali (sola lettura) -----------------------------------------------------------------------------

$settings = Get-UdlSetting
$appLocker = Get-UdlAppLockerSetting
$null = Assert-UdlPrerequisite -Settings $settings -InstallRoot $InstallRoot -SkipComputerName
if ($Since -gt (Get-Date)) {
    throw (Get-UdlAppLockerMessage -Key 'ReportSinceFuture' -Arguments $Since)
}
if (-not [System.IO.Path]::IsPathFullyQualified($OutputPath)) {
    throw (Get-UdlAppLockerMessage -Key 'OutputFolderUnsafe' -Arguments $OutputPath, 'percorso non assoluto')
}
if (Test-Path -LiteralPath $OutputPath -PathType Leaf) {
    throw (Get-UdlAppLockerMessage -Key 'OutputFolderUnsafe' -Arguments $OutputPath, 'è un file')
}

# --- Eventi e righe raggruppate ------------------------------------------------------------------------------------

$records = @(Get-UdlAppLockerEvent -Settings $appLocker -Since $Since -Until $Until | ForEach-Object { ConvertFrom-UdlAppLockerEvent -EventRecord $_ })
if ($records.Count -eq 0) {
    Write-Warning (Get-UdlAppLockerMessage -Key 'ReportNoEvents' -Arguments $Since)
}
$rows = @(Group-UdlAppLockerEvent -Records $records -Settings $appLocker)

# --- File CSV ------------------------------------------------------------------------------------------------------

$stamp = (Get-Date).ToString('yyyyMMdd-HHmmss', [System.Globalization.CultureInfo]::InvariantCulture)
$file = Join-Path -Path $OutputPath -ChildPath "$($appLocker.ReportFilePrefix)-$stamp.csv"
if ($PSCmdlet.ShouldProcess($file, "Scrittura del rapporto AppLocker ($($rows.Count) righe da $($records.Count) eventi)")) {
    if (-not (Test-Path -LiteralPath $OutputPath -PathType Container)) {
        $null = New-Item -ItemType Directory -Path $OutputPath
    }
    if ($rows.Count -gt 0) {
        $rows | Export-Csv -LiteralPath $file -Delimiter $appLocker.ReportDelimiter -Encoding utf8BOM
    }
    else {
        # Solo l'intestazione: il file dice comunque che il periodo non ha eventi.
        $header = @('Raccolta', 'Evento', 'Esito', 'Percorso', 'Editore', 'Prodotto', 'File', 'Versioni', 'Utente', 'Conteggio', 'Primo', 'Ultimo', 'Suggerimento') -join $appLocker.ReportDelimiter
        Set-Content -LiteralPath $file -Value $header -Encoding utf8BOM
    }
    Write-Information (Get-UdlAppLockerMessage -Key 'ReportWritten' -Arguments $rows.Count, $records.Count, $file) -InformationAction Continue
}
$rows
