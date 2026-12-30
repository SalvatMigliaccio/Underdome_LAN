#Requires -Version 7.4
# Test Pester (>= 6.0) di Remove-UnderdomeAppLocker.ps1 (piano 073, criterio 4, lato Remove-).
# REGOLA 6 di CLAUDE.md: lo script gira solo dentro i Mock (AppLockerTestSupport.ps1); file solo in TestDrive.

BeforeAll {
    . (Join-Path -Path $PSScriptRoot -ChildPath 'AppLockerTestSupport.ps1')

    $script:previousPolicy = '<AppLockerPolicy Version="1"><RuleCollection Type="Exe" EnforcementMode="AuditOnly"><FilePathRule Id="11111111-1111-1111-1111-111111111111" Name="vecchia" Description="" UserOrGroupSid="S-1-5-32-544" Action="Allow"><Conditions><FilePathCondition Path="*" /></Conditions></FilePathRule></RuleCollection></AppLockerPolicy>'
}

Describe 'NF-08: Remove- ripristina il criterio e il tipo d avvio salvati (criterio 4)' -Tag 'NF-08' {
    BeforeEach {
        Reset-AppLockerState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-AppLockerMock
    }

    It 'Set- in Enforce, poi Remove-: criterio precedente riapplicato, AppIDSvc di nuovo Manual, backup archiviato' {
        $script:Fake.LocalPolicy = $script:previousPolicy
        Invoke-SetAppLocker -Mode Enforce
        $script:Fake.AppId.StartType | Should -Be 'Automatic'
        $script:Fake.Writes.Clear()

        Invoke-RemoveAppLocker

        Test-UdlAppLockerPolicyEqual -First $script:Fake.LocalPolicy -Second $script:previousPolicy | Should -BeTrue
        $restored = [xml]$script:Fake.LocalPolicy
        @($restored.AppLockerPolicy.RuleCollection).Count | Should -Be 5
        $restored.SelectSingleNode("//RuleCollection[@Type='Dll']").GetAttribute('EnforcementMode') | Should -Be 'NotConfigured'
        @($restored.SelectNodes("//*[@UserOrGroupSid='$($script:ClientGroupSid)']")).Count | Should -Be 0
        Should -Invoke -ModuleName UnderdomeLockdown Invoke-UdlScExe -Times 1 -Exactly -ParameterFilter { ($Arguments -join ' ') -eq 'config AppIDSvc start= demand' }
        $script:Fake.AppId.StartType | Should -Be 'Manual'
        $script:Fake.AppLockerBackup | Should -Not -Exist
        @(Get-ChildItem -LiteralPath (Split-Path -Parent $script:Fake.AppLockerBackup) -Filter 'applocker-backup-*.json').Count | Should -Be 1
    }

    It 'nessun criterio prima del piano 073: dopo Remove- nessuna regola in nessuna raccolta' {
        Invoke-SetAppLocker -Mode Audit
        Invoke-RemoveAppLocker

        $restored = [xml]$script:Fake.LocalPolicy
        @($restored.SelectNodes('/AppLockerPolicy/RuleCollection/*')).Count | Should -Be 0
        @($restored.AppLockerPolicy.RuleCollection | ForEach-Object { $_.EnforcementMode } | Sort-Object -Unique) | Should -Be @('NotConfigured')
    }

    It 'senza backup: criterio vuoto con avviso, AppIDSvc non toccato' {
        $script:Fake.LocalPolicy = New-UnderdomeAppLockerPolicyXml -Settings $script:AppLockerSettings -ClientGroupSid $script:ClientGroupSid -MaintainerGroupSid $script:MaintainerGroupSid -Mode Enforce -InstallRoot 'C:\Program Files\Underdome'
        $script:Fake.AppId.StartType = 'Automatic'

        Invoke-RemoveAppLocker

        ($script:Fake.Warnings -join "`n") | Should -Match 'Backup di AppLocker non trovato'
        @(([xml]$script:Fake.LocalPolicy).SelectNodes('/AppLockerPolicy/RuleCollection/*')).Count | Should -Be 0
        Should -Invoke -ModuleName UnderdomeLockdown Invoke-UdlScExe -Times 0 -Exactly
        $script:Fake.AppId.StartType | Should -Be 'Automatic'
    }

    It 'il gruppo UnderdomeMaintainers resta, con i suoi membri, e lo dice (piano 079, criterio 6)' -Tag 'SC-02' {
        Invoke-SetAppLocker -Mode Enforce
        Invoke-RemoveAppLocker

        Should -Invoke -ModuleName UnderdomeLockdown Remove-LocalGroup -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Remove-LocalGroupMember -Times 0 -Exactly
        $script:Fake.MaintainerGroup | Should -Not -BeNullOrEmpty
        $script:Fake.Members['UnderdomeMaintainers'].Count | Should -Be 1
        ($script:Fake.Information -join "`n") | Should -Match 'UnderdomeMaintainers e i suoi membri restano'
    }

    It 'seconda esecuzione: nulla da cambiare' {
        Invoke-SetAppLocker -Mode Audit
        Invoke-RemoveAppLocker
        $script:Fake.Writes.Clear()

        Invoke-RemoveAppLocker

        $script:Fake.Writes | Should -BeNullOrEmpty
    }
}

Describe 'D-15: Remove- con -WhatIf e controlli iniziali' -Tag 'D-15' {
    BeforeEach {
        Reset-AppLockerState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-AppLockerMock
    }

    It '-WhatIf dopo Set-: nessun Set-AppLockerPolicy, nessun sc.exe, backup al suo posto' {
        Invoke-SetAppLocker -Mode Enforce
        $applied = $script:Fake.LocalPolicy
        $script:Fake.Writes.Clear()

        Invoke-RemoveAppLocker -Extra @{ WhatIf = $true }

        $script:Fake.Writes | Should -BeNullOrEmpty
        $script:Fake.LocalPolicy | Should -BeExactly $applied
        $script:Fake.AppLockerBackup | Should -Exist
    }

    It '<Case> → errore, zero modifiche' -ForEach @(
        @{ Case = 'non amministratore'; Setup = { $script:Fake.IsAdmin = $false }; Message = '*amministratore*' }
        @{ Case = 'nome del computer diverso'; Setup = { $script:Fake | Add-Member -NotePropertyName ComputerName -NotePropertyValue 'ALTRO-PC' -Force }; Message = '*-ConfirmComputerName*' }
        @{ Case = 'servizio dell agente assente'; Setup = { $script:Fake.AgentService = $false }; Message = '*Underdome.Agent*' }
        @{ Case = 'modulo AppLocker assente'; Setup = { $script:Fake.AppLockerAvailable = $false }; Message = '*modulo AppLocker*' }
    ) {
        . $Setup
        $computer = if ($script:Fake.PSObject.Properties['ComputerName']) { $script:Fake.ComputerName } else { $env:COMPUTERNAME }
        { Invoke-RemoveAppLocker -Extra @{ ConfirmComputerName = $computer } } | Should -Throw -ExpectedMessage $Message
        $script:Fake.Writes.Count | Should -Be 0
        Should -Invoke -ModuleName UnderdomeLockdown Set-UdlLocalAppLockerPolicy -Times 0 -Exactly
    }
}
