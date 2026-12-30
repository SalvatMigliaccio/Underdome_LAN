#Requires -Version 7.4
# Test Pester (>= 6.0) del criterio AppLocker generato e dei dati di UnderdomeAppLocker.psd1 (piano 073, criteri 2 e 3).
# REGOLA 6 di CLAUDE.md: solo funzioni pure del modulo e file XML in TestDrive. Nessun criterio viene applicato;
# Test-AppLockerPolicy (se presente) valuta un file senza applicarlo.

BeforeAll {
    . (Join-Path -Path $PSScriptRoot -ChildPath 'AppLockerTestSupport.ps1')

    $script:settings = Get-TestAppLockerSetting
    $script:installRoot = 'C:\Program Files\Underdome'
    $script:auditXml = New-UnderdomeAppLockerPolicyXml -Settings $script:settings -ClientGroupSid $script:ClientGroupSid -MaintainerGroupSid $script:MaintainerGroupSid -Mode Audit -InstallRoot $script:installRoot
    $script:enforceXml = New-UnderdomeAppLockerPolicyXml -Settings $script:settings -ClientGroupSid $script:ClientGroupSid -MaintainerGroupSid $script:MaintainerGroupSid -Mode Enforce -InstallRoot $script:installRoot
    # Il token del cliente contiene anche Everyone, Users, Authenticated Users e Interactive: si valutano tutti insieme.
    $script:clientSids = @($script:ClientGroupSid) + @($script:settings.ForbiddenRuleSids)

    function Get-ClientRule {
        param([string]$Xml)
        @(([xml]$Xml).SelectNodes("/AppLockerPolicy/RuleCollection/*[@UserOrGroupSid='$($script:ClientGroupSid)']"))
    }
}

