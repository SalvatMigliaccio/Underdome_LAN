#Requires -Version 7.4
# Test Pester (>= 6.0) di Uninstall-UnderdomeStation.ps1 (piano 046).
# REGOLA 6 di CLAUDE.md: lo script gira solo dentro i Mock. Servizi e registro eventi sono simulati;
# le cartelle cancellate sono solo in TestDrive.

BeforeAll {
    . (Join-Path -Path $PSScriptRoot -ChildPath 'StationTestSupport.ps1')
    $script:uninstallScript = Join-Path -Path (Get-StationScriptFolder) -ChildPath 'Uninstall-UnderdomeStation.ps1'
    $script:uninstallContent = Get-Content -LiteralPath $script:uninstallScript -Raw
    . ([scriptblock]::Create((Get-StationFunctionDefinition -Path $script:uninstallScript)))

    function Initialize-TestInstallation {
        param(
            [Parameter(Mandatory)][string]$Root,
            [switch]$WithoutMarker
        )
        $null = New-TestStationPackage -Path $Root
        if (-not $WithoutMarker) {
            Set-Content -LiteralPath (Join-Path $Root '.underdome-station') -Value 'marcatore' -Encoding utf8NoBOM
        }
        $Root
    }

    function Initialize-TestDataRoot {
        param([Parameter(Mandatory)][string]$Path)
        $null = New-Item -ItemType Directory -Path (Join-Path $Path 'Agent') -Force
        Set-Content -LiteralPath (Join-Path $Path 'Agent/agent.db') -Value 'journal' -Encoding utf8NoBOM
        $Path
    }

    function Initialize-UninstallMock {
        Mock Test-IsAdministrator { $true }
        Mock Get-Service { [pscustomobject]@{ Name = 'Underdome.Agent'; Status = 'Running' } }
        Mock Stop-Service {}
        Mock Remove-Service {}
        Mock Test-StationEventSource { $true }
        Mock Unregister-StationEventSource {}
        Mock Write-Warning {}
        Mock Write-Information {}
    }
}

Describe 'Regola 6: con -WhatIf Uninstall-UnderdomeStation non modifica nulla (criterio 1)' {
    BeforeEach {
        $script:root = Initialize-TestInstallation -Root (Join-Path $TestDrive "install-$([guid]::NewGuid().ToString('N'))")
        $script:data = Initialize-TestDataRoot -Path (Join-Path $TestDrive "data-$([guid]::NewGuid().ToString('N'))")
        Initialize-UninstallMock
        Mock Remove-Item {}
    }

    It 'nessun servizio, cartella o sorgente del registro eventi viene toccato' {
        & $script:uninstallScript -InstallRoot $script:root -DataRoot $script:data -RemoveData -WhatIf

        Should -Invoke Stop-Service -Times 0 -Exactly
        Should -Invoke Remove-Service -Times 0 -Exactly
        Should -Invoke Remove-Item -Times 0 -Exactly
        Should -Invoke Unregister-StationEventSource -Times 0 -Exactly
        $script:root | Should -Exist
        $script:data | Should -Exist
    }
}

