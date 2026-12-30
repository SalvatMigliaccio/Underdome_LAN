#Requires -Version 7.4
# Test Pester (>= 6.0) di Get-UnderdomeAppLockerReport.ps1 (piano 073, criterio 5).
# REGOLA 6 di CLAUDE.md: Get-WinEvent è simulato con eventi finti; il CSV si scrive solo in TestDrive.

BeforeAll {
    . (Join-Path -Path $PSScriptRoot -ChildPath 'AppLockerTestSupport.ps1')

    function Initialize-EventMock {
        Mock -ModuleName UnderdomeLockdown Get-WinEvent {
            if ($FilterHashtable.LogName -eq 'Microsoft-Windows-AppLocker/EXE and DLL') {
                return @($Fake.Events | Where-Object { $_.Id -in 8003, 8004 -and $_.TimeCreated -ge $FilterHashtable.StartTime -and $_.TimeCreated -le $FilterHashtable.EndTime })
            }
            if ($FilterHashtable.LogName -eq 'Microsoft-Windows-AppLocker/Packaged app-Execution') {
                return @($Fake.Events | Where-Object { $_.Id -in 8021, 8022 })
            }
            # Come Windows quando un registro non ha eventi nel periodo.
            throw [System.Management.Automation.ErrorRecord]::new([System.Exception]::new('No events were found that match the specified selection criteria.'),
                'NoMatchingEventsFound,Microsoft.PowerShell.Commands.GetWinEventCommand', [System.Management.Automation.ErrorCategory]::ObjectNotFound, $null)
        }
    }

    function Read-ReportCsv {
        $file = @(Get-ChildItem -LiteralPath $script:Fake.ReportFolder -Filter 'applocker-report-*.csv')
        $file.Count | Should -Be 1
        $bytes = [System.IO.File]::ReadAllBytes($file[0].FullName)
        @($bytes[0..2]) -join ',' | Should -Be '239,187,191' -Because 'UTF-8 con BOM per Excel'
        @(Import-Csv -LiteralPath $file[0].FullName -Delimiter ';' -Encoding utf8)
    }
}