Describe 'SC-03 / SC-02: struttura del criterio generato (criterio 2)' -Tag 'SC-03' {
    It 'XML valido con le cinque raccolte in modalità <Mode> (<Expected>)' -ForEach @(
        @{ Mode = 'Audit'; Expected = 'AuditOnly' }
        @{ Mode = 'Enforce'; Expected = 'Enabled' }
    ) {
        $xml = if ($Mode -eq 'Audit') { $script:auditXml } else { $script:enforceXml }
        $document = [xml]$xml
        $collections = @($document.AppLockerPolicy.RuleCollection)
        @($collections | ForEach-Object { $_.Type } | Sort-Object) -join ',' | Should -Be 'Appx,Dll,Exe,Msi,Script'
        foreach ($collection in $collections) {
            $collection.EnforcementMode | Should -Be $Expected -Because $collection.Type
        }
        Get-UdlAppLockerPolicyProblem -Xml $xml -Mode $Mode -ClientGroupSid $script:ClientGroupSid -MaintainerGroupSid $script:MaintainerGroupSid -Settings $script:settings | Should -BeNullOrEmpty
    }

    It 'regola * per Administrators (S-1-5-32-544) in ogni raccolta' {
        $document = [xml]$script:enforceXml
        foreach ($type in 'Exe', 'Dll', 'Script', 'Msi') {
            $document.SelectSingleNode("/AppLockerPolicy/RuleCollection[@Type='$type']/FilePathRule[@UserOrGroupSid='S-1-5-32-544' and @Action='Allow']/Conditions/FilePathCondition[@Path='*']") |
                Should -Not -BeNullOrEmpty -Because $type
        }
        $document.SelectSingleNode("/AppLockerPolicy/RuleCollection[@Type='Appx']/FilePublisherRule[@UserOrGroupSid='S-1-5-32-544']/Conditions/FilePublisherCondition[@PublisherName='*']") |
            Should -Not -BeNullOrEmpty
    }

    It 'nessuna regola per Everyone, Users, Authenticated Users, Interactive; solo Administrators, manutentori e clienti' {
        $sids = @(([xml]$script:enforceXml).SelectNodes('/AppLockerPolicy/RuleCollection/*') | ForEach-Object { $_.GetAttribute('UserOrGroupSid') } | Sort-Object -Unique)
        foreach ($forbidden in 'S-1-1-0', 'S-1-5-32-545', 'S-1-5-11', 'S-1-5-4') {
            $sids | Should -Not -Contain $forbidden
        }
        $sids | Should -Be @('S-1-5-21-1000-2000-3000-1010', 'S-1-5-21-1000-2000-3000-1020', 'S-1-5-32-544')
    }

    It 'nessuna regola del cliente con *, %OSDRIVE%\*, profilo, %TEMP% o ProgramData; nessuna per Script e Msi; nessun editore * in Appx' {
        $rules = Get-ClientRule -Xml $script:enforceXml
        $rules.Count | Should -BeGreaterThan 10
        foreach ($rule in $rules) {
            $type = $rule.ParentNode.GetAttribute('Type')
            $type | Should -BeIn @('Exe', 'Dll', 'Appx') -Because $rule.GetAttribute('Name')
            $path = $rule.SelectSingleNode('Conditions/FilePathCondition')
            if ($null -ne $path) {
                $value = $path.GetAttribute('Path')
                $value | Should -Not -Be '*'
                $value | Should -Not -Be '%OSDRIVE%\*'
                $value | Should -Not -Match '(?i)%USERPROFILE%|%LOCALAPPDATA%|%APPDATA%|%TEMP%|%TMP%|%PROGRAMDATA%|\\Users\\|\\ProgramData\\'
            }
            $publisher = $rule.SelectSingleNode('Conditions/FilePublisherCondition')
            if ($null -ne $publisher) {
                $publisher.GetAttribute('PublisherName') | Should -Not -Be '*'
            }
        }
    }

    It 'regola di Windows del cliente: eccezioni per cartelle scrivibili (Exe e Dll) e strumenti vietati (solo Exe)' {
        $document = [xml]$script:enforceXml
        $exe = $document.SelectSingleNode("/AppLockerPolicy/RuleCollection[@Type='Exe']/FilePathRule[@UserOrGroupSid='$($script:ClientGroupSid)'][Conditions/FilePathCondition[@Path='%WINDIR%\*']]")
        $dll = $document.SelectSingleNode("/AppLockerPolicy/RuleCollection[@Type='Dll']/FilePathRule[@UserOrGroupSid='$($script:ClientGroupSid)'][Conditions/FilePathCondition[@Path='%WINDIR%\*']]")
        $exeExceptions = @($exe.SelectNodes('Exceptions/FilePathCondition') | ForEach-Object { $_.GetAttribute('Path') })
        $dllExceptions = @($dll.SelectNodes('Exceptions/FilePathCondition') | ForEach-Object { $_.GetAttribute('Path') })
        foreach ($folder in $script:settings.WritableWindowsFolders) {
            $exeExceptions | Should -Contain $folder
            $dllExceptions | Should -Contain $folder
        }
        foreach ($expected in '%SYSTEM32%\cmd.exe', '%WINDIR%\regedit.exe', '%SYSTEM32%\WindowsPowerShell\v1.0\powershell.exe', '%SYSTEM32%\mshta.exe', '%SYSTEM32%\taskmgr.exe', '%WINDIR%\explorer.exe') {
            $exeExceptions | Should -Contain $expected
        }
        $dllExceptions | Should -Not -Contain '%SYSTEM32%\cmd.exe'
    }

    It 'Discord per editore in Exe e Dll (Q127 = A); Id deterministici (stesso input, stesso XML)' {
        foreach ($type in 'Exe', 'Dll') {
            ([xml]$script:enforceXml).SelectSingleNode("/AppLockerPolicy/RuleCollection[@Type='$type']/FilePublisherRule[@UserOrGroupSid='$($script:ClientGroupSid)']/Conditions/FilePublisherCondition[starts-with(@PublisherName, 'O=DISCORD INC.')]") |
                Should -Not -BeNullOrEmpty -Because $type
        }
        $again = New-UnderdomeAppLockerPolicyXml -Settings $script:settings -ClientGroupSid $script:ClientGroupSid -MaintainerGroupSid $script:MaintainerGroupSid -Mode Enforce -InstallRoot $script:installRoot
        $again | Should -BeExactly $script:enforceXml
        $ids = @(([xml]$script:enforceXml).SelectNodes('/AppLockerPolicy/RuleCollection/*') | ForEach-Object { $_.GetAttribute('Id') })
        ($ids | Sort-Object -Unique).Count | Should -Be $ids.Count
    }

    It 'il psd1 vero (senza modifiche) produce un criterio conforme' {
        $xml = New-UnderdomeAppLockerPolicyXml -Settings $script:AppLockerSettings -ClientGroupSid $script:ClientGroupSid -MaintainerGroupSid $script:MaintainerGroupSid -Mode Audit -InstallRoot $script:installRoot
        Get-UdlAppLockerPolicyProblem -Xml $xml -Mode Audit -ClientGroupSid $script:ClientGroupSid -MaintainerGroupSid $script:MaintainerGroupSid -Settings $script:AppLockerSettings | Should -BeNullOrEmpty
    }

    It 'SID del gruppo dei clienti riservato o non valido → errore (<Sid>)' -ForEach @(
        @{ Sid = 'S-1-1-0' }
        @{ Sid = 'S-1-5-32-545' }
        @{ Sid = 'S-1-5-32-544' }
        @{ Sid = 'Cliente' }
    ) {
        { New-UnderdomeAppLockerPolicyXml -Settings $script:settings -ClientGroupSid $Sid -MaintainerGroupSid $script:MaintainerGroupSid -Mode Audit -InstallRoot $script:installRoot } |
            Should -Throw -ExpectedMessage '*SID del gruppo dei clienti*'
    }

    It 'la convalida rileva un criterio non conforme: <Case>' -ForEach @(
        @{ Case = 'regola per Everyone'; Edit = { param($d) $r = $d.SelectSingleNode("//RuleCollection[@Type='Exe']/FilePathRule[@UserOrGroupSid='S-1-5-21-1000-2000-3000-1010']"); $r.SetAttribute('UserOrGroupSid', 'S-1-1-0') }; Expected = '*SID vietato*' }
        @{ Case = 'modalità sbagliata'; Edit = { param($d) $d.SelectSingleNode("//RuleCollection[@Type='Dll']").SetAttribute('EnforcementMode', 'AuditOnly') }; Expected = '*modalità*' }
        @{ Case = 'eccezione mancante'; Edit = { param($d) $e = $d.SelectSingleNode("//RuleCollection[@Type='Exe']/FilePathRule/Exceptions/FilePathCondition[@Path='%SYSTEM32%\cmd.exe']"); $null = $e.ParentNode.RemoveChild($e) }; Expected = '*cmd.exe*' }
        @{ Case = 'percorso del profilo'; Edit = { param($d) $d.SelectSingleNode("//RuleCollection[@Type='Exe']/FilePathRule[contains(@Name, 'Libreria')]/Conditions/FilePathCondition").SetAttribute('Path', 'C:\Users\Cliente\*') }; Expected = '*Users*' }
        @{ Case = 'raccolta Script con regola del cliente'; Edit = { param($d) $r = $d.SelectSingleNode("//RuleCollection[@Type='Exe']/FilePathRule[contains(@Name, 'Libreria')]").CloneNode($true); $null = $d.SelectSingleNode("//RuleCollection[@Type='Script']").AppendChild($r) }; Expected = '*Script*' }
        @{ Case = 'manca la regola degli amministratori'; Edit = { param($d) $r = $d.SelectSingleNode("//RuleCollection[@Type='Msi']/FilePathRule"); $null = $r.ParentNode.RemoveChild($r) }; Expected = '*Administrators*' }
    ) {
        $document = [xml]$script:enforceXml
        & $Edit $document
        $problems = @(Get-UdlAppLockerPolicyProblem -Xml $document.OuterXml -Mode Enforce -ClientGroupSid $script:ClientGroupSid -MaintainerGroupSid $script:MaintainerGroupSid -Settings $script:settings)
        $problems.Count | Should -BeGreaterThan 0
        ($problems -join "`n") | Should -BeLike $Expected
    }
}