Describe 'NF-08: disinstallazione simulata, dati conservati salvo -RemoveData (criterio 5)' {
    BeforeEach {
        $script:root = Initialize-TestInstallation -Root (Join-Path $TestDrive "install-$([guid]::NewGuid().ToString('N'))")
        $script:data = Initialize-TestDataRoot -Path (Join-Path $TestDrive "data-$([guid]::NewGuid().ToString('N'))")
        Initialize-UninstallMock
    }

    It 'senza -RemoveData: arresta e rimuove il servizio, rimuove i programmi e lascia i dati' {
        & $script:uninstallScript -InstallRoot $script:root -DataRoot $script:data -Confirm:$false

        Should -Invoke Stop-Service -Times 1 -Exactly -ParameterFilter { $Name -eq 'Underdome.Agent' }
        Should -Invoke Remove-Service -Times 1 -Exactly -ParameterFilter { $Name -eq 'Underdome.Agent' }
        $script:root | Should -Not -Exist
        Join-Path $script:data 'Agent/agent.db' | Should -Exist
        Should -Invoke Write-Information -Times 1 -Exactly -ParameterFilter { [string]$MessageData -match '-RemoveData' }
    }

    It 'con -RemoveData rimuove anche la cartella dei dati' {
        & $script:uninstallScript -InstallRoot $script:root -DataRoot $script:data -RemoveData -Confirm:$false

        $script:root | Should -Not -Exist
        $script:data | Should -Not -Exist
    }

    It 'rimuove le sorgenti Underdome.Agent e Underdome.Shell del registro eventi' {
        & $script:uninstallScript -InstallRoot $script:root -DataRoot $script:data -Confirm:$false

        Should -Invoke Unregister-StationEventSource -Times 1 -Exactly -ParameterFilter { $Name -eq 'Underdome.Agent' }
        Should -Invoke Unregister-StationEventSource -Times 1 -Exactly -ParameterFilter { $Name -eq 'Underdome.Shell' }
    }

    It 'legge il nome del servizio da Agent:ServiceName installato (NF-09)' {
        $root = Join-Path $TestDrive "install-nome-$([guid]::NewGuid().ToString('N'))"
        $null = New-TestStationPackage -Path $root -ServiceName 'Underdome.Agent.Prova'
        Set-Content -LiteralPath (Join-Path $root '.underdome-station') -Value 'marcatore' -Encoding utf8NoBOM

        & $script:uninstallScript -InstallRoot $root -DataRoot $script:data -Confirm:$false

        Should -Invoke Remove-Service -Times 1 -Exactly -ParameterFilter { $Name -eq 'Underdome.Agent.Prova' }
    }

    It 'servizio già fermo: non lo arresta ma lo rimuove; servizio assente: nessun errore' {
        Mock Get-Service { [pscustomobject]@{ Name = 'Underdome.Agent'; Status = 'Stopped' } }
        & $script:uninstallScript -InstallRoot $script:root -DataRoot $script:data -Confirm:$false
        Should -Invoke Stop-Service -Times 0 -Exactly
        Should -Invoke Remove-Service -Times 1 -Exactly

        Mock Get-Service { $null }
        { & $script:uninstallScript -InstallRoot $script:root -DataRoot $script:data -ServiceName 'Underdome.Agent' -Confirm:$false } |
            Should -Not -Throw
    }

    It 'senza marcatore rimuove solo Agent, Shell e ClientUi e lascia gli altri file' {
        $root = Initialize-TestInstallation -Root (Join-Path $TestDrive "install-senza-$([guid]::NewGuid().ToString('N'))") -WithoutMarker
        Set-Content -LiteralPath (Join-Path $root 'altro.txt') -Value 'non nostro' -Encoding utf8NoBOM

        & $script:uninstallScript -InstallRoot $root -DataRoot $script:data -ServiceName 'Underdome.Agent' -Confirm:$false

        Join-Path $root 'altro.txt' | Should -Exist
        Join-Path $root 'Agent' | Should -Not -Exist
        Join-Path $root 'Shell' | Should -Not -Exist
        Join-Path $root 'ClientUi' | Should -Not -Exist
        Should -Invoke Write-Warning -Times 1 -Exactly
    }
}

Describe 'Sicurezza della disinstallazione' {
    BeforeEach {
        Initialize-UninstallMock
        Mock Remove-Item {}
    }

    It 'si ferma se non gira come amministratore' {
        Mock Test-IsAdministrator { $false }

        { & $script:uninstallScript -InstallRoot (Join-Path $TestDrive 'x') -ServiceName 'Underdome.Agent' -Confirm:$false } |
            Should -Throw -ExpectedMessage '*amministratore*'
        Should -Invoke Remove-Service -Times 0 -Exactly
        Should -Invoke Remove-Item -Times 0 -Exactly
    }

    It 'rifiuta <Parameter> <Case>' -ForEach @(
        @{ Parameter = '-InstallRoot'; Case = 'uguale a Program Files'; Splat = @{ InstallRoot = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles); ServiceName = 'Underdome.Agent' } }
        @{ Parameter = '-InstallRoot'; Case = 'radice di unità'; Splat = @{ InstallRoot = [System.IO.Path]::GetPathRoot([Environment]::SystemDirectory); ServiceName = 'Underdome.Agent' } }
        @{ Parameter = '-InstallRoot'; Case = 'relativo'; Splat = @{ InstallRoot = 'Underdome'; ServiceName = 'Underdome.Agent' } }
        @{ Parameter = '-DataRoot'; Case = 'uguale a ProgramData'; Splat = @{ DataRoot = [Environment]::GetFolderPath([Environment+SpecialFolder]::CommonApplicationData); ServiceName = 'Underdome.Agent'; RemoveData = $true } }
    ) {
        $splat = $Splat.Clone()
        if (-not $splat.ContainsKey('InstallRoot')) {
            # $TestDrive non esiste durante la scoperta dei casi: si aggiunge qui.
            $splat['InstallRoot'] = Join-Path $TestDrive 'nessuna'
        }
        { & $script:uninstallScript @splat -Confirm:$false } | Should -Throw -ExpectedMessage "*$Parameter*"
        Should -Invoke Remove-Item -Times 0 -Exactly
    }

    It 'non tocca utenti, shell di Windows o criteri (M6)' {
        $script:uninstallContent | Should -Not -Match '(?i)\b(Remove-LocalUser|Set-LocalUser|Remove-LocalGroupMember|Set-ExecutionPolicy)\b'
        $script:uninstallContent | Should -Not -Match '(?i)Winlogon|AutoAdminLogon|\\Policies\\|AppLocker|Set-ItemProperty'
    }
}