Describe 'SC-03: rapporto CSV raggruppato degli eventi del periodo (criterio 5)' -Tag 'SC-03' {
    BeforeEach {
        Reset-AppLockerState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-AppLockerMock
        Initialize-EventMock
    }

    It 'eventi 8003, 8004 e 8021 → righe raggruppate per percorso, editore, utente e raccolta, con conteggi' {
        $steamUpdater = '%OSDRIVE%\USERS\CLIENTE\APPDATA\LOCAL\TEMP\STEAMSETUP.EXE'
        $discord = 'O=DISCORD INC., L=SAN FRANCISCO, S=CALIFORNIA, C=US\DISCORD\DISCORD.EXE\1.0.9001.0'
        foreach ($i in 1..3) { $script:Fake.Events.Add((New-FakeAppLockerEvent -Id 8003 -Path $steamUpdater -Time (Get-Date).AddMinutes(-30 - $i))) }
        $script:Fake.Events.Add((New-FakeAppLockerEvent -Id 8003 -Path '%OSDRIVE%\USERS\CLIENTE\APPDATA\LOCAL\DISCORD\APP-1.0.9001\DISCORD.EXE' -Fqbn $discord))
        $script:Fake.Events.Add((New-FakeAppLockerEvent -Id 8003 -Path '%OSDRIVE%\USERS\CLIENTE\APPDATA\LOCAL\DISCORD\APP-1.0.9002\DISCORD.EXE' -Fqbn ($discord -replace '9001', '9002')))
        $script:Fake.Events.Add((New-FakeAppLockerEvent -Id 8004 -Path '%SYSTEM32%\CMD.EXE' -Fqbn 'O=MICROSOFT CORPORATION, L=REDMOND, S=WASHINGTON, C=US\MICROSOFT® WINDOWS® OPERATING SYSTEM\CMD.EXE\10.0.26100.1'))
        $script:Fake.Events.Add((New-FakeAppLockerEvent -Id 8004 -Path '%SYSTEM32%\CMD.EXE' -Fqbn 'O=MICROSOFT CORPORATION, L=REDMOND, S=WASHINGTON, C=US\MICROSOFT® WINDOWS® OPERATING SYSTEM\CMD.EXE\10.0.26100.1'))
        $script:Fake.Events.Add((New-FakeAppLockerEvent -Id 8021 -Policy 'APPX' -Path '-' -Fqbn 'CN=MICROSOFT CORPORATION, O=MICROSOFT CORPORATION, L=REDMOND, S=WASHINGTON, C=US\MICROSOFT.WINDOWS.PHOTOS\*\1.0.0.0'))
        # Fuori dal periodo: non compare.
        $script:Fake.Events.Add((New-FakeAppLockerEvent -Id 8003 -Path '%OSDRIVE%\VECCHIO.EXE' -Time (Get-Date).AddDays(-3)))

        $rows = @(Invoke-AppLockerReport)

        $rows.Count | Should -Be 5
        $csv = Read-ReportCsv
        $csv.Count | Should -Be 5
        @($csv[0].PSObject.Properties.Name) -join ',' | Should -Be 'Raccolta,Evento,Esito,Percorso,Editore,Prodotto,File,Versioni,Utente,Conteggio,Primo,Ultimo,Suggerimento'
        $steam = @($csv | Where-Object { $_.Percorso -eq $steamUpdater })
        $steam.Count | Should -Be 1
        $steam[0].Conteggio | Should -Be '3'
        $steam[0].Esito | Should -Be 'Audit'
        $steam[0].Raccolta | Should -Be 'EXE'
        $steam[0].Suggerimento | Should -Match 'Cartella del cliente'
        $steam[0].Utente | Should -Match 'S-1-5-21-1000-2000-3000-1001'
        $cmd = @($csv | Where-Object { $_.Percorso -eq '%SYSTEM32%\CMD.EXE' })
        $cmd[0].Conteggio | Should -Be '2'
        $cmd[0].Esito | Should -Be 'Bloccato'
        $cmd[0].Editore | Should -Be 'O=MICROSOFT CORPORATION, L=REDMOND, S=WASHINGTON, C=US'
        $cmd[0].File | Should -Be 'CMD.EXE'
        $cmd[0].Prodotto | Should -Be 'MICROSOFT® WINDOWS® OPERATING SYSTEM'
        @($csv | Where-Object { $_.Editore -like 'O=DISCORD*' }).Count | Should -Be 2
        $appx = @($csv | Where-Object { $_.Evento -eq '8021' })
        $appx[0].Percorso | Should -Be 'MICROSOFT.WINDOWS.PHOTOS'
        $appx[0].Raccolta | Should -Be 'APPX'
        @($csv | Where-Object { $_.Percorso -like '*VECCHIO*' }).Count | Should -Be 0
        $rows[0].Conteggio | Should -Be 3 -Because 'ordinato per conteggio decrescente'
    }

    It 'nessun evento nel periodo: avviso e CSV con la sola intestazione' {
        $rows = @(Invoke-AppLockerReport)
        $rows.Count | Should -Be 0
        ($script:Fake.Warnings -join "`n") | Should -Match 'Nessun evento'
        $file = @(Get-ChildItem -LiteralPath $script:Fake.ReportFolder -Filter 'applocker-report-*.csv')
        (Get-Content -LiteralPath $file[0].FullName -Raw).Trim() | Should -BeLike 'Raccolta;Evento;Esito;*Suggerimento'
    }

    It '-WhatIf: nessun file, nessuna cartella' {
        $script:Fake.Events.Add((New-FakeAppLockerEvent -Id 8003 -Path '%OSDRIVE%\X.EXE'))
        $null = Invoke-AppLockerReport -Extra @{ WhatIf = $true }
        $script:Fake.ReportFolder | Should -Not -Exist
    }

    It 'errore diverso da "nessun evento" → si ferma' {
        Mock -ModuleName UnderdomeLockdown Get-WinEvent { throw [System.UnauthorizedAccessException]::new('accesso negato') }
        { Invoke-AppLockerReport } | Should -Throw -ExpectedMessage '*accesso negato*'
    }

    It 'controlli iniziali: non amministratore o servizio dell agente assente → errore senza leggere gli eventi' {
        $script:Fake.IsAdmin = $false
        { Invoke-AppLockerReport } | Should -Throw -ExpectedMessage '*amministratore*'
        $script:Fake.IsAdmin = $true
        $script:Fake.AgentService = $false
        { Invoke-AppLockerReport } | Should -Throw -ExpectedMessage '*Underdome.Agent*'
        Should -Invoke -ModuleName UnderdomeLockdown Get-WinEvent -Times 0 -Exactly
    }

    It '-OutputPath relativo o -Since nel futuro → errore' {
        { Invoke-AppLockerReport -Extra @{ OutputPath = 'rapporti' } } | Should -Throw -ExpectedMessage '*non è una cartella utilizzabile*'
        { Invoke-AppLockerReport -Extra @{ Since = (Get-Date).AddDays(1) } } | Should -Throw -ExpectedMessage '*futuro*'
    }

    It 'il rapporto non modifica il criterio né i servizi' {
        $script:Fake.Events.Add((New-FakeAppLockerEvent -Id 8003 -Path '%OSDRIVE%\X.EXE'))
        $null = Invoke-AppLockerReport
        Should -Invoke -ModuleName UnderdomeLockdown Set-UdlLocalAppLockerPolicy -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Invoke-UdlScExe -Times 0 -Exactly
        $script:Fake.Writes.Count | Should -Be 0
    }
}
