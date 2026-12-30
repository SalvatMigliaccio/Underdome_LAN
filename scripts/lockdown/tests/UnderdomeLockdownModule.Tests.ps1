#Requires -Version 7.4
# Test Pester (>= 6.0) dei dati (UnderdomeLockdown.psd1) e delle funzioni pure del modulo (piano 072, criteri 5, 7, 8).
# REGOLA 6 di CLAUDE.md: nessuno script eseguito; solo lettura dei file, AST, funzioni pure su oggetti in memoria e file in TestDrive.

BeforeAll {
    . (Join-Path -Path $PSScriptRoot -ChildPath 'LockdownTestSupport.ps1')
    $script:settings = $script:LockdownSettings
}

Describe 'AG-13: voci di criteri e registro del par. 5.4 nel psd1 (criterio 8)' -Tag 'AG-13' {
    It 'contiene la voce <Scope> <Path>\<Name>' -ForEach @(
        @{ Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'DisableTaskMgr'; Value = 1 }
        @{ Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'DisableLockWorkstation'; Value = 1 }
        @{ Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'DisableChangePassword'; Value = 1 }
        @{ Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoLogoff'; Value = 1 }
        @{ Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoClose'; Value = 1 }
        @{ Scope = 'Machine'; Path = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'HideFastUserSwitching'; Value = 0 }
        @{ Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'DisableRegistryTools'; Value = 1 }
        @{ Scope = 'DefaultUser'; Path = 'Software\Policies\Microsoft\Windows\System'; Name = 'DisableCMD'; Value = 1 }
        @{ Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoControlPanel'; Value = 1 }
        @{ Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoRun'; Value = 1 }
        @{ Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoWinKeys'; Value = 1 }
        @{ Scope = 'DefaultUser'; Path = 'Control Panel\Accessibility\StickyKeys'; Name = 'Flags'; Value = '506' }
        @{ Scope = 'DefaultUser'; Path = 'Control Panel\Accessibility\ToggleKeys'; Name = 'Flags'; Value = '58' }
        @{ Scope = 'DefaultUser'; Path = 'Control Panel\Accessibility\Keyboard Response'; Name = 'Flags'; Value = '122' }
        @{ Scope = 'Machine'; Path = 'SOFTWARE\Policies\Microsoft\Windows\GameDVR'; Name = 'AllowGameDVR'; Value = 0 }
        @{ Scope = 'DefaultUser'; Path = 'Software\Microsoft\GameBar'; Name = 'UseNexusForGameBarEnabled'; Value = 0 }
        @{ Scope = 'DefaultUser'; Path = 'System\GameConfigStore'; Name = 'GameDVR_Enabled'; Value = 0 }
        @{ Scope = 'Machine'; Path = 'SOFTWARE\Policies\Microsoft\Dsh'; Name = 'AllowNewsAndInterests'; Value = 0 }
        @{ Scope = 'Machine'; Path = 'SOFTWARE\Policies\Microsoft\Windows\CloudContent'; Name = 'DisableWindowsConsumerFeatures'; Value = 1 }
        @{ Scope = 'Machine'; Path = 'SOFTWARE\Policies\Microsoft\Windows\OneDrive'; Name = 'DisableFileSyncNGSC'; Value = 1 }
        @{ Scope = 'DefaultUser'; Path = 'Software\Policies\Microsoft\Windows\WindowsCopilot'; Name = 'TurnOffWindowsCopilot'; Value = 1 }
        @{ Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Run'; Name = 'OneDriveSetup'; Value = $null }
        @{ Scope = 'Machine'; Path = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'EnableFirstLogonAnimation'; Value = 0 }
        @{ Scope = 'Machine'; Path = 'SOFTWARE\Policies\Microsoft\Windows\OOBE'; Name = 'DisablePrivacyExperience'; Value = 1 }
        # Piano 080, M-3
        @{ Scope = 'Machine'; Path = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'ShutdownWithoutLogon'; Value = 0 }
        @{ Scope = 'Machine'; Path = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'DontDisplayLastUserName'; Value = 1 }
        @{ Scope = 'Machine'; Path = 'SOFTWARE\Policies\Microsoft\Windows\System'; Name = 'EnumerateLocalUsers'; Value = 0 }
        @{ Scope = 'Machine'; Path = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoDriveTypeAutoRun'; Value = 255 }
        @{ Scope = 'Machine'; Path = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoAutorun'; Value = 1 }
    ) {
        $found = @($script:settings.RegistryEntries | Where-Object { $_.Scope -eq $Scope -and $_.Path -eq $Path -and $_.Name -eq $Name })
        $found.Count | Should -Be 1
        if ($null -eq $Value) {
            $found[0].Ensure | Should -Be 'Absent'
        }
        else {
            $found[0].Value | Should -Be $Value
            $found[0].Value.GetType() | Should -Be $Value.GetType() -Because 'i flag di accessibilità sono stringhe, gli altri DWord'
        }
    }

    It 'ogni voce ha Id unico, Scope valido, tipo valido, Req nel formato XX-NN' {
        $ids = @($script:settings.RegistryEntries | ForEach-Object { $_.Id })
        ($ids | Sort-Object -Unique).Count | Should -Be $ids.Count
        foreach ($entry in $script:settings.RegistryEntries) {
            $entry.Scope | Should -BeIn @('Machine', 'DefaultUser') -Because $entry.Id
            @($entry.Req).Count | Should -BeGreaterThan 0 -Because $entry.Id
            foreach ($req in $entry.Req) { $req | Should -Match '^[A-Z]{2}-\d{2}$' -Because $entry.Id }
            if (-not ($entry.ContainsKey('Ensure') -and $entry.Ensure -eq 'Absent')) {
                $entry.Type | Should -BeIn @('DWord', 'String') -Because $entry.Id
            }
        }
        foreach ($req in @($script:settings.Winlogon.Req) + @($script:settings.Shell.Req) + @($script:settings.ScancodeMap.Req)) {
            $req | Should -Match '^[A-Z]{2}-\d{2}$'
        }
    }

    It 'Scancode Map: binaria, annulla LWin (E05B) e RWin (E05C) con il terminatore' {
        $map = $script:settings.ScancodeMap
        $map.Type | Should -Be 'Binary'
        $map.Path | Should -Be 'SYSTEM\CurrentControlSet\Control\Keyboard Layout'
        $map.Name | Should -Be 'Scancode Map'
        (@($map.Value) | ForEach-Object { '{0:X2}' -f [int]$_ }) -join '' | Should -Be '00000000000000000300000000005BE000005CE000000000'
    }

    It '"Cambia utente" resta visibile (Q123 = A): HideFastUserSwitching = 0' {
        @($script:settings.RegistryEntries | Where-Object { $_.Name -eq 'HideFastUserSwitching' })[0].Value | Should -Be 0
    }

    It 'shell del cliente come criterio nell hive predefinito (AG-06, Q121 = A)' {
        $script:settings.Shell.Path | Should -Be 'Software\Microsoft\Windows\CurrentVersion\Policies\System'
        $script:settings.Shell.Name | Should -Be 'Shell'
        $script:settings.SessionHostRelativePath | Should -Be 'SessionHost\Underdome.SessionHost.exe'
        $entry = @(Get-UdlDefaultUserEntry -Settings $script:settings -SessionHostPath 'X\Underdome.SessionHost.exe')[0]
        $entry.Scope | Should -Be 'DefaultUser'
        $entry.Value | Should -Be 'X\Underdome.SessionHost.exe'
    }

    It 'descrizioni di utente e gruppo entro 48 caratteri (limite di Windows)' {
        $script:settings.ClientUserDescription.Length | Should -BeLessOrEqual 48
        $script:settings.ClientGroupDescription.Length | Should -BeLessOrEqual 48
    }

    It 'ogni testo usato dal modulo esiste nel psd1 (NF-10)' {
        $ast = Get-ScriptAst -Path $script:LockdownModulePath
        $keys = @($ast.FindAll({
                    param($n)
                    $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'Get-UdlMessage'
                }, $true) | ForEach-Object {
                $elements = $_.CommandElements
                for ($i = 0; $i -lt $elements.Count - 1; $i++) {
                    if ($elements[$i] -is [System.Management.Automation.Language.CommandParameterAst] -and $elements[$i].ParameterName -eq 'Key' -and
                        $elements[$i + 1] -is [System.Management.Automation.Language.StringConstantExpressionAst]) {
                        $elements[$i + 1].Value
                    }
                }
            })
        foreach ($file in @($script:SetScript, $script:TestScript, $script:RemoveScript)) {
            $keys += @([regex]::Matches((Get-Content -LiteralPath $file -Raw), "-Key '([A-Za-z]+)'") | ForEach-Object { $_.Groups[1].Value })
            $keys += @([regex]::Matches((Get-Content -LiteralPath $file -Raw), "-MessageKey '([A-Za-z]+)'") | ForEach-Object { $_.Groups[1].Value })
        }
        $keys += @('ExistingUserNoPassword', 'AutoLogonSkipped', 'BrowserFound', 'BrowserFoundAppLocker')
        $keys.Count | Should -BeGreaterThan 10
        foreach ($key in ($keys | Sort-Object -Unique)) {
            $script:settings.Messages.ContainsKey($key) | Should -BeTrue -Because "testo '$key'"
        }
    }
}

Describe 'SC-01: chiavi dei criteri in sola lettura per gli utenti (piano 072, par. 5.4)' -Tag 'SC-01' {
    It 'l SDDL atteso è protetto, proprietario Administrators, utenti solo lettura e supera il controllo' {
        $sddl = Get-UdlPolicyKeySddl -Settings $script:settings
        $sddl | Should -Match '^O:BAD:P'
        $sddl | Should -Match '\(A;CI;KR;;;BU\)'
        Test-UdlPolicyKeySddl -Sddl $sddl -Settings $script:settings | Should -BeTrue
    }

    It '<Case> → non conforme' -ForEach @(
        @{ Case = 'Users controllo completo, non protetta'; Sddl = 'O:BAG:SYD:(A;CI;KA;;;SY)(A;CI;KA;;;BA)(A;CI;KA;;;BU)' }
        @{ Case = 'protetta ma Users con SetValue'; Sddl = 'O:BAG:SYD:P(A;CI;KA;;;SY)(A;CI;KA;;;BA)(A;CI;0x20019;;;BU)(A;CI;0x2;;;BU)' }
        @{ Case = 'proprietario Users'; Sddl = 'O:BUG:SYD:P(A;CI;KA;;;SY)(A;CI;KA;;;BA)(A;CI;KR;;;BU)' }
        @{ Case = 'CREATOR OWNER controllo completo'; Sddl = 'O:BAG:SYD:P(A;CI;KA;;;SY)(A;CI;KA;;;BA)(A;CIIO;GA;;;CO)' }
        @{ Case = 'utente con WriteDac'; Sddl = 'O:BAG:SYD:P(A;CI;KA;;;SY)(A;CI;KA;;;BA)(A;CI;WD;;;S-1-5-21-1-2-3-1001)' }
    ) {
        Test-UdlPolicyKeySddl -Sddl $Sddl -Settings $script:settings | Should -BeFalse
    }
}

Describe 'SC-01: password casuale (Q120 = A, criterio 5)' -Tag 'SC-01' {
    It 'SecureString di sola lettura, 32 caratteri, con maiuscole, minuscole, cifre e simboli, diversa a ogni chiamata' {
        $first = New-UdlClientPassword -Length 32
        $second = New-UdlClientPassword -Length 32
        $first | Should -BeOfType [securestring]
        $first.IsReadOnly() | Should -BeTrue
        $first.Length | Should -Be 32
        # Solo nel test: testo in chiaro per controllare le classi di caratteri.
        $plain = [System.Net.NetworkCredential]::new('', $first).Password
        $plain | Should -MatchExactly '[A-Z]'
        $plain | Should -MatchExactly '[a-z]'
        $plain | Should -Match '[0-9]'
        $plain | Should -Match '[^A-Za-z0-9]'
        $plain | Should -Not -Be ([System.Net.NetworkCredential]::new('', $second).Password)
    }

    It 'il generatore usa RandomNumberGenerator, non Get-Random' {
        $text = Get-Content -LiteralPath $script:LockdownModulePath -Raw
        $text | Should -Match 'RandomNumberGenerator\]::GetInt32'
        $text | Should -Not -Match '(?i)Get-Random|System\.Random\]'
    }

    It 'la classe C# del segreto LSA non converte mai la password in stringa gestita e si compila solo su richiesta' {
        $ast = Get-ScriptAst -Path $script:LockdownModulePath
        $addType = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'Add-Type' }, $true))
        $addType.Count | Should -Be 1
        $function = $addType[0].Parent
        while ($null -ne $function -and $function -isnot [System.Management.Automation.Language.FunctionDefinitionAst]) { $function = $function.Parent }
        $function.Name | Should -Be 'Initialize-UdlLsaInterop'
        $text = Get-Content -LiteralPath $script:LockdownModulePath -Raw
        $text | Should -Match 'SecureStringToGlobalAllocUnicode'
        $text | Should -Match 'ZeroFreeGlobalAllocUnicode'
        $text | Should -Not -Match 'LsaRetrievePrivateData'
    }
}

Describe 'AG-11 / AG-13: nessuna API vietata, solo criteri, registro e servizi' -Tag 'AG-13' {
    It 'il modulo e gli script non usano hook, iniezione, memoria dei processi o driver' {
        foreach ($file in @(Get-ChildItem -LiteralPath $script:LockdownFolder -File | Where-Object { $_.Extension -in '.ps1', '.psm1' })) {
            Get-Content -LiteralPath $file.FullName -Raw |
                Should -Not -Match '(?i)SetWindowsHookEx|WriteProcessMemory|ReadProcessMemory|CreateRemoteThread|VirtualAllocEx|NtLoadDriver|New-Service|sc\.exe\s+create' -Because $file.Name
        }
    }

    It 'il modulo non esegue nulla quando viene importato (solo funzioni, variabili e Export-ModuleMember)' {
        $ast = Get-ScriptAst -Path $script:LockdownModulePath
        foreach ($statement in $ast.EndBlock.Statements) {
            $ok = $statement -is [System.Management.Automation.Language.FunctionDefinitionAst] -or
            $statement -is [System.Management.Automation.Language.AssignmentStatementAst] -or
            ($statement -is [System.Management.Automation.Language.PipelineAst] -and $statement.Extent.Text -match '^(Set-StrictMode|Export-ModuleMember)')
            $ok | Should -BeTrue -Because $statement.Extent.Text.Substring(0, [Math]::Min(80, $statement.Extent.Text.Length))
        }
    }

    It 'non disattiva Defender, firewall o aggiornamenti di Windows' {
        foreach ($file in @(Get-ChildItem -LiteralPath $script:LockdownFolder -File | Where-Object { $_.Extension -in '.ps1', '.psm1', '.psd1' })) {
            Get-Content -LiteralPath $file.FullName -Raw |
                Should -Not -Match '(?i)Set-MpPreference|DisableAntiSpyware|Windows Defender|Set-NetFirewallProfile|netsh\s+advfirewall|wuauserv|WindowsUpdate' -Because $file.Name
        }
    }
}

Describe 'D-15: funzioni di sola lettura del modulo' -Tag 'D-15' {
    It 'Get-UdlInstalledSessionMode: appsettings.Local.json sostituisce appsettings.json' {
        $folder = Join-Path $TestDrive 'agent-mode'
        $null = New-Item -ItemType Directory -Path $folder -Force
        Set-Content -LiteralPath (Join-Path $folder 'appsettings.json') -Value '{ "Agent": { "SessionMode": "Wts" } }' -Encoding utf8NoBOM
        Get-UdlInstalledSessionMode -AgentDirectory $folder -SettingsFiles $script:settings.AgentSettingsFiles | Should -Be 'Wts'
        Set-Content -LiteralPath (Join-Path $folder 'appsettings.Local.json') -Value '{ "Agent": { "ClientUserName": "Cliente" } }' -Encoding utf8NoBOM
        Get-UdlInstalledSessionMode -AgentDirectory $folder -SettingsFiles $script:settings.AgentSettingsFiles | Should -Be 'Wts'
        Set-Content -LiteralPath (Join-Path $folder 'appsettings.Local.json') -Value '{ "Agent": { "SessionMode": "CurrentUser" } }' -Encoding utf8NoBOM
        Get-UdlInstalledSessionMode -AgentDirectory $folder -SettingsFiles $script:settings.AgentSettingsFiles | Should -Be 'CurrentUser'
    }

    It 'Read-UdlBackup: file assente → backup vuoto; file non JSON → errore senza modificarlo' {
        $missing = Join-Path $TestDrive 'nessuno.json'
        $empty = Read-UdlBackup -Path $missing
        $empty.Registry.Count | Should -Be 0
        $missing | Should -Not -Exist

        $broken = Join-Path $TestDrive 'rotto.json'
        Set-Content -LiteralPath $broken -Value 'non json {' -Encoding utf8NoBOM
        { Read-UdlBackup -Path $broken } | Should -Throw -ExpectedMessage '*non leggibile*'
        Get-Content -LiteralPath $broken -Raw | Should -Match 'non json'
    }

    It 'backup: binario in Base64 e ritorno; MultiString come elenco' {
        $data = ConvertTo-UdlBackupData -Value ([byte[]](0, 0x5B, 0xE0)) -Kind 'Binary'
        $data | Should -Be 'AFvg'
        (ConvertFrom-UdlBackupData -Value $data -Kind 'Binary') -join ',' | Should -Be '0,91,224'
        (ConvertFrom-UdlBackupData -Value @('a', 'b') -Kind 'MultiString') -join ',' | Should -Be 'a,b'
    }

    It 'Test-UdlRegistryValueMatch: tipo diverso, stringhe senza maiuscole, binario, assente' {
        $dword = [pscustomobject]@{ Ensure = 'Present'; Type = 'DWord'; Value = 1 }
        Test-UdlRegistryValueMatch -Current ([pscustomobject]@{ Exists = $true; Kind = 'DWord'; Value = 1 }) -Entry $dword | Should -BeTrue
        Test-UdlRegistryValueMatch -Current ([pscustomobject]@{ Exists = $true; Kind = 'String'; Value = '1' }) -Entry $dword | Should -BeFalse
        $text = [pscustomobject]@{ Ensure = 'Present'; Type = 'String'; Value = 'Cliente' }
        Test-UdlRegistryValueMatch -Current ([pscustomobject]@{ Exists = $true; Kind = 'String'; Value = 'CLIENTE' }) -Entry $text | Should -BeTrue
        $absent = [pscustomobject]@{ Ensure = 'Absent'; Type = ''; Value = $null }
        Test-UdlRegistryValueMatch -Current ([pscustomobject]@{ Exists = $false; Kind = ''; Value = $null }) -Entry $absent | Should -BeTrue
        $binary = [pscustomobject]@{ Ensure = 'Present'; Type = 'Binary'; Value = [byte[]](1, 2) }
        Test-UdlRegistryValueMatch -Current ([pscustomobject]@{ Exists = $true; Kind = 'Binary'; Value = [byte[]](1, 3) }) -Entry $binary | Should -BeFalse
    }

    It 'ConvertTo-UdlProviderPath: Machine in HKLM, DefaultUser nell hive montato, mai HKCU' {
        ConvertTo-UdlProviderPath -Scope 'Machine' -Path 'SOFTWARE\X' -MountName 'UnderdomeDefault' | Should -Be 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\X'
        ConvertTo-UdlProviderPath -Scope 'DefaultUser' -Path 'Software\X' -MountName 'UnderdomeDefault' | Should -Be 'Registry::HKEY_USERS\UnderdomeDefault\Software\X'
        { ConvertTo-UdlProviderPath -Scope 'CurrentUser' -Path 'Software\X' -MountName 'UnderdomeDefault' } | Should -Throw
    }

    It 'Invoke-UdlRegExe accetta solo load e unload' {
        Mock -ModuleName UnderdomeLockdown reg.exe { throw 'Test: reg.exe reale vietato.' }
        { Invoke-UdlRegExe -Arguments @('add', 'HKLM\X') } | Should -Throw -ExpectedMessage '*solo load e unload*'
        Should -Invoke -ModuleName UnderdomeLockdown reg.exe -Times 0 -Exactly
    }
}

Describe 'AG-13 / SC-02 / SC-04: voci del piano 080 nel psd1 (criterio 1)' -Tag 'AG-13', 'SC-02', 'SC-04' {
    It '<Name>: Machine, DWord <Value>, Req <Req>' -ForEach @(
        @{ Name = 'ShutdownWithoutLogon'; Value = 0; Req = 'AG-13' }
        @{ Name = 'DontDisplayLastUserName'; Value = 1; Req = 'SC-02' }
        @{ Name = 'EnumerateLocalUsers'; Value = 0; Req = 'SC-02' }
        @{ Name = 'NoDriveTypeAutoRun'; Value = 255; Req = 'SC-04' }
        @{ Name = 'NoAutorun'; Value = 1; Req = 'SC-04' }
    ) {
        $entry = @($script:settings.RegistryEntries | Where-Object { $_.Name -eq $Name })
        $entry.Count | Should -Be 1
        $entry[0].Scope | Should -Be 'Machine'
        $entry[0].Type | Should -Be 'DWord'
        $entry[0].Value | Should -Be $Value
        @($entry[0].Req) | Should -Be @($Req)
    }
}

Describe 'SC-02: soglia di blocco degli account, dati e funzioni pure (piano 080, criterio 2)' -Tag 'SC-02' {
    It 'psd1: 10 tentativi, 10 minuti, 10 minuti, Req SC-02, valori convalidati' {
        $script:settings.AccountLockout.LockoutBadCount | Should -Be 10
        $script:settings.AccountLockout.LockoutDuration | Should -Be 10
        $script:settings.AccountLockout.ResetLockoutCount | Should -Be 10
        @($script:settings.AccountLockoutReq) | Should -Be @('SC-02')
        $values = Get-UdlAccountLockoutSetting -Settings $script:settings
        @($values.Keys) | Should -Be @('LockoutBadCount', 'ResetLockoutCount', 'LockoutDuration')
    }

    It '<Case> → errore' -ForEach @(
        @{ Case = 'ResetLockoutCount > LockoutDuration'; Value = @{ LockoutBadCount = 10; LockoutDuration = 10; ResetLockoutCount = 11 }; Message = '*maggiore di LockoutDuration*' }
        @{ Case = 'chiave mancante'; Value = @{ LockoutBadCount = 10; LockoutDuration = 10 }; Message = '*ResetLockoutCount mancante*' }
        @{ Case = 'valore non intero'; Value = @{ LockoutBadCount = '10'; LockoutDuration = 10; ResetLockoutCount = 10 }; Message = '*LockoutBadCount mancante o non intero*' }
        @{ Case = 'soglia fuori intervallo'; Value = @{ LockoutBadCount = 1000; LockoutDuration = 10; ResetLockoutCount = 10 }; Message = '*fuori dall''intervallo*' }
        @{ Case = 'azzeramento 0'; Value = @{ LockoutBadCount = 10; LockoutDuration = 10; ResetLockoutCount = 0 }; Message = '*fuori dall''intervallo*' }
    ) {
        $settings = $script:settings.Clone()
        $settings['AccountLockout'] = $Value
        { Get-UdlAccountLockoutSetting -Settings $settings } | Should -Throw -ExpectedMessage $Message
    }

    It 'LockoutDuration = 0 (fino allo sblocco) ammette qualunque azzeramento' {
        $settings = $script:settings.Clone()
        $settings['AccountLockout'] = @{ LockoutBadCount = 10; LockoutDuration = 0; ResetLockoutCount = 30 }
        { Get-UdlAccountLockoutSetting -Settings $settings } | Should -Not -Throw
    }

    It 'ConvertFrom-UdlSeceditInf: solo la sezione [System Access], chiavi assenti = $null' {
        $lines = @('[Unicode]', 'Unicode=yes', '[System Access]', 'MinimumPasswordAge = 0', 'LockoutBadCount = 0', '[Event Audit]', 'ResetLockoutCount = 99', '[Version]', 'signature="$CHICAGO$"')
        $values = ConvertFrom-UdlSeceditInf -Lines $lines -Section 'System Access'
        $values['LockoutBadCount'] | Should -Be 0
        $values['ResetLockoutCount'] | Should -BeNullOrEmpty
        $values['LockoutDuration'] | Should -BeNullOrEmpty
        @($values.Keys) | Should -Be @('LockoutBadCount', 'ResetLockoutCount', 'LockoutDuration')
    }

    It 'ConvertTo-UdlSeceditInf: [Unicode], [System Access] con le sole chiavi non nulle, [Version]' {
        $inf = ConvertTo-UdlSeceditInf -Values ([ordered]@{ LockoutBadCount = 0; ResetLockoutCount = $null; LockoutDuration = $null }) -Section 'System Access'
        $inf | Should -Match '^\[Unicode\]\r\nUnicode=yes\r\n\[System Access\]\r\nLockoutBadCount = 0\r\n\[Version\]\r\nsignature="\$CHICAGO\$"\r\nRevision=1$'
    }

    It 'Test-UdlAccountLockoutMatch: uguali, diversi, chiave assente, soglia attesa 0 confronta solo la soglia' {
        $desired = [ordered]@{ LockoutBadCount = 10; ResetLockoutCount = 10; LockoutDuration = 10 }
        Test-UdlAccountLockoutMatch -Current ([ordered]@{ LockoutBadCount = 10; ResetLockoutCount = 10; LockoutDuration = 10 }) -Desired $desired | Should -BeTrue
        Test-UdlAccountLockoutMatch -Current ([ordered]@{ LockoutBadCount = 10; ResetLockoutCount = 30; LockoutDuration = 10 }) -Desired $desired | Should -BeFalse
        Test-UdlAccountLockoutMatch -Current ([ordered]@{ LockoutBadCount = 10; ResetLockoutCount = $null; LockoutDuration = 10 }) -Desired $desired | Should -BeFalse
        Test-UdlAccountLockoutMatch -Current ([ordered]@{ LockoutBadCount = 0; ResetLockoutCount = $null; LockoutDuration = $null }) -Desired ([ordered]@{ LockoutBadCount = 0; ResetLockoutCount = 30; LockoutDuration = 30 }) | Should -BeTrue
    }

    It 'Invoke-UdlSeceditExe rifiuta <Case> senza eseguire secedit' -ForEach @(
        @{ Case = 'un''area diversa'; Arguments = @('/export', '/cfg', 'C:\x\export.inf', '/areas', 'USER_RIGHTS') }
        @{ Case = 'tutte le aree'; Arguments = @('/export', '/cfg', 'C:\x\export.inf') }
        @{ Case = '/import'; Arguments = @('/import', '/db', 'C:\x\a.sdb', '/cfg', 'C:\x\a.inf', '/areas', 'SECURITYPOLICY', '/quiet') }
        @{ Case = 'un percorso relativo'; Arguments = @('/export', '/cfg', 'export.inf', '/areas', 'SECURITYPOLICY') }
        @{ Case = '/configure senza /quiet'; Arguments = @('/configure', '/db', 'C:\x\a.sdb', '/cfg', 'C:\x\a.inf', '/areas', 'SECURITYPOLICY') }
        @{ Case = '/configure con /overwrite'; Arguments = @('/configure', '/db', 'C:\x\a.sdb', '/cfg', 'C:\x\a.inf', '/areas', 'SECURITYPOLICY', '/overwrite') }
    ) {
        Mock -ModuleName UnderdomeLockdown secedit.exe { throw 'Test: secedit.exe reale vietato.' }
        { Invoke-UdlSeceditExe -Arguments $Arguments } | Should -Throw -ExpectedMessage '*comando non ammesso*'
        Should -Invoke -ModuleName UnderdomeLockdown secedit.exe -Times 0 -Exactly
    }

    It 'Invoke-UdlSeceditExe: forme ammesse passate a secedit (simulato); codice di uscita diverso da 0 → errore' {
        Mock -ModuleName UnderdomeLockdown secedit.exe { $global:LASTEXITCODE = 0 }
        Invoke-UdlSeceditExe -Arguments @('/export', '/cfg', 'C:\x\export.inf', '/areas', 'SECURITYPOLICY')
        Invoke-UdlSeceditExe -Arguments @('/configure', '/db', 'C:\x\a.sdb', '/cfg', 'C:\x\a.inf', '/areas', 'SECURITYPOLICY', '/quiet')
        Should -Invoke -ModuleName UnderdomeLockdown secedit.exe -Times 2 -Exactly

        Mock -ModuleName UnderdomeLockdown secedit.exe { $global:LASTEXITCODE = 3; 'errore simulato' }
        { Invoke-UdlSeceditExe -Arguments @('/export', '/cfg', 'C:\x\export.inf', '/areas', 'SECURITYPOLICY') } | Should -Throw -ExpectedMessage '*fallito con codice 3*'
        $global:LASTEXITCODE = 0
    }

    It 'Remove-UdlSeceditWorkFolder cancella solo una cartella secedit-* della cartella del backup' {
        $programData = Join-Path $TestDrive 'pd-secedit'
        Mock -ModuleName UnderdomeLockdown Get-UdlProgramDataFolder { $programData }
        $lockdown = Join-Path $programData 'Underdome\Lockdown'
        $other = Join-Path $lockdown 'altro'
        $null = New-Item -ItemType Directory -Path $other -Force
        { Remove-UdlSeceditWorkFolder -Settings $script:settings -Path $other } | Should -Throw -ExpectedMessage '*inattesa*'
        $other | Should -Exist
        $work = Join-Path $lockdown 'secedit-0123'
        $null = New-Item -ItemType Directory -Path $work -Force
        Set-Content -LiteralPath (Join-Path $work 'configure.sdb') -Value 'x' -Encoding utf8NoBOM
        Remove-UdlSeceditWorkFolder -Settings $script:settings -Path $work
        $work | Should -Not -Exist
    }
}