Describe 'SC-04 / SC-05 / SC-12: cosa può eseguire il cliente (criterio 3, valutazione semplificata)' -Tag 'SC-04', 'SC-05', 'SC-12' {
    It '<Expected>: <Collection> <Path>' -ForEach @(
        @{ Collection = 'Exe'; Path = 'C:\Program Files\Underdome\Shell\Underdome.Shell.exe'; Expected = 'Allowed' }
        @{ Collection = 'Exe'; Path = 'C:\Program Files\Underdome\SessionHost\Underdome.SessionHost.exe'; Expected = 'Allowed' }
        @{ Collection = 'Dll'; Path = 'C:\Program Files\Underdome\Shell\Underdome.Shell.dll'; Expected = 'Allowed' }
        @{ Collection = 'Dll'; Path = 'C:\Program Files\dotnet\host\fxr\10.0.0\hostfxr.dll'; Expected = 'Allowed' }
        @{ Collection = 'Exe'; Path = 'C:\Program Files\dotnet\dotnet.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Program Files (x86)\Microsoft\EdgeWebView\Application\130.0.1\msedgewebview2.exe'; Expected = 'Allowed' }
        @{ Collection = 'Dll'; Path = 'C:\Program Files (x86)\Microsoft\EdgeWebView\Application\130.0.1\EBWebView\x64\EmbeddedBrowserWebView.dll'; Expected = 'Allowed' }
        @{ Collection = 'Exe'; Path = 'C:\Program Files (x86)\Steam\steam.exe'; Expected = 'Allowed' }
        @{ Collection = 'Exe'; Path = 'C:\Program Files (x86)\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe'; Expected = 'Allowed' }
        @{ Collection = 'Exe'; Path = 'C:\Riot Games\Riot Client\RiotClientServices.exe'; Expected = 'Allowed' }
        @{ Collection = 'Exe'; Path = 'C:\Program Files (x86)\EasyAntiCheat_EOS\EasyAntiCheat_EOS.exe'; Expected = 'Allowed' }
        @{ Collection = 'Exe'; Path = 'C:\Program Files (x86)\Common Files\BattlEye\BEService.exe'; Expected = 'Allowed' }
        @{ Collection = 'Exe'; Path = 'D:\Games\x\gioco.exe'; Expected = 'Allowed' }
        @{ Collection = 'Dll'; Path = 'D:\Games\x\motore.dll'; Expected = 'Allowed' }
        @{ Collection = 'Dll'; Path = 'C:\Windows\System32\kernel32.dll'; Expected = 'Allowed' }
        @{ Collection = 'Exe'; Path = 'C:\Windows\System32\conhost.exe'; Expected = 'Allowed' }
        @{ Collection = 'Exe'; Path = 'C:\Users\c\AppData\Local\x.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Users\c\Downloads\gioco.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Dll'; Path = 'C:\Users\c\AppData\Local\Temp\x.dll'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Dll'; Path = 'C:\Users\c\AppData\Local\finto\inproc.dll'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\ProgramData\x\y.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Dll'; Path = 'C:\ProgramData\x\y.dll'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Windows\System32\cmd.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Windows\SysWOW64\cmd.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Windows\regedit.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Windows\System32\reg.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Windows\System32\mshta.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Windows\System32\Taskmgr.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Windows\explorer.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Windows\Temp\x.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Dll'; Path = 'C:\Windows\Temp\x.dll'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Windows\System32\spool\drivers\color\x.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Windows\SysWOW64\Tasks\x.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Program Files\Internet Explorer\iexplore.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Program Files\PowerShell\7\pwsh.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Exe'; Path = 'C:\Program Files\Notepad++\notepad++.exe'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Script'; Path = 'C:\Users\c\Desktop\x.ps1'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Script'; Path = 'D:\Games\x\avvio.bat'; Expected = 'DeniedByDefault' }
        @{ Collection = 'Msi'; Path = 'D:\Games\x\setup.msi'; Expected = 'DeniedByDefault' }
    ) {
        Get-TestAppLockerDecision -Xml $script:enforceXml -Sids $script:clientSids -Collection $Collection -FilePath $Path | Should -Be $Expected
    }

    It 'Discord nel profilo: consentito solo se firmato da Discord (Exe e Dll)' {
        $exe = 'C:\Users\c\AppData\Local\Discord\app-1.0.9000\Discord.exe'
        $publisher = $script:settings.AllowedPublishers[0].PublisherName
        Get-TestAppLockerDecision -Xml $script:enforceXml -Sids $script:clientSids -Collection Exe -FilePath $exe -Publisher $publisher | Should -Be 'Allowed'
        Get-TestAppLockerDecision -Xml $script:enforceXml -Sids $script:clientSids -Collection Dll -FilePath 'C:\Users\c\AppData\Local\Discord\app-1.0.9000\ffmpeg.dll' -Publisher $publisher | Should -Be 'Allowed'
        Get-TestAppLockerDecision -Xml $script:enforceXml -Sids $script:clientSids -Collection Exe -FilePath $exe | Should -Be 'DeniedByDefault'
        Get-TestAppLockerDecision -Xml $script:enforceXml -Sids $script:clientSids -Collection Exe -FilePath $exe -Publisher 'O=ALTRO, C=US' | Should -Be 'DeniedByDefault'
    }

    It 'Administrators: consentito tutto, anche cmd.exe e il profilo (controllo della valutazione)' {
        Get-TestAppLockerDecision -Xml $script:enforceXml -Sids @('S-1-5-32-544') -Collection Exe -FilePath 'C:\Windows\System32\cmd.exe' | Should -Be 'Allowed'
        Get-TestAppLockerDecision -Xml $script:enforceXml -Sids @('S-1-5-32-544') -Collection Script -FilePath 'C:\Users\a\x.ps1' | Should -Be 'Allowed'
    }

    It 'solo Everyone/Users (senza il gruppo dei clienti): niente è consentito' {
        Get-TestAppLockerDecision -Xml $script:enforceXml -Sids @($script:settings.ForbiddenRuleSids) -Collection Exe -FilePath 'C:\Windows\System32\conhost.exe' | Should -Be 'DeniedByDefault'
    }
}

