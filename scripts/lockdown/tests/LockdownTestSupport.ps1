#Requires -Version 7.4
<#
.SYNOPSIS
  Supporto ai test Pester di scripts/lockdown (piano 072): modulo importato, registro finto, Mock di tutto ciò che
  tocca il sistema.
.DESCRIPTION
  Caricato con il dot-sourcing dai file *.Tests.ps1 dentro BeforeAll. REGOLA 6 di CLAUDE.md: nessun registro, utente,
  gruppo, servizio, ACL o segreto LSA reale. Il registro è una tabella in memoria; le primitive vere (Set-ItemProperty,
  Remove-ItemProperty, Set-Acl, reg.exe, Get-CimInstance, Add-Type del segreto LSA) sono sostituite da Mock che
  falliscono se qualcuno arrivasse a chiamarle. I file si scrivono solo in TestDrive.
  Le funzioni di questo file si usano solo dentro i blocchi di Pester (Mock esiste solo lì).
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'File di supporto ai test: non modifica nulla, SupportsShouldProcess solo per la convenzione della cartella.')]
[CmdletBinding(SupportsShouldProcess)]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:LockdownFolder = (Resolve-Path -LiteralPath (Join-Path -Path $PSScriptRoot -ChildPath '..')).Path
$script:LockdownModulePath = Join-Path -Path $script:LockdownFolder -ChildPath 'UnderdomeLockdown.psm1'
$script:SetScript = Join-Path -Path $script:LockdownFolder -ChildPath 'Set-UnderdomeLockdown.ps1'
$script:TestScript = Join-Path -Path $script:LockdownFolder -ChildPath 'Test-UnderdomeLockdown.ps1'
$script:RemoveScript = Join-Path -Path $script:LockdownFolder -ChildPath 'Remove-UnderdomeLockdown.ps1'
Import-Module -Name $script:LockdownModulePath -Force
$script:LockdownSettings = Import-PowerShellDataFile -LiteralPath (Join-Path -Path $script:LockdownFolder -ChildPath 'UnderdomeLockdown.psd1')

# Stato simulato (azzerato da Reset-LockdownState).
$script:Fake = $null

function Reset-LockdownState {
    <#
    .SYNOPSIS
      Stato simulato di un PC pilota pulito: servizio dell'agente installato, utente cliente assente, registro vuoto,
      chiavi dei criteri con un'ACL che permette la scrittura agli utenti, WebClient manuale e in esecuzione.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)][string]$Root)
    if (-not $PSCmdlet.ShouldProcess($Root, 'Stato simulato')) {
        return
    }
    $installRoot = Join-Path -Path $Root -ChildPath 'Program Files\Underdome'
    $agent = Join-Path -Path $installRoot -ChildPath 'Agent'
    $null = New-Item -ItemType Directory -Path $agent -Force
    Set-Content -LiteralPath (Join-Path $agent 'appsettings.json') -Value '{ "Agent": { "ServiceName": "Underdome.Agent", "SessionMode": "Wts" } }' -Encoding utf8NoBOM
    $sessionHostFolder = Join-Path -Path $installRoot -ChildPath 'SessionHost'
    $null = New-Item -ItemType Directory -Path $sessionHostFolder -Force
    Set-Content -LiteralPath (Join-Path $sessionHostFolder 'Underdome.SessionHost.exe') -Value 'segnaposto finto' -Encoding utf8NoBOM
    $programData = Join-Path -Path $Root -ChildPath 'ProgramData'
    $null = New-Item -ItemType Directory -Path (Join-Path $programData 'Underdome') -Force
    $programFiles = Join-Path -Path $Root -ChildPath 'PF'
    $null = New-Item -ItemType Directory -Path $programFiles -Force

    $unsafeAcl = 'O:BAG:SYD:(A;CI;KA;;;SY)(A;CI;KA;;;BA)(A;CI;KA;;;BU)'
    $acl = @{}
    foreach ($key in $script:LockdownSettings.PolicyKeys) {
        $acl["Registry::HKEY_USERS\$($script:LockdownSettings.DefaultHiveMountName)\$key"] = $unsafeAcl
    }
    $script:Fake = [pscustomobject]@{
        Root          = $Root
        InstallRoot   = $installRoot
        SessionHost   = Join-Path -Path $sessionHostFolder -ChildPath 'Underdome.SessionHost.exe'
        ProgramData   = $programData
        ProgramFiles  = $programFiles
        BackupPath    = Join-Path -Path $programData -ChildPath 'Underdome\Lockdown\backup.json'
        IsAdmin       = $true
        AgentService  = $true
        Registry      = @{}
        Acl           = $acl
        User          = $null
        Group         = $null
        Members       = @{ 'S-1-5-32-544' = [System.Collections.Generic.List[object]]::new(); 'S-1-5-32-545' = [System.Collections.Generic.List[object]]::new(); 'UnderdomeClients' = [System.Collections.Generic.List[object]]::new() }
        Lsa           = 'Absent'
        LsaPasswords  = [System.Collections.Generic.List[securestring]]::new()
        WebClient     = [pscustomobject]@{ Name = 'WebClient'; StartType = 'Manual'; Status = 'Running' }
        Profile       = $null
        Installed     = [System.Collections.Generic.List[string]]::new()
        AppPaths      = [System.Collections.Generic.List[string]]::new()
        Writes        = [System.Collections.Generic.List[string]]::new()
        RegExe        = [System.Collections.Generic.List[string]]::new()
        Warnings      = [System.Collections.Generic.List[string]]::new()
        Information   = [System.Collections.Generic.List[string]]::new()
        FailOnHkuWrite = $false
        Created       = $null
        Captured      = $null
    }
}

