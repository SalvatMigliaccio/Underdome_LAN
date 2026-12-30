#Requires -Version 7.4
<#
.SYNOPSIS
  Supporto ai test Pester di AppLocker (piani 073 e 079): estende LockdownTestSupport.ps1 con il criterio AppLocker
  locale, AppIDSvc, l'edizione di Windows, il gruppo dei manutentori e una valutazione semplificata delle regole (con la
  precedenza delle Deny per editore e nome binario).
.DESCRIPTION
  Caricato con il dot-sourcing dai file *.Tests.ps1 dentro BeforeAll. REGOLA 6 di CLAUDE.md: nessun criterio AppLocker
  applicato, nessun servizio avviato o modificato, nessun registro letto. Get-/Set-AppLockerPolicy sono raggiunti solo
  attraverso i wrapper del modulo (Get-/Set-UdlLocalAppLockerPolicy), simulati qui; sc.exe e Get-WinEvent hanno Mock
  che falliscono se qualcuno arrivasse a chiamarli davvero. I file si scrivono solo in TestDrive.
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSShouldProcess', '', Justification = 'File di supporto ai test: non modifica nulla, SupportsShouldProcess solo per la convenzione della cartella.')]
[CmdletBinding(SupportsShouldProcess)]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path -Path $PSScriptRoot -ChildPath 'LockdownTestSupport.ps1')

$script:SetAppLockerScript = Join-Path -Path $script:LockdownFolder -ChildPath 'Set-UnderdomeAppLocker.ps1'
$script:RemoveAppLockerScript = Join-Path -Path $script:LockdownFolder -ChildPath 'Remove-UnderdomeAppLocker.ps1'
$script:ReportAppLockerScript = Join-Path -Path $script:LockdownFolder -ChildPath 'Get-UnderdomeAppLockerReport.ps1'
$script:DenyListScript = Join-Path -Path $script:LockdownFolder -ChildPath 'Test-UnderdomeAppLockerDenyList.ps1'
$script:AppLockerSettings = Import-PowerShellDataFile -LiteralPath (Join-Path -Path $script:LockdownFolder -ChildPath 'UnderdomeAppLocker.psd1')
$script:ClientGroupSid = 'S-1-5-21-1000-2000-3000-1010'
# Stesso SID del gruppo creato dai Mock di New-LocalGroup e da Add-FakeMaintainer (LockdownTestSupport.ps1).
$script:MaintainerGroupSid = 'S-1-5-21-1000-2000-3000-1020'
$script:EmptyLocalPolicy = '<AppLockerPolicy Version="1"><RuleCollection Type="Exe" EnforcementMode="NotConfigured" /></AppLockerPolicy>'

function Copy-TestHashtable {
    <#
    .SYNOPSIS
      Copia profonda di un hashtable di dati (per modificare il psd1 solo nel test).
    #>
    [CmdletBinding()]
    [OutputType([hashtable])]
    param([Parameter(Mandatory)][hashtable]$Source)
    $json = $Source | ConvertTo-Json -Depth 10
    $json | ConvertFrom-Json -AsHashtable
}

function Get-TestAppLockerSetting {
    <#
    .SYNOPSIS
      Dati di AppLocker per i test: quelli veri, con LibraryFolders = D:\Games\* (psd1 di prova del piano 073, par. 7.1).
    #>
    [CmdletBinding()]
    [OutputType([hashtable])]
    param()
    $copy = Copy-TestHashtable -Source $script:AppLockerSettings
    $copy.LibraryFolders = @('D:\Games\*')
    $copy
}

