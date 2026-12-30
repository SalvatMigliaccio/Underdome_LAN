#Requires -Version 7.4
# Test Pester (>= 6.0) di Set-UnderdomeAppLocker.ps1 (piano 073, criteri 1 e 4).
# REGOLA 6 di CLAUDE.md: lo script gira solo dentro i Mock (AppLockerTestSupport.ps1). Criterio AppLocker locale,
# AppIDSvc, sc.exe, gruppi ed edizione sono simulati; i file (backup, XML del criterio) stanno solo in TestDrive.

BeforeAll {
    . (Join-Path -Path $PSScriptRoot -ChildPath 'AppLockerTestSupport.ps1')

    function Assert-NoAppLockerWrite {
        Should -Invoke -ModuleName UnderdomeLockdown Set-UdlLocalAppLockerPolicy -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Invoke-UdlScExe -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Start-Service -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Set-Service -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown sc.exe -Times 0 -Exactly
        $script:Fake.Writes.Count | Should -Be 0
        $script:Fake.AppLockerBackup | Should -Not -Exist
        $script:Fake.AppLockerPolicyFile | Should -Not -Exist
        $script:Fake.LocalPolicy | Should -BeExactly $script:EmptyLocalPolicy
    }
}

Describe 'D-15: con -WhatIf Set-UnderdomeAppLocker non modifica nulla (criterio 1)' -Tag 'D-15' {
    BeforeEach {
        Reset-AppLockerState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-AppLockerMock
    }

    It 'modalità <Mode>: nessun Set-AppLockerPolicy, nessun sc.exe, nessun avvio, nessun file' -ForEach @(@{ Mode = 'Audit' }, @{ Mode = 'Enforce' }) {
        Invoke-SetAppLocker -Mode $Mode -Extra @{ WhatIf = $true }
        Assert-NoAppLockerWrite
    }
}

Describe 'D-15: controlli iniziali prima di qualunque modifica (criterio 1)' -Tag 'D-15' {
    BeforeEach {
        Reset-AppLockerState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-AppLockerMock
    }

    It '<Case> → errore, zero modifiche' -ForEach @(
        @{ Case = 'Windows Home (Core)'; Setup = { $script:Fake.Edition = 'Core' }; Message = '*''Core''*Pro, Enterprise o Education*' }
        @{ Case = 'Windows Home (CoreSingleLanguage)'; Setup = { $script:Fake.Edition = 'CoreSingleLanguage' }; Message = '*AppLocker non si applica*' }
        @{ Case = 'edizione non leggibile'; Setup = { $script:Fake.Edition = '' }; Message = '*Edizione di Windows non leggibile*' }
        @{ Case = 'non amministratore'; Setup = { $script:Fake.IsAdmin = $false }; Message = '*amministratore*' }
        @{ Case = 'nome del computer diverso'; Setup = { $script:Fake | Add-Member -NotePropertyName ComputerName -NotePropertyValue 'ALTRO-PC' -Force }; Message = '*-ConfirmComputerName*' }
        @{ Case = 'servizio dell agente assente'; Setup = { $script:Fake.AgentService = $false }; Message = '*Underdome.Agent*' }
        @{ Case = 'SessionMode = CurrentUser'; Setup = { Set-Content -LiteralPath (Join-Path $script:Fake.InstallRoot 'Agent\appsettings.Local.json') -Value '{ "Agent": { "SessionMode": "CurrentUser" } }' -Encoding utf8NoBOM }; Message = '*SessionMode*' }
        @{ Case = 'modulo AppLocker assente'; Setup = { $script:Fake.AppLockerAvailable = $false }; Message = '*modulo AppLocker*' }
        @{ Case = 'AppIDSvc assente'; Setup = { $script:Fake.AppId = $null }; Message = '*AppIDSvc*' }
        @{ Case = 'gruppo dei clienti assente (072 non eseguito)'; Setup = { $script:Fake.Group = $null }; Message = '*UnderdomeClients*Set-UnderdomeLockdown*' }
        @{ Case = 'backup di AppLocker illeggibile'; Setup = { $null = New-Item -ItemType Directory -Path (Split-Path -Parent $script:Fake.AppLockerBackup) -Force; Set-Content -LiteralPath $script:Fake.AppLockerBackup -Value 'non json {' -Encoding utf8NoBOM }; Message = '*non leggibile*' }
    ) {
        . $Setup
        $computer = if ($script:Fake.PSObject.Properties['ComputerName']) { $script:Fake.ComputerName } else { $env:COMPUTERNAME }
        $backupBefore = if (Test-Path -LiteralPath $script:Fake.AppLockerBackup) { Get-Content -LiteralPath $script:Fake.AppLockerBackup -Raw } else { $null }

        { Invoke-SetAppLocker -Extra @{ ConfirmComputerName = $computer } } | Should -Throw -ExpectedMessage $Message

        Should -Invoke -ModuleName UnderdomeLockdown Set-UdlLocalAppLockerPolicy -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Invoke-UdlScExe -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Start-Service -Times 0 -Exactly
        $script:Fake.Writes.Count | Should -Be 0
        if ($null -ne $backupBefore) {
            Get-Content -LiteralPath $script:Fake.AppLockerBackup -Raw | Should -BeExactly $backupBefore
        }
        else {
            $script:Fake.AppLockerBackup | Should -Not -Exist
        }
    }

    It 'Home: si ferma prima di leggere il criterio locale' {
        $script:Fake.Edition = 'Core'
        { Invoke-SetAppLocker } | Should -Throw
        Should -Invoke Get-UdlLocalAppLockerPolicyXml -Times 0 -Exactly
    }

    It 'percorso del profilo in LibraryFolders → errore, zero modifiche' {
        $script:Fake.AppLockerSettingsForTest.LibraryFolders = @('%LOCALAPPDATA%\Giochi\*')
        { Invoke-SetAppLocker } | Should -Throw -ExpectedMessage '*Percorso non ammesso*'
        Assert-NoAppLockerWrite
    }
}