function Set-FakeRegistryValue {
    <#
    .SYNOPSIS
      Valore nel registro finto (per preparare uno stato iniziale).
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$Kind,
        [AllowNull()][object]$Value
    )
    if ($PSCmdlet.ShouldProcess("$Path|$Name", 'Valore finto')) {
        $script:Fake.Registry["$Path|$Name"] = @{ Kind = $Kind; Value = $Value }
    }
}

function Get-FakeRegistryValue {
    <#
    .SYNOPSIS
      Valore del registro finto, o $null.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Name
    )
    $script:Fake.Registry["$Path|$Name"]
}

function New-FakeUser {
    <#
    .SYNOPSIS
      Utente locale finto.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Name = 'Cliente', [string]$Sid = 'S-1-5-21-1000-2000-3000-1001')
    if ($PSCmdlet.ShouldProcess($Name, 'Utente finto')) {
        [pscustomobject]@{ Name = $Name; SID = $Sid; PasswordExpires = $null; UserMayChangePassword = $false; Enabled = $true }
    }
}

function New-FakeProfile {
    <#
    .SYNOPSIS
      Profilo finto (CimInstance in memoria, mai letto da WMI) con LocalPath e Loaded.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$LocalPath = 'Profili\Cliente', [bool]$Loaded = $false)
    if (-not $PSCmdlet.ShouldProcess($LocalPath, 'Profilo finto')) {
        return
    }
    $instance = [Microsoft.Management.Infrastructure.CimInstance]::new('Win32_UserProfile', 'root/cimv2')
    $instance.CimInstanceProperties.Add([Microsoft.Management.Infrastructure.CimProperty]::Create('LocalPath', $LocalPath, [Microsoft.Management.Infrastructure.CimFlags]::None))
    $instance.CimInstanceProperties.Add([Microsoft.Management.Infrastructure.CimProperty]::Create('Loaded', $Loaded, [Microsoft.Management.Infrastructure.CimFlags]::None))
    $instance
}