function Reset-AppLockerState {
    <#
    .SYNOPSIS
      Stato simulato: PC pilota dopo il piano 072 (gruppo UnderdomeClients), Windows Pro, modulo AppLocker presente,
      criterio locale vuoto, AppIDSvc manuale e fermo; gruppo UnderdomeMaintainers già con l'amministratore Gestore
      (stato dopo la prima esecuzione con -MaintainerUserName; i test del gruppo lo tolgono).
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)][string]$Root)
    if (-not $PSCmdlet.ShouldProcess($Root, 'Stato simulato')) {
        return
    }
    Reset-LockdownState -Root $Root
    $script:Fake.Group = [pscustomobject]@{ Name = 'UnderdomeClients'; SID = $script:ClientGroupSid }
    $null = Add-FakeMaintainer
    $folder = Split-Path -Parent $script:Fake.BackupPath
    $testSettings = Copy-TestHashtable -Source $script:AppLockerSettings
    $testSettings.ForbiddenPathFragments = @($testSettings.ForbiddenPathFragments | Where-Object { $_ -notin @('\Users\', '\AppData\', '\Temp\') })
    $extra = @{
        Edition            = 'Professional'
        AppLockerAvailable = $true
        LocalPolicy        = $script:EmptyLocalPolicy
        AppId              = [pscustomobject]@{ Name = 'AppIDSvc'; StartType = 'Manual'; Status = 'Stopped' }
        AppLockerBackup    = Join-Path -Path $folder -ChildPath $script:AppLockerSettings.BackupFile
        AppLockerPolicyFile = Join-Path -Path $folder -ChildPath $script:AppLockerSettings.PolicyFile
        Sequence           = [System.Collections.Generic.List[string]]::new()
        Events             = [System.Collections.Generic.List[object]]::new()
        ReportFolder       = Join-Path -Path $Root -ChildPath 'Rapporti'
        # Dati di AppLocker usati dagli script nei test: quelli veri, ma senza i frammenti '\Users\', '\AppData\' e
        # '\Temp\', perché -InstallRoot simulato sta in TestDrive (sotto %TEMP%). I controlli sui percorsi con i dati
        # completi sono in UnderdomeAppLockerPolicy.Tests.ps1.
        AppLockerSettingsForTest = $testSettings
    }
    foreach ($key in $extra.Keys) {
        $script:Fake | Add-Member -NotePropertyName $key -NotePropertyValue $extra[$key] -Force
    }
}

function Initialize-AppLockerMock {
    <#
    .SYNOPSIS
      Mock del piano 072 più quelli di AppLocker (criterio locale, AppIDSvc, sc.exe, edizione, eventi).
    #>
    [CmdletBinding()]
    param()
    Initialize-LockdownMock
    $module = 'UnderdomeLockdown'

    # Reti di sicurezza: i comandi veri non devono mai essere raggiunti.
    foreach ($command in @('sc.exe', 'Get-WinEvent')) {
        Mock -ModuleName $module -CommandName $command -MockWith { throw "Test: chiamata reale vietata ($($MyInvocation.MyCommand.Name))." }
    }

    Mock -ModuleName $module Get-UdlWindowsEdition { $Fake.Edition }
    # Funzioni chiamate sia dal modulo sia direttamente dagli script (ambito del file di test): Mock in entrambi.
    foreach ($scope in @($module, '')) {
        $moduleArgument = if ($scope) { @{ ModuleName = $scope } } else { @{} }
        Mock @moduleArgument Test-UdlAppLockerAvailable { $Fake.AppLockerAvailable }
        Mock @moduleArgument Get-UdlLocalAppLockerPolicyXml { $Fake.LocalPolicy }
        Mock @moduleArgument Get-UdlAppLockerSetting { $Fake.AppLockerSettingsForTest }
    }
    Mock -ModuleName $module Set-UdlLocalAppLockerPolicy {
        $Fake.Writes.Add('Set-AppLockerPolicy')
        $Fake.Sequence.Add("Set-AppLockerPolicy backup=$(Test-Path -LiteralPath $Fake.AppLockerBackup)")
        $Fake.LocalPolicy = Get-Content -LiteralPath $Path -Raw
    }
    Mock -ModuleName $module Invoke-UdlScExe {
        $Fake.Writes.Add("sc.exe $($Arguments -join ' ')")
        $Fake.Sequence.Add("sc.exe backup=$(Test-Path -LiteralPath $Fake.AppLockerBackup)")
        $map = @{ 'auto' = 'Automatic'; 'demand' = 'Manual'; 'disabled' = 'Disabled'; 'delayed-auto' = 'AutomaticDelayedStart' }
        $Fake.AppId.StartType = $map[$Arguments[3]]
    }
    Mock -ModuleName $module Get-Service {
        if ($Name -eq 'Underdome.Agent' -and $Fake.AgentService) { return [pscustomobject]@{ Name = 'Underdome.Agent'; Status = 'Running'; StartType = 'Automatic' } }
        if ($Name -eq 'WebClient') { return $Fake.WebClient }
        if ($Name -eq 'AppIDSvc') { return $Fake.AppId }
        $null
    }
    Mock -ModuleName $module Start-Service {
        $Fake.Writes.Add("Start-Service $Name")
        if ($Name -eq 'AppIDSvc' -and $null -ne $Fake.AppId) { $Fake.AppId.Status = 'Running' }
    }
}

function Invoke-SetAppLocker {
    <#
    .SYNOPSIS
      Esegue Set-UnderdomeAppLocker.ps1 (solo dentro i Mock) con i parametri del PC simulato.
    #>
    [CmdletBinding()]
    param([string]$Mode = 'Audit', [hashtable]$Extra = @{})
    $arguments = @{ ConfirmComputerName = $env:COMPUTERNAME; Mode = $Mode; InstallRoot = $script:Fake.InstallRoot }
    foreach ($key in $Extra.Keys) { $arguments[$key] = $Extra[$key] }
    if (-not $arguments.ContainsKey('WhatIf')) { $arguments['Confirm'] = $false }
    & $script:SetAppLockerScript @arguments
}

function Invoke-RemoveAppLocker {
    <#
    .SYNOPSIS
      Esegue Remove-UnderdomeAppLocker.ps1 (solo dentro i Mock).
    #>
    [CmdletBinding()]
    param([hashtable]$Extra = @{})
    $arguments = @{ ConfirmComputerName = $env:COMPUTERNAME; InstallRoot = $script:Fake.InstallRoot }
    foreach ($key in $Extra.Keys) { $arguments[$key] = $Extra[$key] }
    if (-not $arguments.ContainsKey('WhatIf')) { $arguments['Confirm'] = $false }
    & $script:RemoveAppLockerScript @arguments
}

function Invoke-AppLockerReport {
    <#
    .SYNOPSIS
      Esegue Get-UnderdomeAppLockerReport.ps1 (solo dentro i Mock).
    #>
    [CmdletBinding()]
    param([hashtable]$Extra = @{})
    $arguments = @{ Since = (Get-Date).AddHours(-6); OutputPath = $script:Fake.ReportFolder; InstallRoot = $script:Fake.InstallRoot }
    foreach ($key in $Extra.Keys) { $arguments[$key] = $Extra[$key] }
    & $script:ReportAppLockerScript @arguments
}

function New-FakeAppLockerEvent {
    <#
    .SYNOPSIS
      Evento AppLocker finto con lo stesso XML di Windows (UserData/RuleAndFileData) e il metodo ToXml().
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)][int]$Id,
        [Parameter(Mandatory)][string]$Path,
        [string]$Fqbn = '-',
        [string]$Policy = 'EXE',
        [string]$User = 'S-1-5-21-1000-2000-3000-1001',
        [datetime]$Time = (Get-Date).AddHours(-1)
    )
    if (-not $PSCmdlet.ShouldProcess($Path, 'Evento finto')) {
        return
    }
    $escape = { param($text) [System.Security.SecurityElement]::Escape($text) }
    $xml = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='Microsoft-Windows-AppLocker' />" +
    "<EventID>$Id</EventID><Security UserID='$User' /></System><UserData>" +
    "<RuleAndFileData xmlns='http://schemas.microsoft.com/schemas/event/Microsoft.Windows/1.0.0.0'>" +
    "<PolicyNameLength>$($Policy.Length)</PolicyNameLength><PolicyName>$(& $escape $Policy)</PolicyName>" +
    '<RuleId>{00000000-0000-0000-0000-000000000000}</RuleId><RuleNameLength>1</RuleNameLength><RuleName>-</RuleName>' +
    "<TargetUser>$User</TargetUser><TargetProcessId>4242</TargetProcessId>" +
    "<FilePathLength>$($Path.Length)</FilePathLength><FilePath>$(& $escape $Path)</FilePath>" +
    '<FileHashLength>32</FileHashLength><FileHash>ABCDEF</FileHash>' +
    "<FqbnLength>$($Fqbn.Length)</FqbnLength><Fqbn>$(& $escape $Fqbn)</Fqbn></RuleAndFileData></UserData></Event>"
    $record = [pscustomobject]@{ Id = $Id; TimeCreated = $Time; LogName = 'Microsoft-Windows-AppLocker/EXE and DLL'; Xml = $xml }
    $record | Add-Member -MemberType ScriptMethod -Name ToXml -Value { $this.Xml }
    $record
}