Describe 'NF-08: backup, applicazione e AppIDSvc (criterio 4, lato Set-)' -Tag 'NF-08' {
    BeforeEach {
        Reset-AppLockerState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-AppLockerMock
    }

    It 'Audit: backup del criterio precedente e del tipo d avvio scritto prima di Set-AppLockerPolicy e di sc.exe' {
        Invoke-SetAppLocker -Mode Audit

        $script:Fake.Sequence[0] | Should -Be 'Set-AppLockerPolicy backup=True'
        $script:Fake.Sequence | Should -Contain 'sc.exe backup=True'
        $backup = Get-Content -LiteralPath $script:Fake.AppLockerBackup -Raw | ConvertFrom-Json -AsHashtable
        $backup.PolicyXml | Should -BeExactly $script:EmptyLocalPolicy
        $backup.AppIdService.StartType | Should -Be 'Manual'
        $backup.AppIdService.Name | Should -Be 'AppIDSvc'
    }

    It 'Audit: criterio applicato senza -Merge dal file nella cartella protetta, cinque raccolte AuditOnly' {
        Invoke-SetAppLocker -Mode Audit

        Should -Invoke -ModuleName UnderdomeLockdown Set-UdlLocalAppLockerPolicy -Times 1 -Exactly -ParameterFilter { $Path -eq $script:Fake.AppLockerPolicyFile }
        $applied = [xml]$script:Fake.LocalPolicy
        @($applied.AppLockerPolicy.RuleCollection | ForEach-Object { $_.EnforcementMode } | Sort-Object -Unique) | Should -Be @('AuditOnly')
        $applied.SelectSingleNode("//FilePathRule[@UserOrGroupSid='$($script:ClientGroupSid)']/Conditions/FilePathCondition[@Path='$(Join-Path $script:Fake.InstallRoot 'Shell')\*']") | Should -Not -BeNullOrEmpty
    }

    It 'AppIDSvc: sc.exe config start= auto e avvio; nessun Set-Service (servizio protetto)' {
        Invoke-SetAppLocker -Mode Audit

        Should -Invoke -ModuleName UnderdomeLockdown Invoke-UdlScExe -Times 1 -Exactly -ParameterFilter { ($Arguments -join ' ') -eq 'config AppIDSvc start= auto' }
        Should -Invoke -ModuleName UnderdomeLockdown Start-Service -Times 1 -Exactly -ParameterFilter { $Name -eq 'AppIDSvc' }
        Should -Invoke -ModuleName UnderdomeLockdown Set-Service -Times 0 -Exactly -ParameterFilter { $Name -eq 'AppIDSvc' }
        $script:Fake.AppId.StartType | Should -Be 'Automatic'
        $script:Fake.AppId.Status | Should -Be 'Running'
    }

    It 'seconda esecuzione senza cambiamenti: nessuna scrittura, backup invariato' {
        Invoke-SetAppLocker -Mode Audit
        $backupBefore = Get-Content -LiteralPath $script:Fake.AppLockerBackup -Raw
        $script:Fake.Writes.Clear()

        Invoke-SetAppLocker -Mode Audit

        $script:Fake.Writes | Should -BeNullOrEmpty
        Get-Content -LiteralPath $script:Fake.AppLockerBackup -Raw | Should -BeExactly $backupBefore
        ($script:Fake.Information -join "`n") | Should -Match 'già quello richiesto'
    }

    It 'Audit poi Enforce: criterio Enabled, il backup conserva lo stato prima del piano 073' {
        $previous = '<AppLockerPolicy Version="1"><RuleCollection Type="Exe" EnforcementMode="AuditOnly"><FilePathRule Id="11111111-1111-1111-1111-111111111111" Name="vecchia" Description="" UserOrGroupSid="S-1-5-32-544" Action="Allow"><Conditions><FilePathCondition Path="*" /></Conditions></FilePathRule></RuleCollection></AppLockerPolicy>'
        $script:Fake.LocalPolicy = $previous
        Invoke-SetAppLocker -Mode Audit
        Invoke-SetAppLocker -Mode Enforce

        @(([xml]$script:Fake.LocalPolicy).AppLockerPolicy.RuleCollection | ForEach-Object { $_.EnforcementMode } | Sort-Object -Unique) | Should -Be @('Enabled')
        (Get-Content -LiteralPath $script:Fake.AppLockerBackup -Raw | ConvertFrom-Json -AsHashtable).PolicyXml | Should -BeExactly $previous
        Should -Invoke -ModuleName UnderdomeLockdown Set-UdlLocalAppLockerPolicy -Times 2 -Exactly
    }

    It 'AppIDSvc già automatico e avviato: nessun sc.exe e nessun avvio' {
        $script:Fake.AppId.StartType = 'Automatic'
        $script:Fake.AppId.Status = 'Running'
        Invoke-SetAppLocker -Mode Audit
        Should -Invoke -ModuleName UnderdomeLockdown Invoke-UdlScExe -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Start-Service -Times 0 -Exactly
        (Get-Content -LiteralPath $script:Fake.AppLockerBackup -Raw | ConvertFrom-Json -AsHashtable).AppIdService.StartType | Should -Be 'Automatic'
    }

    It 'LibraryFolders vuoto: avviso' {
        $script:Fake.AppLockerSettingsForTest.LibraryFolders = @()
        Invoke-SetAppLocker -Mode Audit
        ($script:Fake.Warnings -join "`n") | Should -Match 'LibraryFolders'
    }
}