function Initialize-LockdownMock {
    <#
    .SYNOPSIS
      Mock di tutto ciò che legge o modifica il sistema, dentro il modulo UnderdomeLockdown e nello script.
    #>
    [CmdletBinding()]
    param()
    # I corpi dei Mock girano nell'ambito di chi chiama il comando simulato (anche lo script sotto test): $script:
    # punterebbe all'ambito dello script. Si usa $Fake senza ambito, trovato risalendo fino al file di test.
    $module = 'UnderdomeLockdown'

    # Reti di sicurezza: le primitive vere non devono mai essere raggiunte.
    foreach ($command in @('Set-ItemProperty', 'New-ItemProperty', 'Remove-ItemProperty', 'Set-Acl', 'reg.exe', 'Get-CimInstance', 'Initialize-UdlLsaInterop', 'net.exe')) {
        Mock -ModuleName $module -CommandName $command -MockWith { throw "Test: chiamata reale vietata ($($MyInvocation.MyCommand.Name))." }
    }

    Mock -ModuleName $module Test-UdlIsAdministrator { $Fake.IsAdmin }
    Mock -ModuleName $module Test-UdlDefaultHiveMounted { $false }
    Mock -ModuleName $module Get-UdlProgramDataFolder { $Fake.ProgramData }
    Mock -ModuleName $module Get-UdlDirectoryProblem { $null }
    Mock -ModuleName $module New-UdlProtectedDirectory { $null = New-Item -ItemType Directory -Path $Path -Force }
    Mock -ModuleName $module Get-UdlDefaultUserHivePath { Join-Path $Fake.Root 'Default\NTUSER.DAT' }
    Mock -ModuleName $module Invoke-UdlRegExe { $Fake.RegExe.Add(($Arguments -join ' ')) }
    Mock -ModuleName $module Get-UdlWindowsEdition { 'Professional' }
    Mock -ModuleName $module Get-UdlUserProfile { $Fake.Profile }
    Mock -ModuleName $module Remove-CimInstance { $Fake.Writes.Add('Remove-CimInstance') }
    Mock -ModuleName $module Start-Sleep {}

    # Servizi
    Mock -ModuleName $module Get-Service {
        if ($Name -eq 'Underdome.Agent' -and $Fake.AgentService) { return [pscustomobject]@{ Name = 'Underdome.Agent'; Status = 'Running'; StartType = 'Automatic' } }
        if ($Name -eq 'WebClient') { return $Fake.WebClient }
        $null
    }
    Mock -ModuleName $module Set-Service {
        $Fake.Writes.Add("Set-Service $Name $StartupType")
        if ($Name -eq 'WebClient') { $Fake.WebClient.StartType = [string]$StartupType }
    }
    Mock -ModuleName $module Start-Service { $Fake.Writes.Add("Start-Service $Name") }
    Mock -ModuleName $module Stop-Service {
        $Fake.Writes.Add("Stop-Service $Name")
        if ($Name -eq 'WebClient') { $Fake.WebClient.Status = 'Stopped' }
    }

    # Utenti e gruppi
    Mock -ModuleName $module Get-LocalUser { if ($null -ne $Fake.User -and $Fake.User.Name -eq $Name) { $Fake.User } }
    Mock -ModuleName $module New-LocalUser {
        $Fake.Writes.Add("New-LocalUser $Name")
        $Fake.User = [pscustomobject]@{ Name = $Name; SID = 'S-1-5-21-1000-2000-3000-1001'; PasswordExpires = $null; UserMayChangePassword = $false; Enabled = $true }
        $Fake.User
    }
    Mock -ModuleName $module Set-LocalUser { $Fake.Writes.Add("Set-LocalUser $Name") }
    Mock -ModuleName $module Remove-LocalUser { $Fake.Writes.Add("Remove-LocalUser $Name") }
    Mock -ModuleName $module Remove-LocalGroupMember { $Fake.Writes.Add('Remove-LocalGroupMember') }
    Mock -ModuleName $module Get-LocalGroup { if ($Name -eq 'UnderdomeClients') { $Fake.Group } }
    Mock -ModuleName $module New-LocalGroup {
        $Fake.Writes.Add("New-LocalGroup $Name")
        $Fake.Group = [pscustomobject]@{ Name = $Name }
        $Fake.Group
    }
    Mock -ModuleName $module Get-LocalGroupMember {
        $key = if ($PesterBoundParameters.ContainsKey('SID')) { [string]$PesterBoundParameters['SID'] } else { [string]$PesterBoundParameters['Name'] }
        @($Fake.Members[$key])
    }
    Mock -ModuleName $module Add-LocalGroupMember {
        $key = if ($PesterBoundParameters.ContainsKey('SID')) { [string]$PesterBoundParameters['SID'] } else { [string]$PesterBoundParameters['Name'] }
        $Fake.Writes.Add("Add-LocalGroupMember $key $Member")
        $Fake.Members[$key].Add([pscustomobject]@{ Name = "PILOTA\$(@($Member)[0].Name)"; SID = [string]$Fake.User.SID })
    }

    # Segreto LSA
    Mock -ModuleName $module Set-LsaDefaultPassword {
        $Fake.Writes.Add('Set-LsaDefaultPassword')
        $Fake.LsaPasswords.Add($Password)
        $Fake.Lsa = 'Present'
    }
    Mock -ModuleName $module Clear-LsaDefaultPassword {
        $Fake.Writes.Add('Clear-LsaDefaultPassword')
        $Fake.Lsa = 'Absent'
    }
    Mock -ModuleName $module Test-LsaDefaultPassword { $Fake.Lsa }

    # Registro finto
    Mock -ModuleName $module Get-UdlRegistryValue {
        $item = $Fake.Registry["$Path|$Name"]
        if ($null -eq $item) { return [pscustomobject]@{ Exists = $false; Kind = ''; Value = $null } }
        [pscustomobject]@{ Exists = $true; Kind = $item.Kind; Value = $item.Value }
    }
    Mock -ModuleName $module Set-UdlRegistryValue {
        if ($Fake.FailOnHkuWrite -and $Path -like 'Registry::HKEY_USERS\*') { throw 'Test: scrittura fallita.' }
        $Fake.Writes.Add("Set $Path|$Name")
        $Fake.Registry["$Path|$Name"] = @{ Kind = $Kind; Value = (ConvertTo-UdlRegistryData -Kind $Kind -Value $Value) }
    }
    Mock -ModuleName $module Remove-UdlRegistryValue {
        $Fake.Writes.Add("Remove $Path|$Name")
        $null = $Fake.Registry.Remove("$Path|$Name")
    }
    Mock -ModuleName $module Get-UdlRegistryKeySddl { $Fake.Acl[$Path] }
    Mock -ModuleName $module Set-UdlRegistryKeySddl {
        $Fake.Writes.Add("Acl $Path")
        $Fake.Acl[$Path] = $Sddl
    }

    # Browser
    Mock -ModuleName $module Get-UdlUninstallDisplayName { @($Fake.Installed) }
    Mock -ModuleName $module Test-UdlAppPath { $Fake.AppPaths.Contains($Executable) }
    Mock -ModuleName $module Get-UdlProgramFilesFolder { $Fake.ProgramFiles }

    # Messaggi
    Mock -ModuleName $module Write-Warning { $Fake.Warnings.Add([string]$Message) }
    Mock -ModuleName $module Write-Information { $Fake.Information.Add([string]$MessageData) }
    Mock Write-Warning { $Fake.Warnings.Add([string]$Message) }
    Mock Write-Information { $Fake.Information.Add([string]$MessageData) }
}