function Test-AppLockerPathMatch {
    <#
    .SYNOPSIS
      Vero se un percorso di file corrisponde a una condizione di percorso di AppLocker (valutazione semplificata
      per i test: variabili %WINDIR%, %SYSTEM32%, %PROGRAMFILES%, %OSDRIVE% e '*' finale o da solo).
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)][string]$Condition,
        [Parameter(Mandatory)][string]$FilePath
    )
    $expansions = @{
        '%WINDIR%'       = @('C:\Windows')
        '%SYSTEM32%'     = @('C:\Windows\System32', 'C:\Windows\SysWOW64')
        '%PROGRAMFILES%' = @('C:\Program Files', 'C:\Program Files (x86)')
        '%OSDRIVE%'      = @('C:')
    }
    $candidates = @($Condition)
    foreach ($variable in $expansions.Keys) {
        if ($Condition.StartsWith($variable, [System.StringComparison]::OrdinalIgnoreCase)) {
            $rest = $Condition.Substring($variable.Length)
            $candidates = @($expansions[$variable] | ForEach-Object { "$_$rest" })
        }
    }
    foreach ($candidate in $candidates) {
        $pattern = '^' + ([regex]::Escape($candidate) -replace '\\\*', '.*') + '$'
        if ($FilePath -match $pattern) {
            return $true
        }
    }
    $false
}

