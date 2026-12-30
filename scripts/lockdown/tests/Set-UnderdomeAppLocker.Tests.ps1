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

Describe 'SC-02 / SC-01: gruppo UnderdomeMaintainers (piano 079, criterio 5)' -Tag 'SC-02' {
    BeforeEach {
        Reset-AppLockerState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-AppLockerMock
        # PC dopo il 072: cliente esistente, gruppo dei manutentori non ancora creato, gestore amministratore.
        $script:Fake.User = New-FakeUser
        $script:Fake.MaintainerGroup = $null
        $script:Fake.Members['UnderdomeMaintainers'].Clear()
        $script:Fake.Members['S-1-5-32-544'].Clear()
        $script:Fake.OtherUsers.Clear()
    }

    It 'gruppo assente + -MaintainerUserName Gestore: gruppo creato, gestore aggiunto, regole * per il SID del gruppo in 5 raccolte' {
        $null = Add-FakeMaintainer -InGroup $false
        Invoke-SetAppLocker -Mode Audit -Extra @{ MaintainerUserName = @('Gestore') }

        Should -Invoke -ModuleName UnderdomeLockdown New-LocalGroup -Times 1 -Exactly -ParameterFilter { $Name -eq 'UnderdomeMaintainers' -and $Description.Length -le 48 }
        Should -Invoke -ModuleName UnderdomeLockdown Add-LocalGroupMember -Times 1 -Exactly -ParameterFilter { $Name -eq 'UnderdomeMaintainers' -and [string]@($Member)[0].Name -eq 'Gestore' }
        @($script:Fake.Members['UnderdomeMaintainers'] | ForEach-Object { $_.SID }) | Should -Be @('S-1-5-21-1000-2000-3000-1002')
        $applied = [xml]$script:Fake.LocalPolicy
        foreach ($type in 'Exe', 'Dll', 'Script', 'Msi') {
            $applied.SelectSingleNode("/AppLockerPolicy/RuleCollection[@Type='$type']/FilePathRule[@UserOrGroupSid='$($script:MaintainerGroupSid)' and @Action='Allow']/Conditions/FilePathCondition[@Path='*']") | Should -Not -BeNullOrEmpty -Because $type
        }
        $applied.SelectSingleNode("/AppLockerPolicy/RuleCollection[@Type='Appx']/FilePublisherRule[@UserOrGroupSid='$($script:MaintainerGroupSid)']/Conditions/FilePublisherCondition[@PublisherName='*']") | Should -Not -BeNullOrEmpty
        # Il gruppo si crea prima di applicare il criterio.
        $script:Fake.Writes.IndexOf('New-LocalGroup UnderdomeMaintainers') | Should -BeLessThan $script:Fake.Writes.IndexOf('Set-AppLockerPolicy')
    }

    It '<Case> → errore senza modifiche' -ForEach @(
        @{ Case = 'utente non amministratore'; Setup = { $null = Add-FakeMaintainer -Name 'Ospite' -Sid 'S-1-5-21-1000-2000-3000-1003' -Administrator $false -InGroup $false }; User = 'Ospite'; Message = '*non è membro di Administrators*' }
        @{ Case = 'utente = cliente'; Setup = {}; User = 'Cliente'; Message = '*utente cliente*SC-01*' }
        @{ Case = 'utente inesistente'; Setup = {}; User = 'Nessuno'; Message = '*non è un utente locale*' }
        @{ Case = 'cliente già nel gruppo'; Setup = { $script:Fake.MaintainerGroup = [pscustomobject]@{ Name = 'UnderdomeMaintainers'; SID = $script:MaintainerGroupSid }; $script:Fake.Members['UnderdomeMaintainers'].Add([pscustomobject]@{ Name = 'PILOTA\Cliente'; SID = [string]$script:Fake.User.SID }) }; User = 'Gestore'; Message = '*è nel gruppo UnderdomeMaintainers*' }
    ) {
        $null = Add-FakeMaintainer -InGroup $false
        . $Setup

        { Invoke-SetAppLocker -Mode Audit -Extra @{ MaintainerUserName = @($User) } } | Should -Throw -ExpectedMessage $Message

        Should -Invoke -ModuleName UnderdomeLockdown New-LocalGroup -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Add-LocalGroupMember -Times 0 -Exactly
        Assert-NoAppLockerWrite
    }

    It 'Enforce con gruppo senza amministratori abilitati → arresto prima di qualunque modifica e di Set-AppLockerPolicy' {
        $null = Add-FakeMaintainer -Enabled $false

        { Invoke-SetAppLocker -Mode Enforce } | Should -Throw -ExpectedMessage '*UnderdomeMaintainers*nessun amministratore locale abilitato*paragrafo 3*'

        Assert-NoAppLockerWrite
    }

    It 'Enforce con membro non ammesso (<Case>) accanto al gestore → arresto prima di qualunque modifica (piano 079, m1)' -Tag 'SC-01' -ForEach @(
        @{ Case = 'Users'; Name = 'BUILTIN\Users'; Sid = 'S-1-5-32-545'; Message = '*UnderdomeMaintainers*membri non ammessi*BUILTIN\Users*gruppo ben noto*' }
        @{ Case = 'INTERACTIVE'; Name = 'NT AUTHORITY\INTERACTIVE'; Sid = 'S-1-5-4'; Message = '*INTERACTIVE*gruppo ben noto*' }
        @{ Case = 'Authenticated Users'; Name = 'NT AUTHORITY\Authenticated Users'; Sid = 'S-1-5-11'; Message = '*Authenticated Users*gruppo ben noto*' }
        @{ Case = 'Everyone'; Name = 'Everyone'; Sid = 'S-1-1-0'; Message = '*Everyone*gruppo ben noto*' }
        @{ Case = 'gruppo locale'; Name = 'PILOTA\Altri'; Sid = 'S-1-5-21-1000-2000-3000-1030'; Message = '*PILOTA\Altri*non è un utente locale*' }
        @{ Case = 'account di dominio'; Name = 'SALA\mario'; Sid = 'S-1-5-21-9-8-7-1105'; Message = '*SALA\mario*non è un utente locale*' }
    ) {
        $null = Add-FakeMaintainer
        $script:Fake.Members['UnderdomeMaintainers'].Add([pscustomobject]@{ Name = $Name; SID = $Sid })

        { Invoke-SetAppLocker -Mode Enforce } | Should -Throw -ExpectedMessage $Message

        Should -Invoke -ModuleName UnderdomeLockdown New-LocalGroup -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Add-LocalGroupMember -Times 0 -Exactly
        Assert-NoAppLockerWrite
    }

    It 'Enforce con un utente disabilitato o non amministratore accanto al gestore → arresto (piano 079, m1)' -Tag 'SC-01' -ForEach @(
        @{ Case = 'disabilitato'; Administrator = $true; Enabled = $false; Message = '*Vecchio*disabilitato*' }
        @{ Case = 'non amministratore'; Administrator = $false; Enabled = $true; Message = '*Vecchio*non è membro di Administrators*' }
    ) {
        $null = Add-FakeMaintainer
        $null = Add-FakeMaintainer -Name 'Vecchio' -Sid 'S-1-5-21-1000-2000-3000-1004' -Administrator $Administrator -Enabled $Enabled

        { Invoke-SetAppLocker -Mode Enforce } | Should -Throw -ExpectedMessage $Message

        Assert-NoAppLockerWrite
    }

    It 'Audit con Users nel gruppo accanto al gestore: avviso, criterio applicato (piano 079, m1)' -Tag 'SC-01' {
        $null = Add-FakeMaintainer
        $script:Fake.Members['UnderdomeMaintainers'].Add([pscustomobject]@{ Name = 'BUILTIN\Users'; SID = 'S-1-5-32-545' })

        Invoke-SetAppLocker -Mode Audit

        ($script:Fake.Warnings -join "`n") | Should -Match 'UnderdomeMaintainers contiene membri non ammessi.*BUILTIN\\Users.*prima di -Mode Enforce'
        Should -Invoke -ModuleName UnderdomeLockdown Set-UdlLocalAppLockerPolicy -Times 1 -Exactly
    }

    It 'Enforce con gruppo assente e senza -MaintainerUserName → arresto, nessun gruppo creato' {
        { Invoke-SetAppLocker -Mode Enforce } | Should -Throw -ExpectedMessage '*nessun amministratore locale abilitato*'
        Should -Invoke -ModuleName UnderdomeLockdown New-LocalGroup -Times 0 -Exactly
        Assert-NoAppLockerWrite
    }

    It 'Enforce con gruppo assente e -MaintainerUserName Gestore: consentito (il gestore conta già)' {
        $null = Add-FakeMaintainer -InGroup $false
        Invoke-SetAppLocker -Mode Enforce -Extra @{ MaintainerUserName = @('Gestore') }
        Should -Invoke -ModuleName UnderdomeLockdown Set-UdlLocalAppLockerPolicy -Times 1 -Exactly
    }

    It 'Audit con gruppo vuoto: solo un avviso, criterio applicato' {
        Invoke-SetAppLocker -Mode Audit

        ($script:Fake.Warnings -join "`n") | Should -Match 'UnderdomeMaintainers non contiene nessun amministratore'
        Should -Invoke -ModuleName UnderdomeLockdown Set-UdlLocalAppLockerPolicy -Times 1 -Exactly
    }

    It '-WhatIf con gruppo assente: nessuna modifica, il criterio non si genera (avviso)' {
        $null = Add-FakeMaintainer -InGroup $false
        Invoke-SetAppLocker -Mode Audit -Extra @{ WhatIf = $true; MaintainerUserName = @('Gestore') }

        Should -Invoke -ModuleName UnderdomeLockdown New-LocalGroup -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Add-LocalGroupMember -Times 0 -Exactly
        Assert-NoAppLockerWrite
        ($script:Fake.Warnings -join "`n") | Should -Match 'non ancora creato'
    }

    It 'seconda esecuzione con lo stesso -MaintainerUserName: nessuna scrittura (NF-08)' -Tag 'NF-08' {
        $null = Add-FakeMaintainer -InGroup $false
        Invoke-SetAppLocker -Mode Audit -Extra @{ MaintainerUserName = @('Gestore') }
        $script:Fake.Writes.Clear()

        Invoke-SetAppLocker -Mode Audit -Extra @{ MaintainerUserName = @('Gestore') }

        $script:Fake.Writes | Should -BeNullOrEmpty
    }
}