function Invoke-SetLockdown {
    <#
    .SYNOPSIS
      Esegue Set-UnderdomeLockdown.ps1 (solo dentro i Mock) con i parametri del PC simulato.
    #>
    [CmdletBinding()]
    param([hashtable]$Extra = @{})
    $arguments = @{ ConfirmComputerName = $env:COMPUTERNAME; InstallRoot = $script:Fake.InstallRoot }
    foreach ($key in $Extra.Keys) { $arguments[$key] = $Extra[$key] }
    if (-not $arguments.ContainsKey('WhatIf')) { $arguments['Confirm'] = $false }
    & $script:SetScript @arguments
}

function Invoke-RemoveLockdown {
    <#
    .SYNOPSIS
      Esegue Remove-UnderdomeLockdown.ps1 (solo dentro i Mock).
    #>
    [CmdletBinding()]
    param([hashtable]$Extra = @{})
    $arguments = @{ ConfirmComputerName = $env:COMPUTERNAME; InstallRoot = $script:Fake.InstallRoot }
    foreach ($key in $Extra.Keys) { $arguments[$key] = $Extra[$key] }
    if (-not $arguments.ContainsKey('WhatIf')) { $arguments['Confirm'] = $false }
    & $script:RemoveScript @arguments
}

function Get-ScriptAst {
    <#
    .SYNOPSIS
      AST di uno script o modulo (solo analisi sintattica).
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Path)
    $tokens = $null
    $parseErrors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$tokens, [ref]$parseErrors)
    if (@($parseErrors).Count -gt 0) {
        throw "Errori di sintassi in ${Path}: $(@($parseErrors | ForEach-Object { $_.Message }) -join '; ')"
    }
    $ast
}