function Get-TestAppLockerDecision {
    <#
    .SYNOPSIS
      Decisione semplificata di AppLocker per un file e un insieme di SID: Denied se una regola Deny per uno dei SID
      corrisponde (editore e nome binario, piano 079: la Deny prevale); poi Allowed se una regola Allow corrisponde
      (percorso o editore) e nessuna sua eccezione corrisponde; altrimenti DeniedByDefault. Solo per i test
      (complementare a Test-AppLockerPolicy, che su Windows Home non esiste).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$Xml,
        [Parameter(Mandatory)][string[]]$Sids,
        [Parameter(Mandatory)][ValidateSet('Exe', 'Dll', 'Script', 'Msi', 'Appx')][string]$Collection,
        [Parameter(Mandatory)][string]$FilePath,
        [string]$Publisher = '',
        [string]$BinaryName = ''
    )
    $document = [xml]$Xml
    $node = $document.SelectSingleNode("/AppLockerPolicy/RuleCollection[@Type='$Collection']")
    if ($null -eq $node) {
        return 'NotConfigured'
    }
    $rules = @($node.ChildNodes | Where-Object { $_ -is [System.Xml.XmlElement] -and $Sids -contains $_.GetAttribute('UserOrGroupSid') })
    $match = {
        param($rule, $file, $signer, $binaryName)
        $pathCondition = $rule.SelectSingleNode('Conditions/FilePathCondition')
        $publisherCondition = $rule.SelectSingleNode('Conditions/FilePublisherCondition')
        if ($null -ne $pathCondition) {
            return (Test-AppLockerPathMatch -Condition $pathCondition.GetAttribute('Path') -FilePath $file)
        }
        if ($null -eq $publisherCondition -or [string]::IsNullOrEmpty($signer)) {
            return $false
        }
        $name = $publisherCondition.GetAttribute('PublisherName')
        $binary = $publisherCondition.GetAttribute('BinaryName')
        ($name -eq '*' -or [string]::Equals($name, $signer, [System.StringComparison]::OrdinalIgnoreCase)) -and
        ($binary -eq '*' -or [string]::Equals($binary, $binaryName, [System.StringComparison]::OrdinalIgnoreCase))
    }
    foreach ($rule in @($rules | Where-Object { $_.GetAttribute('Action') -eq 'Deny' })) {
        if (& $match $rule $FilePath $Publisher $BinaryName) {
            return 'Denied'
        }
    }
    foreach ($rule in @($rules | Where-Object { $_.GetAttribute('Action') -eq 'Allow' })) {
        if (-not (& $match $rule $FilePath $Publisher $BinaryName)) {
            continue
        }
        $excluded = @($rule.SelectNodes('Exceptions/FilePathCondition') | Where-Object { Test-AppLockerPathMatch -Condition $_.GetAttribute('Path') -FilePath $FilePath })
        if ($excluded.Count -eq 0) {
            return 'Allowed'
        }
    }
    'DeniedByDefault'
}