Describe 'SC-04 / SC-05 / SC-12: valutazione con Test-AppLockerPolicy (criterio 3)' -Tag 'SC-04', 'SC-05', 'SC-12' {
    BeforeAll {
        $script:hasAppLocker = $null -ne (Get-Command -Name 'Test-AppLockerPolicy' -ErrorAction SilentlyContinue)
    }

    # Su Windows Home (come il PC di sviluppo) il modulo AppLocker non esiste: il test si salta (piano 073, par. 7.1).
    # Si usano solo file presenti su ogni Windows; il criterio è un file in TestDrive, mai applicato.
    It '<Expected>: <Path>' -Skip:($null -eq (Get-Command -Name 'Test-AppLockerPolicy' -ErrorAction SilentlyContinue)) -ForEach @(
        @{ Path = 'C:\Windows\System32\cmd.exe'; Expected = 'Denied*' }
        @{ Path = 'C:\Windows\SysWOW64\cmd.exe'; Expected = 'Denied*' }
        @{ Path = 'C:\Windows\regedit.exe'; Expected = 'Denied*' }
        @{ Path = 'C:\Windows\System32\conhost.exe'; Expected = 'Allowed' }
        @{ Path = 'C:\Windows\System32\kernel32.dll'; Expected = 'Allowed' }
        # Piano 079 (I-4): strumenti nuovi vietati per editore e per percorso.
        @{ Path = 'C:\Windows\System32\curl.exe'; Expected = 'Denied*' }
        @{ Path = 'C:\Windows\System32\esentutl.exe'; Expected = 'Denied*' }
    ) {
        $file = Join-Path $TestDrive 'policy-enforce.xml'
        Set-Content -LiteralPath $file -Value $script:enforceXml -Encoding utf8NoBOM
        $result = Test-AppLockerPolicy -XmlPolicy $file -Path $Path -User $script:ClientGroupSid
        [string]$result.PolicyDecision | Should -BeLike $Expected
    }
}

Describe 'SC-03: dati di UnderdomeAppLocker.psd1 e controlli sui percorsi' -Tag 'SC-03' {
    It 'Get-UdlAppLockerPathProblem rifiuta <Path>' -ForEach @(
        @{ Path = '*' }
        @{ Path = '%OSDRIVE%\*' }
        @{ Path = '%PROGRAMFILES%\*' }
        @{ Path = 'C:\Program Files (x86)\*' }
        @{ Path = 'D:\*' }
        @{ Path = '%USERPROFILE%\Games\*' }
        @{ Path = '%LOCALAPPDATA%\Discord\*' }
        @{ Path = '%TEMP%\*' }
        @{ Path = '%PROGRAMDATA%\Battle.net\*' }
        @{ Path = 'C:\ProgramData\Battle.net\*' }
        @{ Path = 'C:\Users\Cliente\Games\*' }
        @{ Path = '%PROGRAMFILES(X86)%\Steam\*' }
        @{ Path = '%WINDIR%\Temp\*' }
        @{ Path = 'C:\Windows\Tasks\*' }
        @{ Path = 'Games\*' }
        @{ Path = 'D:\Games' }
        @{ Path = 'D:\*\Games\*' }
        @{ Path = 'D:\Games\..\..\*' }
        @{ Path = '%REMOVABLE%\*' }
    ) {
        Get-UdlAppLockerPathProblem -Path $Path -Settings $script:settings | Should -Not -BeNullOrEmpty
    }

    It 'Get-UdlAppLockerPathProblem accetta <Path>' -ForEach @(
        @{ Path = 'D:\Games\*' }
        @{ Path = '%PROGRAMFILES%\Steam\*' }
        @{ Path = '%OSDRIVE%\Riot Games\*' }
        @{ Path = 'C:\Program Files\Underdome\Shell\*' }
    ) {
        Get-UdlAppLockerPathProblem -Path $Path -Settings $script:settings | Should -BeNullOrEmpty
    }

    It 'libreria nel profilo nel psd1 → errore prima di generare il criterio' {
        $bad = Get-TestAppLockerSetting
        $bad.LibraryFolders = @('C:\Users\Cliente\Giochi\*')
        { New-UnderdomeAppLockerPolicyXml -Settings $bad -ClientGroupSid $script:ClientGroupSid -MaintainerGroupSid $script:MaintainerGroupSid -Mode Audit -InstallRoot $script:installRoot } |
            Should -Throw -ExpectedMessage '*Percorso non ammesso*Libreria*'
    }

    It 'editore * o pacchetto vietato nel psd1 → errore (<Case>)' -ForEach @(
        @{ Case = 'editore *'; Setup = { param($s) $s.AllowedPublishers = @(@{ Name = 'Tutti'; PublisherName = '*'; ProductName = '*'; BinaryName = '*'; Collections = @('Exe'); Req = @('SC-03') }) }; Expected = '*Editore non ammesso*' }
        @{ Case = 'pacchetto Impostazioni'; Setup = { param($s) $s.AllowedPackages = @(@{ Name = 'Impostazioni'; PublisherName = 'CN=Microsoft Windows, O=Microsoft Corporation, L=Redmond, S=Washington, C=US'; ProductName = 'windows.immersivecontrolpanel'; BinaryName = '*'; Req = @('SC-03') }) }; Expected = '*Pacchetto non ammesso*' }
        @{ Case = 'pacchetto con editore *'; Setup = { param($s) $s.AllowedPackages = @(@{ Name = 'Tutti'; PublisherName = '*'; ProductName = 'x'; BinaryName = '*'; Req = @('SC-03') }) }; Expected = '*Editore non ammesso*' }
    ) {
        $bad = Get-TestAppLockerSetting
        & $Setup $bad
        { New-UnderdomeAppLockerPolicyXml -Settings $bad -ClientGroupSid $script:ClientGroupSid -MaintainerGroupSid $script:MaintainerGroupSid -Mode Audit -InstallRoot $script:installRoot } | Should -Throw -ExpectedMessage $Expected
    }

    It 'pacchetto consentito con editore preciso → regola Appx del cliente' {
        $good = Get-TestAppLockerSetting
        $good.AllowedPackages = @(@{ Name = 'Esempio'; PublisherName = 'CN=Esempio, O=Esempio, C=IT'; ProductName = 'Esempio.App'; BinaryName = '*'; Req = @('SC-03') })
        $xml = New-UnderdomeAppLockerPolicyXml -Settings $good -ClientGroupSid $script:ClientGroupSid -MaintainerGroupSid $script:MaintainerGroupSid -Mode Audit -InstallRoot $script:installRoot
        ([xml]$xml).SelectSingleNode("/AppLockerPolicy/RuleCollection[@Type='Appx']/FilePublisherRule[@UserOrGroupSid='$($script:ClientGroupSid)']/Conditions/FilePublisherCondition[@ProductName='Esempio.App']") | Should -Not -BeNullOrEmpty
        Get-UdlAppLockerPolicyProblem -Xml $xml -Mode Audit -ClientGroupSid $script:ClientGroupSid -MaintainerGroupSid $script:MaintainerGroupSid -Settings $good | Should -BeNullOrEmpty
    }

    It 'ogni voce con Req nel formato XX-NN e raccolte valide; strumenti del piano presenti; editori mai *' {
        foreach ($entry in @($script:AppLockerSettings.AllowedFolders) + @($script:AppLockerSettings.AllowedPublishers)) {
            @($entry.Req).Count | Should -BeGreaterThan 0 -Because $entry.Name
            foreach ($req in $entry.Req) { $req | Should -Match '^[A-Z]{2}-\d{2}$' -Because $entry.Name }
            foreach ($collection in $entry.Collections) { $collection | Should -BeIn @('Exe', 'Dll') -Because $entry.Name }
        }
        foreach ($tool in 'cmd.exe', 'powershell.exe', 'pwsh.exe', 'wscript.exe', 'cscript.exe', 'mshta.exe', 'regedit.exe', 'reg.exe', 'regsvr32.exe', 'rundll32.exe',
            'msbuild.exe', 'installutil.exe', 'csc.exe', 'certutil.exe', 'bitsadmin.exe', 'taskmgr.exe', 'explorer.exe', 'control.exe', 'mmc.exe', 'msiexec.exe',
            'schtasks.exe', 'wmic.exe', 'forfiles.exe', 'setx.exe', 'runas.exe', 'cmstp.exe', 'odbcconf.exe', 'hh.exe', 'pcalua.exe', 'presentationhost.exe',
            'wsl.exe', 'bash.exe', 'OpenWith.exe', 'notepad.exe', 'write.exe', 'msedge.exe', 'iexplore.exe') {
            $script:AppLockerSettings.DeniedWindowsTools | Should -Contain $tool
        }
        foreach ($name in 'WebView2', 'Steam', 'Epic Games', 'Battle.net', 'Riot Client', 'Riot Vanguard', 'EA app', 'Ubisoft Connect', 'EasyAntiCheat', 'BattlEye') {
            @($script:AppLockerSettings.AllowedFolders | ForEach-Object { $_.Name }) | Should -Contain $name
        }
        @($script:AppLockerSettings.AllowedPackages).Count | Should -Be 0
        $script:AppLockerSettings.UnsupportedEditions | Should -Contain 'Core*'
    }

    It 'ogni testo usato dagli script e dal modulo esiste nel psd1 (NF-10)' {
        $keys = [System.Collections.Generic.List[string]]::new()
        foreach ($file in @($script:LockdownModulePath, $script:SetAppLockerScript, $script:RemoveAppLockerScript, $script:ReportAppLockerScript, $script:DenyListScript)) {
            $text = Get-Content -LiteralPath $file -Raw
            foreach ($match in [regex]::Matches($text, "Get-UdlAppLockerMessage -Key '([A-Za-z]+)'")) { $keys.Add($match.Groups[1].Value) }
        }
        $keys.AddRange([string[]]@('NextStepAudit', 'NextStepEnforce', 'SuggestClientFolderSigned', 'SuggestClientFolderUnsigned', 'SuggestSigned', 'SuggestUnsigned'))
        $keys.Count | Should -BeGreaterThan 15
        foreach ($key in ($keys | Sort-Object -Unique)) {
            $script:AppLockerSettings.Messages.ContainsKey($key) | Should -BeTrue -Because "testo '$key'"
        }
    }
}