Describe 'D-15: Invoke-UdlScExe accetta solo config start=' -Tag 'D-15' {
    It 'comandi diversi da config <servizio> start= <tipo> → errore senza eseguire sc.exe' {
        Mock -ModuleName UnderdomeLockdown sc.exe { throw 'Test: sc.exe reale vietato.' }
        { Invoke-UdlScExe -Arguments @('stop', 'AppIDSvc') } | Should -Throw -ExpectedMessage '*non ammesso*'
        { Invoke-UdlScExe -Arguments @('config', 'AppIDSvc', 'binPath=', 'x') } | Should -Throw -ExpectedMessage '*non ammesso*'
        Should -Invoke -ModuleName UnderdomeLockdown sc.exe -Times 0 -Exactly
    }

    It 'ConvertTo-UdlScStartType' {
        ConvertTo-UdlScStartType -StartType 'Automatic' | Should -Be 'auto'
        ConvertTo-UdlScStartType -StartType 'Manual' | Should -Be 'demand'
        ConvertTo-UdlScStartType -StartType 'Disabled' | Should -Be 'disabled'
        ConvertTo-UdlScStartType -StartType 'AutomaticDelayedStart' | Should -Be 'delayed-auto'
        { ConvertTo-UdlScStartType -StartType 'Strano' } | Should -Throw
    }
}
