#Requires -Version 7.4
# Test Pester (>= 6.0) di Test-UnderdomeAppLockerDenyList.ps1 (piano 079, par. 5.3, criterio 4).
# REGOLA 6 di CLAUDE.md: lo script gira solo dentro i Mock (AppLockerTestSupport.ps1). Get-AppLockerFileInformation è
# raggiunto solo dal wrapper Get-UdlAppLockerFileInformation, simulato; le cartelle cercate stanno in TestDrive.

BeforeAll {
    . (Join-Path -Path $PSScriptRoot -ChildPath 'AppLockerTestSupport.ps1')

    function Invoke-DenyList {
        param([hashtable]$Extra = @{})
        $arguments = @{ InstallRoot = $script:Fake.InstallRoot }
        foreach ($key in $Extra.Keys) { $arguments[$key] = $Extra[$key] }
        Set-Variable -Name LASTEXITCODE -Value 0 -Scope Global
        $rows = & $script:DenyListScript @arguments
        [pscustomobject]@{ Rows = @($rows); ExitCode = $LASTEXITCODE }
    }

    function Assert-NoWrite {
        Should -Invoke -ModuleName UnderdomeLockdown Set-UdlLocalAppLockerPolicy -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Invoke-UdlScExe -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Start-Service -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown New-LocalGroup -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Add-LocalGroupMember -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Write-UdlLockdownFile -Times 0 -Exactly
        $script:Fake.Writes.Count | Should -Be 0
    }
}