Describe 'SC-03 / SC-04: divieti per editore degli strumenti Microsoft (piano 079, criterio 1)' -Tag 'SC-03', 'SC-04' {
    BeforeAll {
        # Nomi minimi di §5.1 del piano 079 (nome del file; nel psd1 il nome binario in maiuscolo).
        $script:expectedExe = @(
            'cmd', 'powershell', 'powershell_ise', 'pwsh', 'wscript', 'cscript', 'mshta', 'regedit', 'regedt32', 'reg', 'regsvr32', 'rundll32'
            'msbuild', 'installutil', 'csc', 'certutil', 'bitsadmin', 'taskmgr', 'explorer', 'control', 'mmc', 'msiexec', 'schtasks', 'wmic'
            'forfiles', 'setx', 'runas', 'cmstp', 'odbcconf', 'hh', 'pcalua', 'presentationhost', 'wsl', 'bash', 'openwith', 'notepad', 'write'
            'msedge', 'iexplore'
            'Microsoft.Workflow.Compiler', 'RegAsm', 'RegSvcs', 'vbc', 'jsc', 'ilasm', 'AddInProcess', 'AddInProcess32', 'AddInUtil'
            'aspnet_compiler', 'dfsvc', 'mavinject', 'curl', 'tar', 'certreq', 'ftp', 'finger', 'SyncAppvPublishingServer', 'ScriptRunner'
            'msdt', 'cmdl32', 'esentutl', 'expand', 'extrac32', 'xwizard', 'regini', 'resmon', 'perfmon', 'msconfig', 'winrs'
            'InfDefaultInstall', 'dotnet', 'csi', 'rcsi', 'fsi', 'fsiAnyCpu', 'cdb', 'windbg', 'kd', 'ntkd', 'ntsd', 'dbghost', 'dbgsvc'
            'wslconfig', 'wslhost', 'lxrun', 'runscripthelper', 'texttransform', 'visualuiaverifynative', 'wfc', 'bginfo', 'kill'
            'dnx', 'powershellcustomhost', 'msxsl', 'ieexec', 'ttdinject', 'tttracer'
        ) | ForEach-Object { "$_.exe" }
        $script:expectedDll = @('System.Management.Automation.dll', 'Microsoft.Build.dll', 'Microsoft.Build.Framework.dll', 'MSBuild.dll', 'lxssmanager.dll')
        $script:document = [xml]$script:enforceXml
    }

    It 'il psd1 contiene ogni nome del piano nella raccolta giusta, con editore Microsoft preciso' {
        $script:AppLockerSettings.MicrosoftPublisherName | Should -Be 'O=MICROSOFT CORPORATION, L=REDMOND, S=WASHINGTON, C=US'
        foreach ($pair in @(@{ Names = $script:expectedExe; Collection = 'Exe' }, @{ Names = $script:expectedDll; Collection = 'Dll' })) {
            foreach ($name in $pair.Names) {
                $entry = @($script:AppLockerSettings.DeniedMicrosoftBinaries | Where-Object { $_.BinaryName -eq $name.ToUpperInvariant() })
                $entry.Count | Should -Be 1 -Because $name
                @($entry[0].Collections) | Should -Be @($pair.Collection) -Because $name
                $entry[0].Source | Should -BeIn @('Windows', 'LOLBAS', 'MS-block') -Because $name
            }
        }
    }

    It 'per ogni voce una FilePublisherRule Deny del gruppo dei clienti con editore Microsoft, prodotto *, nome binario e versioni *' {
        foreach ($entry in $script:settings.DeniedMicrosoftBinaries) {
            foreach ($type in $entry.Collections) {
                $rules = @($script:document.SelectNodes("/AppLockerPolicy/RuleCollection[@Type='$type']/FilePublisherRule[@Action='Deny'][Conditions/FilePublisherCondition[@BinaryName='$($entry.BinaryName)']]"))
                $rules.Count | Should -Be 1 -Because "$type $($entry.BinaryName)"
                $rules[0].GetAttribute('UserOrGroupSid') | Should -Be $script:ClientGroupSid
                $rules[0].GetAttribute('Description') | Should -Match 'SC-03, SC-04, SC-05'
                $condition = $rules[0].SelectSingleNode('Conditions/FilePublisherCondition')
                $condition.GetAttribute('PublisherName') | Should -Be $script:settings.MicrosoftPublisherName
                $condition.GetAttribute('ProductName') | Should -Be '*'
                $range = $condition.SelectSingleNode('BinaryVersionRange')
                $range.GetAttribute('LowSection') | Should -Be '*'
                $range.GetAttribute('HighSection') | Should -Be '*'
                $rules[0].SelectSingleNode('Exceptions') | Should -BeNullOrEmpty
            }
        }
        $denies = @($script:document.SelectNodes('/AppLockerPolicy/RuleCollection/*[@Action="Deny"]'))
        $expectedCount = (@($script:settings.DeniedMicrosoftBinaries | ForEach-Object { @($_.Collections) }) | Measure-Object).Count
        $denies.Count | Should -Be $expectedCount
        @($denies | Where-Object { $_.GetAttribute('UserOrGroupSid') -ne $script:ClientGroupSid }) | Should -BeNullOrEmpty
        @($denies | ForEach-Object { $_.ParentNode.GetAttribute('Type') } | Sort-Object -Unique) | Should -Be @('Dll', 'Exe')
    }

    It 'nuovi strumenti di %SYSTEM32% anche tra le eccezioni per percorso (doppia difesa)' {
        $exe = $script:document.SelectSingleNode("/AppLockerPolicy/RuleCollection[@Type='Exe']/FilePathRule[@UserOrGroupSid='$($script:ClientGroupSid)'][Conditions/FilePathCondition[@Path='%WINDIR%\*']]")
        $exceptions = @($exe.SelectNodes('Exceptions/FilePathCondition') | ForEach-Object { $_.GetAttribute('Path') })
        foreach ($expected in '%SYSTEM32%\curl.exe', '%SYSTEM32%\esentutl.exe', '%SYSTEM32%\mavinject.exe', '%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe') {
            $exceptions | Should -Contain $expected
        }
    }
}

