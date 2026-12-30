#Requires -Version 7.4
# Test Pester (>= 6.0) di Test-UnderdomeLockdown.ps1 (piano 072, criteri 1, 2, 10).
# REGOLA 6 di CLAUDE.md: lo script gira solo dentro i Mock (LockdownTestSupport.ps1).

BeforeAll {
    . (Join-Path -Path $PSScriptRoot -ChildPath 'LockdownTestSupport.ps1')

    function Invoke-TestLockdown {
        param([hashtable]$Extra = @{})
        $arguments = @{ InstallRoot = $script:Fake.InstallRoot }
        foreach ($key in $Extra.Keys) { $arguments[$key] = $Extra[$key] }
        Set-Variable -Name LASTEXITCODE -Value 0 -Scope Global
        $rows = & $script:TestScript @arguments
        [pscustomobject]@{ Rows = @($rows); ExitCode = $LASTEXITCODE }
    }
}

Describe 'SC-12 / AG-13: verifica dopo il lockdown (criterio 10)' -Tag 'SC-12' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
        Invoke-SetLockdown
        $script:Fake.Writes.Clear()
        $script:Fake.RegExe.Clear()
    }

    It 'tutto applicato e nessun browser: nessun KO, codice di uscita 0, nessuna scrittura' {
        $result = Invoke-TestLockdown

        @($result.Rows | Where-Object { $_.Esito -eq 'KO' }) | Should -BeNullOrEmpty
        $result.ExitCode | Should -Be 0
        $script:Fake.Writes | Should -BeNullOrEmpty
        $script:Fake.RegExe | Should -Be @("load HKU\UnderdomeDefault $(Join-Path $script:Fake.Root 'Default\NTUSER.DAT')", 'unload HKU\UnderdomeDefault')
    }

    It 'ogni riga ha Voce, Esito e Req; le voci di registro portano il requisito' {
        $result = Invoke-TestLockdown

        foreach ($row in $result.Rows) {
            $row.PSObject.Properties.Name | Should -Be @('Voce', 'Esito', 'Req', 'Dettaglio')
        }
        $shell = @($result.Rows | Where-Object { $_.Voce -like 'DefaultUser:*\Shell' })
        $shell.Count | Should -Be 1
        $shell[0].Req | Should -Be 'AG-06'
        $shell[0].Esito | Should -Be 'OK'
        @($result.Rows | Where-Object { $_.Voce -like '*Scancode Map' })[0].Req | Should -Be 'AG-13'
    }

    It 'Chrome installato → riga KO con il nome e codice di uscita 1' {
        $script:Fake.AppPaths.Add('chrome.exe')

        $result = Invoke-TestLockdown

        $row = @($result.Rows | Where-Object { $_.Voce -eq 'Browser Google Chrome' })
        $row.Count | Should -Be 1
        $row[0].Esito | Should -Be 'KO'
        $row[0].Req | Should -Be 'SC-12'
        $result.ExitCode | Should -Be 1
    }

    It 'Edge installato → AVVISO (ammesso se bloccato da AppLocker, piano 073), codice di uscita 0' {
        $script:Fake.Installed.Add('Microsoft Edge')

        $result = Invoke-TestLockdown

        @($result.Rows | Where-Object { $_.Voce -eq 'Browser Microsoft Edge' })[0].Esito | Should -Be 'AVVISO'
        $result.ExitCode | Should -Be 0
    }

    It 'una voce tornata diversa (Shell cambiata) → KO; segreto LSA assente → KO; WebClient riattivato → KO' {
        Set-FakeRegistryValue -Path "Registry::HKEY_USERS\UnderdomeDefault\$($script:LockdownSettings.Shell.Path)" -Name 'Shell' -Kind 'String' -Value 'explorer.exe'
        $script:Fake.Lsa = 'Absent'
        $script:Fake.WebClient.StartType = 'Manual'

        $result = Invoke-TestLockdown

        @($result.Rows | Where-Object { $_.Voce -like 'DefaultUser:*\Shell' })[0].Esito | Should -Be 'KO'
        @($result.Rows | Where-Object { $_.Voce -like 'Segreto LSA*' })[0].Esito | Should -Be 'KO'
        @($result.Rows | Where-Object { $_.Voce -eq 'Servizio WebClient' })[0].Esito | Should -Be 'KO'
        $result.ExitCode | Should -Be 1
    }

    It 'il valore in chiaro DefaultPassword ricomparso → KO senza mostrarne il contenuto' {
        Set-FakeRegistryValue -Path "Registry::HKEY_LOCAL_MACHINE\$($script:LockdownSettings.Winlogon.Path)" -Name 'DefaultPassword' -Kind 'String' -Value 'segreto-da-non-mostrare'

        $result = Invoke-TestLockdown

        $row = @($result.Rows | Where-Object { $_.Voce -like '*\DefaultPassword' })[0]
        $row.Esito | Should -Be 'KO'
        ($result.Rows | Out-String) | Should -Not -Match 'segreto-da-non-mostrare'
    }

    It 'utente amministratore → KO (SC-01, D-04)' {
        $script:Fake.Members['S-1-5-32-544'].Add([pscustomobject]@{ Name = 'PILOTA\Cliente'; SID = [string]$script:Fake.User.SID })

        $result = Invoke-TestLockdown

        @($result.Rows | Where-Object { $_.Voce -eq 'Utente non amministratore' })[0].Esito | Should -Be 'KO'
        $result.ExitCode | Should -Be 1
    }

    It 'con -WhatIf non monta l hive: voci del cliente NON VERIFICATO' {
        $result = Invoke-TestLockdown -Extra @{ WhatIf = $true }

        $script:Fake.RegExe | Should -BeNullOrEmpty
        @($result.Rows | Where-Object { $_.Voce -like 'DefaultUser:*\Shell' })[0].Esito | Should -Be 'NON VERIFICATO'
    }
}

Describe 'D-15: controlli iniziali di Test- (criterio 2)' -Tag 'D-15' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
    }

    It '<Case> → errore prima di montare l hive' -ForEach @(
        @{ Case = 'non amministratore'; Setup = { $script:Fake.IsAdmin = $false }; Message = '*amministratore*' }
        @{ Case = 'servizio dell agente assente'; Setup = { $script:Fake.AgentService = $false }; Message = '*Underdome.Agent*' }
    ) {
        . $Setup
        { & $script:TestScript -InstallRoot $script:Fake.InstallRoot } | Should -Throw -ExpectedMessage $Message
        $script:Fake.RegExe | Should -BeNullOrEmpty
    }
}