Describe 'D-15: verifica dei nomi dei divieti per editore (piano 079, criterio 4)' -Tag 'D-15' {
    BeforeEach {
        Reset-AppLockerState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-AppLockerMock
        $publisher = $script:Fake.AppLockerSettingsForTest.MicrosoftPublisherName
        $system32 = Join-Path $script:Fake.Root 'Windows\System32'
        $powershell = Join-Path $script:Fake.Root 'PowerShell\7'
        $null = New-Item -ItemType Directory -Path $system32, $powershell -Force
        foreach ($file in @((Join-Path $system32 'cmd.exe'), (Join-Path $powershell 'pwsh.exe'))) {
            Set-Content -LiteralPath $file -Value 'finto' -Encoding utf8NoBOM
        }
        $script:Fake.AppLockerSettingsForTest.DeniedWindowsToolPaths = @()
        $script:Fake.AppLockerSettingsForTest.DeniedMicrosoftBinaries = @(
            @{ BinaryName = 'CMD.EXE'; Collections = @('Exe'); Source = 'Windows' }
            @{ BinaryName = 'PWSH.EXE'; Collections = @('Exe'); Source = 'Windows' }
            @{ BinaryName = 'KILL.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        )
        $script:Fake | Add-Member -NotePropertyName SearchFolders -NotePropertyValue @($system32, $powershell) -Force
        $script:Fake | Add-Member -NotePropertyName FileInfo -NotePropertyValue @{
            'cmd.exe'  = [pscustomobject]@{ Signed = $true; PublisherName = $publisher; BinaryName = 'CMD.EXE' }
            'pwsh.exe' = [pscustomobject]@{ Signed = $true; PublisherName = $publisher; BinaryName = 'PWSH.DLL' }
        } -Force
        Mock -ModuleName UnderdomeLockdown Get-UdlDenyListSearchFolder { $Fake.SearchFolders }
        Mock -ModuleName UnderdomeLockdown Get-UdlAppLockerFileInformation { $Fake.FileInfo[(Split-Path -Leaf $Path)] }
        Mock -ModuleName UnderdomeLockdown Write-UdlLockdownFile { throw 'Test: scrittura vietata.' }
    }

    It 'nome uguale → OK; nome diverso → KO con il valore letto; file assente → ASSENTE; codice di uscita 1; nessuna scrittura' {
        $result = Invoke-DenyList

        $cmd = @($result.Rows | Where-Object { $_.Voce -eq 'CMD.EXE' })
        $cmd.Count | Should -Be 1
        $cmd[0].Esito | Should -Be 'OK'
        $cmd[0].File | Should -BeLike '*System32\cmd.exe'
        $pwsh = @($result.Rows | Where-Object { $_.Voce -eq 'PWSH.EXE' })[0]
        $pwsh.Esito | Should -Be 'KO'
        $pwsh.Letto | Should -BeLike '*PWSH.DLL'
        $pwsh.Dettaglio | Should -BeLike "*'PWSH.DLL' invece di 'PWSH.EXE'*"
        $kill = @($result.Rows | Where-Object { $_.Voce -eq 'KILL.EXE' })[0]
        $kill.Esito | Should -Be 'ASSENTE'
        $kill.File | Should -BeNullOrEmpty
        $result.ExitCode | Should -Be 1
        ($script:Fake.Information -join "`n") | Should -Match '1 OK, 1 KO, 1 ASSENTE'
        Assert-NoWrite
    }

    It 'nomi corretti nel psd1 (FileName per il nome su disco) → nessun KO, codice di uscita 0' {
        $script:Fake.AppLockerSettingsForTest.DeniedMicrosoftBinaries[1] = @{ BinaryName = 'PWSH.DLL'; FileName = 'pwsh.exe'; Collections = @('Exe'); Source = 'Windows' }

        $result = Invoke-DenyList

        @($result.Rows | Where-Object { $_.Esito -eq 'KO' }) | Should -BeNullOrEmpty
        @($result.Rows | Where-Object { $_.Voce -eq 'PWSH.DLL' })[0].Esito | Should -Be 'OK'
        $result.ExitCode | Should -Be 0
        Assert-NoWrite
    }

    It 'editore diverso o file non firmato → KO' {
        $script:Fake.FileInfo['cmd.exe'] = [pscustomobject]@{ Signed = $true; PublisherName = 'O=ALTRO, C=US'; BinaryName = 'CMD.EXE' }
        $script:Fake.FileInfo['pwsh.exe'] = [pscustomobject]@{ Signed = $false; PublisherName = ''; BinaryName = '' }

        $result = Invoke-DenyList

        @($result.Rows | Where-Object { $_.Voce -eq 'CMD.EXE' })[0].Dettaglio | Should -BeLike "*editore 'O=ALTRO, C=US'*"
        @($result.Rows | Where-Object { $_.Voce -eq 'PWSH.EXE' })[0].Dettaglio | Should -BeLike '*non firmato*'
        $result.ExitCode | Should -Be 1
    }

    It 'stesso file trovato da una cartella e da DeniedWindowsToolPaths: una sola riga' {
        Mock -ModuleName UnderdomeLockdown ConvertFrom-UdlAppLockerPathVariable { Join-Path $Fake.SearchFolders[0] 'cmd.exe' }
        $script:Fake.AppLockerSettingsForTest.DeniedWindowsToolPaths = @('%SYSTEM32%\cmd.exe')

        $result = Invoke-DenyList

        @($result.Rows | Where-Object { $_.Voce -eq 'CMD.EXE' }).Count | Should -Be 1
    }

    It '<Case> → errore prima di leggere i file' -ForEach @(
        @{ Case = 'non amministratore'; Setup = { $script:Fake.IsAdmin = $false }; Message = '*amministratore*' }
        @{ Case = 'servizio dell agente assente'; Setup = { $script:Fake.AgentService = $false }; Message = '*Underdome.Agent*' }
        @{ Case = 'modulo AppLocker assente'; Setup = { $script:Fake.AppLockerAvailable = $false }; Message = '*modulo AppLocker*' }
    ) {
        . $Setup
        { Invoke-DenyList } | Should -Throw -ExpectedMessage $Message
        Should -Invoke -ModuleName UnderdomeLockdown Get-UdlAppLockerFileInformation -Times 0 -Exactly
        Assert-NoWrite
    }
}

Describe 'D-15: Test-UnderdomeAppLockerDenyList.ps1 è in sola lettura' -Tag 'D-15' {
    It 'non chiama comandi che modificano criteri, gruppi, servizi, registro o file' {
        $ast = Get-ScriptAst -Path $script:DenyListScript
        $commands = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] }, $true) | ForEach-Object { $_.GetCommandName() })
        foreach ($forbidden in 'Set-AppLockerPolicy', 'Set-UdlLocalAppLockerPolicy', 'New-LocalGroup', 'Add-LocalGroupMember', 'Invoke-UdlScExe', 'Set-Content', 'Out-File', 'Set-ItemProperty', 'Write-UdlLockdownFile', 'Invoke-UdlMaintainerGroupStep') {
            $commands | Should -Not -Contain $forbidden
        }
    }

    It 'ConvertFrom-UdlAppLockerPathVariable: %SYSTEM32% dà System32 e SysWOW64, %WINDIR% la cartella di Windows' {
        $windows = [System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::Windows)
        ConvertFrom-UdlAppLockerPathVariable -Path '%SYSTEM32%\cmd.exe' | Should -Be @("$windows\System32\cmd.exe", "$windows\SysWOW64\cmd.exe")
        ConvertFrom-UdlAppLockerPathVariable -Path '%WINDIR%\regedit.exe' | Should -Be @("$windows\regedit.exe")
        ConvertFrom-UdlAppLockerPathVariable -Path 'D:\x.exe' | Should -Be @('D:\x.exe')
    }

    It 'Get-UdlDenyListSearchFolder: espande variabili e caratteri jolly, solo cartelle esistenti, senza doppioni' {
        $root = Join-Path $TestDrive 'Ricerca'
        $null = New-Item -ItemType Directory -Path (Join-Path $root 'Framework\v4.0.30319'), (Join-Path $root 'Framework64\v4.0.30319') -Force
        $settings = @{ DenyListSearchFolders = @("$root\Framework*\v*", "$root\Framework\v4.0.30319", "$root\NonEsiste") }
        $folders = @(Get-UdlDenyListSearchFolder -Settings $settings)
        $folders.Count | Should -Be 2
        $folders | Should -Contain (Join-Path $root 'Framework64\v4.0.30319')
    }
}