Describe 'SC-02: regole "tutto" per il gruppo dei manutentori (piano 079, criterio 5)' -Tag 'SC-02' {
    It 'regola * per il SID dei manutentori in tutte e cinque le raccolte (Appx per editore *), mai Deny' {
        $document = [xml]$script:enforceXml
        foreach ($type in 'Exe', 'Dll', 'Script', 'Msi') {
            $document.SelectSingleNode("/AppLockerPolicy/RuleCollection[@Type='$type']/FilePathRule[@UserOrGroupSid='$($script:MaintainerGroupSid)' and @Action='Allow']/Conditions/FilePathCondition[@Path='*']") |
                Should -Not -BeNullOrEmpty -Because $type
        }
        $document.SelectSingleNode("/AppLockerPolicy/RuleCollection[@Type='Appx']/FilePublisherRule[@UserOrGroupSid='$($script:MaintainerGroupSid)' and @Action='Allow']/Conditions/FilePublisherCondition[@PublisherName='*']") |
            Should -Not -BeNullOrEmpty
        @($document.SelectNodes("//*[@Action='Deny' and (@UserOrGroupSid='$($script:MaintainerGroupSid)' or @UserOrGroupSid='S-1-5-32-544')]")) | Should -BeNullOrEmpty
    }

    It 'manutentori: consentito tutto, anche cmd.exe firmato in una libreria (valutazione semplificata)' {
        Get-TestAppLockerDecision -Xml $script:enforceXml -Sids @($script:MaintainerGroupSid) -Collection Exe -FilePath 'C:\Windows\System32\cmd.exe' -Publisher $script:settings.MicrosoftPublisherName -BinaryName 'CMD.EXE' | Should -Be 'Allowed'
        Get-TestAppLockerDecision -Xml $script:enforceXml -Sids @($script:MaintainerGroupSid) -Collection Script -FilePath 'C:\Users\a\x.ps1' | Should -Be 'Allowed'
    }

    It 'SID dei manutentori non valido, riservato o uguale a quello dei clienti → errore (<Sid>)' -ForEach @(
        @{ Sid = 'S-1-5-32-544' }
        @{ Sid = 'S-1-1-0' }
        @{ Sid = 'S-1-5-21-1000-2000-3000-1010' }
        @{ Sid = 'UnderdomeMaintainers' }
    ) {
        { New-UnderdomeAppLockerPolicyXml -Settings $script:settings -ClientGroupSid $script:ClientGroupSid -MaintainerGroupSid $Sid -Mode Audit -InstallRoot $script:installRoot } |
            Should -Throw -ExpectedMessage '*gruppo dei manutentori*'
    }
}