Describe 'NF-08: rimozione del segnaposto SessionHost (piano 072, criterio 12)' -Tag 'NF-08' {
    BeforeEach {
        $script:data = Initialize-TestDataRoot -Path (Join-Path $TestDrive "data-$([guid]::NewGuid().ToString('N'))")
        Initialize-UninstallMock
    }

    It 'con il marcatore la cartella d installazione sparisce, SessionHost compresa' {
        $root = Initialize-TestInstallation -Root (Join-Path $TestDrive "install-$([guid]::NewGuid().ToString('N'))")
        Join-Path $root 'SessionHost/Underdome.SessionHost.exe' | Should -Exist

        & $script:uninstallScript -InstallRoot $root -DataRoot $script:data -ServiceName 'Underdome.Agent' -Confirm:$false

        Join-Path $root 'SessionHost' | Should -Not -Exist
    }

    It 'senza marcatore rimuove anche SessionHost e lascia gli altri file' {
        $root = Initialize-TestInstallation -Root (Join-Path $TestDrive "install-sh-$([guid]::NewGuid().ToString('N'))") -WithoutMarker
        Set-Content -LiteralPath (Join-Path $root 'altro.txt') -Value 'non nostro' -Encoding utf8NoBOM

        & $script:uninstallScript -InstallRoot $root -DataRoot $script:data -ServiceName 'Underdome.Agent' -Confirm:$false

        Join-Path $root 'SessionHost' | Should -Not -Exist
        Join-Path $root 'altro.txt' | Should -Exist
    }
}

Describe 'NF-08: -RemoveData non cancella un backup attivo del lockdown (piano 080, M-7, criterio 4)' -Tag 'NF-08' {
    BeforeEach {
        $script:root = Initialize-TestInstallation -Root (Join-Path $TestDrive "install-$([guid]::NewGuid().ToString('N'))")
        $script:data = Initialize-TestDataRoot -Path (Join-Path $TestDrive "data-$([guid]::NewGuid().ToString('N'))")
        $script:lockdown = Join-Path $script:data 'Lockdown'
        $null = New-Item -ItemType Directory -Path $script:lockdown -Force
        Initialize-UninstallMock
    }

    It 'con Lockdown\<File> → arresto con il messaggio, nessuna rimozione (servizio, programmi, sorgenti, dati)' -ForEach @(
        @{ File = 'backup.json' }
        @{ File = 'applocker-backup.json' }
    ) {
        Set-Content -LiteralPath (Join-Path $script:lockdown $File) -Value '{}' -Encoding utf8NoBOM
        Mock Remove-Item {}

        { & $script:uninstallScript -InstallRoot $script:root -DataRoot $script:data -RemoveData -Confirm:$false } |
            Should -Throw -ExpectedMessage "*$File*Remove-UnderdomeLockdown.ps1*Nessuna modifica eseguita*"

        Should -Invoke Stop-Service -Times 0 -Exactly
        Should -Invoke Remove-Service -Times 0 -Exactly
        Should -Invoke Remove-Item -Times 0 -Exactly
        Should -Invoke Unregister-StationEventSource -Times 0 -Exactly
        $script:root | Should -Exist
        Join-Path $script:lockdown $File | Should -Exist
    }

    It 'con i soli archivi (backup-<data>.json, applocker-backup-<data>.json) → disinstallazione completa' {
        Set-Content -LiteralPath (Join-Path $script:lockdown 'backup-20261230T101500Z.json') -Value '{}' -Encoding utf8NoBOM
        Set-Content -LiteralPath (Join-Path $script:lockdown 'applocker-backup-20261230T101000Z.json') -Value '{}' -Encoding utf8NoBOM

        & $script:uninstallScript -InstallRoot $script:root -DataRoot $script:data -RemoveData -Confirm:$false

        Should -Invoke Remove-Service -Times 1 -Exactly
        $script:root | Should -Not -Exist
        $script:data | Should -Not -Exist
    }

    It 'senza -RemoveData nessun controllo: disinstallazione e dati (backup compreso) conservati come oggi' {
        Set-Content -LiteralPath (Join-Path $script:lockdown 'backup.json') -Value '{}' -Encoding utf8NoBOM

        & $script:uninstallScript -InstallRoot $script:root -DataRoot $script:data -Confirm:$false

        Should -Invoke Remove-Service -Times 1 -Exactly
        $script:root | Should -Not -Exist
        Join-Path $script:lockdown 'backup.json' | Should -Exist
    }

    It 'nomi dei backup coerenti con scripts/lockdown (BackupFolder, BackupFile, BackupFile di AppLocker)' {
        $station = Import-PowerShellDataFile -LiteralPath (Join-Path (Get-StationScriptFolder) 'UnderdomeStation.psd1')
        $lockdownFolder = Join-Path (Split-Path -Parent (Get-StationScriptFolder)) 'lockdown'
        $lockdownSettings = Import-PowerShellDataFile -LiteralPath (Join-Path $lockdownFolder 'UnderdomeLockdown.psd1')
        $appLockerSettings = Import-PowerShellDataFile -LiteralPath (Join-Path $lockdownFolder 'UnderdomeAppLocker.psd1')

        Split-Path -Leaf $lockdownSettings.BackupFolder | Should -Be $station.LockdownBackup.Folder
        @($station.LockdownBackup.Files) | Should -Contain $lockdownSettings.BackupFile
        @($station.LockdownBackup.Files) | Should -Contain $appLockerSettings.BackupFile
    }
}