Describe 'SC-03: la convalida rifiuta le regole Deny non ammesse e segnala quelle mancanti (piano 079, criterio 2)' -Tag 'SC-03' {
    BeforeAll {
        function Get-DenyRule {
            param($Document, [string]$Binary = 'CMD.EXE')
            $Document.SelectSingleNode("//RuleCollection[@Type='Exe']/FilePublisherRule[@Action='Deny'][Conditions/FilePublisherCondition[@BinaryName='$Binary']]")
        }
    }

    It '<Case> → problema' -ForEach @(
        @{ Case = 'Deny per Administrators'; Edit = { param($d) (Get-DenyRule $d).SetAttribute('UserOrGroupSid', 'S-1-5-32-544') }; Expected = '*azione ''Deny''*' }
        @{ Case = 'Deny per i manutentori'; Edit = { param($d) (Get-DenyRule $d).SetAttribute('UserOrGroupSid', 'S-1-5-21-1000-2000-3000-1020') }; Expected = '*azione ''Deny''*' }
        @{ Case = 'Deny per un altro SID'; Edit = { param($d) (Get-DenyRule $d).SetAttribute('UserOrGroupSid', 'S-1-5-21-9-9-9-9') }; Expected = '*SID inatteso*' }
        @{ Case = 'editore O=ALTRO'; Edit = { param($d) (Get-DenyRule $d).SelectSingleNode('Conditions/FilePublisherCondition').SetAttribute('PublisherName', 'O=ALTRO') }; Expected = '*O=ALTRO*' }
        @{ Case = 'BinaryName *'; Edit = { param($d) (Get-DenyRule $d).SelectSingleNode('Conditions/FilePublisherCondition').SetAttribute('BinaryName', '*') }; Expected = '*nome binario ''`*''*' }
        @{ Case = 'BinaryName vuoto'; Edit = { param($d) (Get-DenyRule $d).SelectSingleNode('Conditions/FilePublisherCondition').SetAttribute('BinaryName', '') }; Expected = '*nome binario ''''*' }
        @{ Case = 'prodotto diverso da *'; Edit = { param($d) (Get-DenyRule $d).SelectSingleNode('Conditions/FilePublisherCondition').SetAttribute('ProductName', 'MICROSOFT WINDOWS') }; Expected = '*prodotto*' }
        @{ Case = 'nome fuori elenco'; Edit = { param($d) (Get-DenyRule $d).SelectSingleNode('Conditions/FilePublisherCondition').SetAttribute('BinaryName', 'GIOCO.EXE') }; Expected = '*GIOCO.EXE*non presente*' }
        @{ Case = 'Deny per percorso'; Edit = { param($d) $r = $d.SelectSingleNode("//RuleCollection[@Type='Exe']/FilePathRule[contains(@Name, 'Libreria')]"); $r.SetAttribute('Action', 'Deny') }; Expected = '*solo per editore*' }
        @{ Case = 'Deny con eccezioni'; Edit = { param($d) $r = Get-DenyRule $d; $e = $d.CreateElement('Exceptions'); $c = $d.CreateElement('FilePathCondition'); $c.SetAttribute('Path', 'D:\Games\*'); $null = $e.AppendChild($c); $null = $r.AppendChild($e) }; Expected = '*eccezioni*' }
        @{ Case = 'Deny nella raccolta Script'; Edit = { param($d) $r = (Get-DenyRule $d).CloneNode($true); $r.SetAttribute('Id', '22222222-2222-2222-2222-222222222222'); $null = $d.SelectSingleNode("//RuleCollection[@Type='Script']").AppendChild($r) }; Expected = '*raccolta Script*' }
        @{ Case = 'voce del psd1 senza regola'; Edit = { param($d) $r = Get-DenyRule $d 'CURL.EXE'; $null = $r.ParentNode.RemoveChild($r) }; Expected = '*manca la regola Deny*CURL.EXE*' }
        @{ Case = 'Dll senza regola'; Edit = { param($d) $r = $d.SelectSingleNode("//RuleCollection[@Type='Dll']/FilePublisherRule[@Action='Deny'][Conditions/FilePublisherCondition[@BinaryName='SYSTEM.MANAGEMENT.AUTOMATION.DLL']]"); $null = $r.ParentNode.RemoveChild($r) }; Expected = '*raccolta Dll: manca la regola Deny*SYSTEM.MANAGEMENT.AUTOMATION.DLL*' }
        @{ Case = 'manca la regola * dei manutentori'; Edit = { param($d) $r = $d.SelectSingleNode("//RuleCollection[@Type='Script']/FilePathRule[@UserOrGroupSid='S-1-5-21-1000-2000-3000-1020']"); $null = $r.ParentNode.RemoveChild($r) }; Expected = '*Script: manca la regola ''`*'' per il gruppo dei manutentori*' }
    ) {
        $document = [xml]$script:enforceXml
        & $Edit $document
        $problems = @(Get-UdlAppLockerPolicyProblem -Xml $document.OuterXml -Mode Enforce -ClientGroupSid $script:ClientGroupSid -MaintainerGroupSid $script:MaintainerGroupSid -Settings $script:settings)
        $problems.Count | Should -BeGreaterThan 0
        ($problems -join "`n") | Should -BeLike $Expected
    }

    It 'SID dei manutentori riservato passato alla convalida → problema' {
        @(Get-UdlAppLockerPolicyProblem -Xml $script:enforceXml -Mode Enforce -ClientGroupSid $script:ClientGroupSid -MaintainerGroupSid 'S-1-5-32-545' -Settings $script:settings) -join "`n" |
            Should -BeLike '*manutentori non ammesso*'
    }

    It 'dati del psd1 non validi → errore prima di generare (<Case>)' -ForEach @(
        @{ Case = 'editore Microsoft *'; Setup = { param($s) $s.MicrosoftPublisherName = '*' } }
        @{ Case = 'BinaryName *'; Setup = { param($s) $s.DeniedMicrosoftBinaries = @(@{ BinaryName = '*'; Collections = @('Exe'); Source = 'LOLBAS' }) } }
        @{ Case = 'BinaryName vuoto'; Setup = { param($s) $s.DeniedMicrosoftBinaries = @(@{ BinaryName = ''; Collections = @('Exe'); Source = 'LOLBAS' }) } }
        @{ Case = 'raccolta Script'; Setup = { param($s) $s.DeniedMicrosoftBinaries = @(@{ BinaryName = 'X.EXE'; Collections = @('Script'); Source = 'LOLBAS' }) } }
        @{ Case = 'doppione'; Setup = { param($s) $s.DeniedMicrosoftBinaries = @(@{ BinaryName = 'X.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }, @{ BinaryName = 'x.exe'; Collections = @('Exe'); Source = 'LOLBAS' }) } }
    ) {
        $bad = Get-TestAppLockerSetting
        & $Setup $bad
        { New-UnderdomeAppLockerPolicyXml -Settings $bad -ClientGroupSid $script:ClientGroupSid -MaintainerGroupSid $script:MaintainerGroupSid -Mode Audit -InstallRoot $script:installRoot } |
            Should -Throw -ExpectedMessage '*Divieto non valido*'
    }
}

Describe 'SC-05 / SC-04: la Deny per editore vale anche nelle librerie (piano 079, criterio 3)' -Tag 'SC-05', 'SC-04' {
    It '<Expected>: <Collection> <Path> (<Binary>)' -ForEach @(
        @{ Collection = 'Exe'; Path = 'D:\Games\x\cmd.exe'; Binary = 'CMD.EXE'; Signed = $true; Expected = 'Denied' }
        @{ Collection = 'Exe'; Path = 'D:\Games\x\gioco.exe'; Binary = ''; Signed = $false; Expected = 'Allowed' }
        @{ Collection = 'Dll'; Path = 'D:\Games\x\System.Management.Automation.dll'; Binary = 'SYSTEM.MANAGEMENT.AUTOMATION.DLL'; Signed = $true; Expected = 'Denied' }
        @{ Collection = 'Exe'; Path = 'C:\Windows\System32\curl.exe'; Binary = 'CURL.EXE'; Signed = $true; Expected = 'Denied' }
        @{ Collection = 'Exe'; Path = 'C:\Windows\System32\conhost.exe'; Binary = 'CONHOST.EXE'; Signed = $true; Expected = 'Allowed' }
        @{ Collection = 'Dll'; Path = 'C:\Windows\System32\kernel32.dll'; Binary = 'KERNEL32.DLL'; Signed = $true; Expected = 'Allowed' }
        @{ Collection = 'Exe'; Path = 'D:\Games\x\cmd.exe'; Binary = 'CMD.EXE'; Signed = $false; Expected = 'Allowed' }
    ) {
        $publisher = if ($Signed) { $script:settings.MicrosoftPublisherName } else { '' }
        Get-TestAppLockerDecision -Xml $script:enforceXml -Sids $script:clientSids -Collection $Collection -FilePath $Path -Publisher $publisher -BinaryName $Binary | Should -Be $Expected
    }
}

Describe 'NF-08: confronto canonico e criterio di ripristino' -Tag 'NF-08' {
    It 'stesso criterio con raccolte e attributi in altro ordine → uguale; modalità diversa → diverso' {
        $document = [xml]$script:auditXml
        $root = $document.DocumentElement
        $first = $root.FirstChild
        $null = $root.RemoveChild($first)
        $null = $root.AppendChild($first)
        Test-UdlAppLockerPolicyEqual -First $script:auditXml -Second $document.OuterXml | Should -BeTrue
        Test-UdlAppLockerPolicyEqual -First $script:auditXml -Second $script:enforceXml | Should -BeFalse
    }

    It 'criterio vuoto, raccolte NotConfigured senza regole e criterio completato per il ripristino sono equivalenti' {
        $restore = Complete-UdlAppLockerRestorePolicy -Xml ''
        @(([xml]$restore).AppLockerPolicy.RuleCollection | ForEach-Object { "$($_.Type)=$($_.EnforcementMode)" } | Sort-Object) -join ',' |
            Should -Be 'Appx=NotConfigured,Dll=NotConfigured,Exe=NotConfigured,Msi=NotConfigured,Script=NotConfigured'
        Test-UdlAppLockerPolicyEqual -First '' -Second $restore | Should -BeTrue
        Test-UdlAppLockerPolicyEqual -First $script:EmptyLocalPolicy -Second $restore | Should -BeTrue
        Test-UdlAppLockerPolicyEqual -First $script:auditXml -Second $restore | Should -BeFalse
    }

    It 'ripristino di un criterio precedente con la sola raccolta Exe: le altre diventano NotConfigured, Exe resta' {
        $previous = '<AppLockerPolicy Version="1"><RuleCollection Type="Exe" EnforcementMode="AuditOnly"><FilePathRule Id="11111111-1111-1111-1111-111111111111" Name="vecchia" Description="" UserOrGroupSid="S-1-1-0" Action="Allow"><Conditions><FilePathCondition Path="%PROGRAMFILES%\*" /></Conditions></FilePathRule></RuleCollection></AppLockerPolicy>'
        $restore = [xml](Complete-UdlAppLockerRestorePolicy -Xml $previous)
        $restore.SelectSingleNode("//RuleCollection[@Type='Exe']").GetAttribute('EnforcementMode') | Should -Be 'AuditOnly'
        $restore.SelectSingleNode("//RuleCollection[@Type='Exe']/FilePathRule[@Name='vecchia']") | Should -Not -BeNullOrEmpty
        $restore.SelectSingleNode("//RuleCollection[@Type='Dll']").GetAttribute('EnforcementMode') | Should -Be 'NotConfigured'
    }
}

Describe 'AG-11: nessun hook, driver o iniezione negli script di AppLocker' -Tag 'AG-11' {
    It 'gli script di AppLocker usano solo AppLocker, servizi ed eventi di Windows' {
        foreach ($file in @($script:SetAppLockerScript, $script:RemoveAppLockerScript, $script:ReportAppLockerScript)) {
            Get-Content -LiteralPath $file -Raw | Should -Not -Match '(?i)SetWindowsHookEx|WriteProcessMemory|ReadProcessMemory|CreateRemoteThread|NtLoadDriver|Add-Type' -Because $file
        }
    }

    It 'Set-AppLockerPolicy compare una sola volta, nel wrapper, senza -Merge; Get-AppLockerPolicy solo con -Local' {
        $calls = foreach ($file in @($script:LockdownModulePath, $script:SetAppLockerScript, $script:RemoveAppLockerScript, $script:ReportAppLockerScript)) {
            (Get-ScriptAst -Path $file).FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -in @('Set-AppLockerPolicy', 'Get-AppLockerPolicy') }, $true)
        }
        $set = @($calls | Where-Object { $_.GetCommandName() -eq 'Set-AppLockerPolicy' })
        $set.Count | Should -Be 1
        @($set[0].CommandElements | Where-Object { $_ -is [System.Management.Automation.Language.CommandParameterAst] } | ForEach-Object { $_.ParameterName }) | Should -Be @('XmlPolicy')
        $function = $set[0].Parent
        while ($function -isnot [System.Management.Automation.Language.FunctionDefinitionAst]) { $function = $function.Parent }
        $function.Name | Should -Be 'Set-UdlLocalAppLockerPolicy'
        foreach ($get in @($calls | Where-Object { $_.GetCommandName() -eq 'Get-AppLockerPolicy' })) {
            $get.Extent.Text | Should -Match '-Local'
        }
    }
}
