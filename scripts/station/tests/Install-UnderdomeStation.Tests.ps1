#Requires -Version 7.4
# Test Pester (>= 6.0) di Install-UnderdomeStation.ps1 (piano 046).
# REGOLA 6 di CLAUDE.md: lo script gira solo dentro i Mock. Servizi (New-Service, Set-Service, Stop-Service,
# Start-Service), sc.exe, Set-Acl, registro eventi, utenti e gruppi sono tutti simulati; i file si copiano
# solo in TestDrive. Nessun servizio, ACL, utente o sorgente del registro eventi viene toccato davvero.

BeforeAll {
    . (Join-Path -Path $PSScriptRoot -ChildPath 'StationTestSupport.ps1')
    $script:installScript = Join-Path -Path (Get-StationScriptFolder) -ChildPath 'Install-UnderdomeStation.ps1'
    $script:installContent = Get-Content -LiteralPath $script:installScript -Raw
    # Mock vuole che i comandi esistano in questo ambito: le funzioni dello script si caricano dall'AST.
    . ([scriptblock]::Create((Get-StationFunctionDefinition -Path $script:installScript)))

    function Initialize-InstallMock {
        # Tutto ciò che modifica il sistema è simulato; le letture rispondono come su un PC pilota pulito.
        Mock Test-IsAdministrator { $true }
        Mock Get-LocalUser { [pscustomobject]@{ Name = 'Cliente'; SID = 'S-1-5-21-1000-2000-3000-1001' } }
        Mock Get-LocalGroupMember { @([pscustomobject]@{ Name = 'PILOTA\Max'; SID = 'S-1-5-21-1000-2000-3000-500' }) }
        Mock Test-WebView2Runtime { $true }
        Mock Get-Service { $null }
        Mock Get-StationServiceInfo { $null }
        Mock Stop-Service {}
        Mock Start-Service {}
        Mock Set-Service {}
        Mock New-Service { [pscustomobject]@{ Name = $Name } }
        Mock Remove-Service {}
        Mock Set-Acl {}
        Mock sc.exe { Set-Variable -Name LASTEXITCODE -Value 0 -Scope Global }
        Mock Test-StationEventSource { $false }
        Mock Register-StationEventSource {}
        Mock Write-Warning {}
        Mock Write-Information {}
    }
}

Describe 'AG-01 / regola 6: con -WhatIf Install-UnderdomeStation non modifica nulla (criterio 1)' {
    BeforeEach {
        # Il pacchetto finto si crea prima dei Mock dei cmdlet di file.
        $script:package = New-TestStationPackage -Path (Join-Path $TestDrive "pkg-$([guid]::NewGuid().ToString('N'))")
        $script:root = Join-Path $TestDrive "install-$([guid]::NewGuid().ToString('N'))"
        Initialize-InstallMock
        Mock Copy-Item {}
        Mock Remove-Item {}
        Mock New-Item {}
        Mock Set-Content {}
    }

    It 'nessun mock di modifica viene invocato (servizio, copia, ACL, sc.exe, registro eventi, file)' {
        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Start -WhatIf

        Should -Invoke New-Service -Times 0 -Exactly
        Should -Invoke Set-Service -Times 0 -Exactly
        Should -Invoke Stop-Service -Times 0 -Exactly
        Should -Invoke Start-Service -Times 0 -Exactly
        Should -Invoke Copy-Item -Times 0 -Exactly
        Should -Invoke Remove-Item -Times 0 -Exactly
        Should -Invoke New-Item -Times 0 -Exactly
        Should -Invoke Set-Content -Times 0 -Exactly
        Should -Invoke Set-Acl -Times 0 -Exactly
        Should -Invoke sc.exe -Times 0 -Exactly
        Should -Invoke Register-StationEventSource -Times 0 -Exactly
        Test-Path -LiteralPath $script:root | Should -BeFalse
    }

    It 'con un servizio già installato e in esecuzione non lo arresta' {
        $exe = Join-Path (Join-Path $script:root 'Agent') 'Underdome.Agent.exe'
        Mock Get-Service { [pscustomobject]@{ Name = 'Underdome.Agent'; Status = 'Running' } }
        Mock Get-StationServiceInfo { [pscustomobject]@{ PathName = "`"$exe`""; StartName = 'LocalSystem' } }

        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -WhatIf

        Should -Invoke Stop-Service -Times 0 -Exactly
        Should -Invoke Set-Service -Times 0 -Exactly
        Should -Invoke sc.exe -Times 0 -Exactly
    }
}

Describe 'AG-01 / SC-01: installazione simulata (criterio 2)' {
    BeforeEach {
        Initialize-InstallMock
        $script:package = New-TestStationPackage -Path (Join-Path $TestDrive "pkg-$([guid]::NewGuid().ToString('N'))")
        $script:root = Join-Path $TestDrive "install-$([guid]::NewGuid().ToString('N'))"
        $script:agentExe = Join-Path (Join-Path $script:root 'Agent') 'Underdome.Agent.exe'
    }

    It 'crea il servizio LocalSystem ad avvio automatico con il percorso tra virgolette' {
        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false

        Should -Invoke New-Service -Times 1 -Exactly -ParameterFilter {
            $Name -eq 'Underdome.Agent' -and
            $BinaryPathName -eq "`"$script:agentExe`"" -and
            $StartupType -eq 'Automatic' -and
            $null -eq $Credential -and
            -not [string]::IsNullOrWhiteSpace($Description)
        }
        Should -Invoke New-Service -Times 0 -Exactly -ParameterFilter { $StartupType -ne 'Automatic' }
    }

    It 'configura il ripristino: riavvio dopo errore e failureflag 1, senza delayed-auto' {
        $calls = [System.Collections.Generic.List[string]]::new()
        Mock sc.exe { $calls.Add(($args -join ' ')); Set-Variable -Name LASTEXITCODE -Value 0 -Scope Global }

        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false

        $calls | Should -Contain 'failure Underdome.Agent reset= 86400 actions= restart/1000/restart/1000/restart/5000'
        $calls | Should -Contain 'failureflag Underdome.Agent 1'
        ($calls -join ' ') | Should -Not -Match 'delayed'
    }

    It 'si ferma se sc.exe fallisce' {
        Mock sc.exe { Set-Variable -Name LASTEXITCODE -Value 5 -Scope Global; 'Accesso negato.' }

        { & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false } |
            Should -Throw -ExpectedMessage '*sc.exe failure*5*'
    }

    It 'copia Agent, Shell e ClientUi e scrive il marcatore' {
        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false

        $script:agentExe | Should -Exist
        Join-Path $script:root 'Shell/Underdome.Shell.exe' | Should -Exist
        Join-Path $script:root 'ClientUi/index.html' | Should -Exist
        Join-Path $script:root '.underdome-station' | Should -Exist
    }

    It 'registra le sorgenti Underdome.Agent e Underdome.Shell solo se mancano' {
        Mock Test-StationEventSource { $Name -eq 'Underdome.Agent' }

        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false

        Should -Invoke Register-StationEventSource -Times 1 -Exactly
        Should -Invoke Register-StationEventSource -Times 1 -Exactly -ParameterFilter { $Name -eq 'Underdome.Shell' -and $LogName -eq 'Application' }
    }

    It 'avvia il servizio solo con -Start' {
        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false
        Should -Invoke Start-Service -Times 0 -Exactly

        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Start -Confirm:$false
        Should -Invoke Start-Service -Times 1 -Exactly -ParameterFilter { $Name -eq 'Underdome.Agent' }
    }

    It 'aggiornamento: arresta il servizio esistente prima della copia, non lo ricrea e ne conferma l avvio automatico' {
        $order = [System.Collections.Generic.List[string]]::new()
        $agentExe = $script:agentExe
        Mock Get-Service { [pscustomobject]@{ Name = 'Underdome.Agent'; Status = 'Running' } }
        Mock Get-StationServiceInfo { [pscustomobject]@{ PathName = "`"$agentExe`""; StartName = 'LocalSystem' } }
        Mock Stop-Service { $order.Add('stop') }
        Mock Copy-StationComponent { $order.Add('copy') }
        # Con la copia simulata la cartella Agent non esiste: anche la scrittura dei file è simulata.
        Mock Set-Content {}

        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false

        Should -Invoke Stop-Service -Times 1 -Exactly
        $order[0] | Should -Be 'stop'
        $order | Should -Contain 'copy'
        Should -Invoke New-Service -Times 0 -Exactly
        Should -Invoke Set-Service -Times 1 -Exactly -ParameterFilter { $StartupType -eq 'Automatic' }
        Should -Invoke sc.exe -Times 2 -Exactly
    }

    It 'si ferma se il servizio esiste con un altro eseguibile o un altro account' -ForEach @(
        @{ Case = 'altro eseguibile'; PathName = '"C:\Altro\agent.exe"'; StartName = 'LocalSystem'; Expected = '*altro eseguibile*' }
        @{ Case = 'altro account'; PathName = $null; StartName = '.\Cliente'; Expected = '*LocalSystem*' }
    ) {
        $info = [pscustomobject]@{ PathName = ($PathName ?? "`"$script:agentExe`""); StartName = $StartName }
        Mock Get-Service { [pscustomobject]@{ Name = 'Underdome.Agent'; Status = 'Stopped' } }
        Mock Get-StationServiceInfo { $info }
        Mock Copy-Item {}

        { & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false } |
            Should -Throw -ExpectedMessage $Expected
        Should -Invoke Copy-Item -Times 0 -Exactly
        Should -Invoke New-Service -Times 0 -Exactly
    }

    It 'legge il nome del servizio da Agent:ServiceName del pacchetto (NF-09)' {
        $package = New-TestStationPackage -Path (Join-Path $TestDrive "pkg-nome-$([guid]::NewGuid().ToString('N'))") -ServiceName 'Underdome.Agent.Prova'

        & $script:installScript -PackagePath $package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false

        Should -Invoke New-Service -Times 1 -Exactly -ParameterFilter { $Name -eq 'Underdome.Agent.Prova' }
    }
}

Describe 'SC-01 / Q69: utente cliente, configurazione locale e segreti (criterio 3)' {
    BeforeEach {
        Initialize-InstallMock
        $script:package = New-TestStationPackage -Path (Join-Path $TestDrive "pkg-$([guid]::NewGuid().ToString('N'))")
        $script:root = Join-Path $TestDrive "install-$([guid]::NewGuid().ToString('N'))"
    }

    It 'rifiuta un utente cliente membro di Administrators (per SID) senza modificare nulla' {
        Mock Get-LocalGroupMember { @([pscustomobject]@{ Name = 'PILOTA\Altro'; SID = 'S-1-5-21-1000-2000-3000-1001' }) }
        Mock Copy-Item {}
        Mock Set-Content {}

        { & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false } |
            Should -Throw -ExpectedMessage '*Cliente*Administrators*SC-01*'
        Should -Invoke New-Service -Times 0 -Exactly
        Should -Invoke Copy-Item -Times 0 -Exactly
        Should -Invoke Set-Content -Times 0 -Exactly
        Should -Invoke Set-Acl -Times 0 -Exactly
        Should -Invoke sc.exe -Times 0 -Exactly
        Should -Invoke Get-LocalGroupMember -Times 1 -Exactly -ParameterFilter { $SID -eq 'S-1-5-32-544' }
    }

    It 'rifiuta un utente cliente amministratore riconosciuto per nome' {
        Mock Get-LocalGroupMember { @([pscustomobject]@{ Name = 'PILOTA\Cliente'; SID = 'S-1-5-21-9-9-9-1' }) }

        { & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false } |
            Should -Throw -ExpectedMessage '*Administrators*'
        Should -Invoke New-Service -Times 0 -Exactly
    }

    It 'si ferma se i membri di Administrators non si possono leggere (in dubbio non installa)' {
        Mock Get-LocalGroupMember { throw 'membro orfano' }

        { & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false } |
            Should -Throw -ExpectedMessage '*Administrators*membro orfano*'
        Should -Invoke New-Service -Times 0 -Exactly
    }

    It 'si ferma se l utente cliente non esiste' {
        Mock Get-LocalUser { $null }

        { & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false } |
            Should -Throw -ExpectedMessage '*Cliente*non esiste*'
        Should -Invoke New-Service -Times 0 -Exactly
    }

    It 'si ferma se non gira come amministratore, prima di qualunque lettura' {
        Mock Test-IsAdministrator { $false }

        { & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false } |
            Should -Throw -ExpectedMessage '*amministratore*'
        Should -Invoke Get-LocalUser -Times 0 -Exactly
        Should -Invoke New-Service -Times 0 -Exactly
    }

    It 'scrive appsettings.Local.json con ClientUserName e percorso della shell, senza PartialCleanupAcknowledged' {
        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false

        $localPath = Join-Path $script:root 'Agent/appsettings.Local.json'
        $localPath | Should -Exist
        $raw = Get-Content -LiteralPath $localPath -Raw
        $raw | Should -Not -Match 'PartialCleanupAcknowledged'
        $json = $raw | ConvertFrom-Json
        # Solo le due chiavi previste: niente server, token, codici o altre impostazioni.
        @($json.Agent.PSObject.Properties.Name) | Should -Be @('ClientUserName', 'Shell')
        @($json.Agent.Shell.PSObject.Properties.Name) | Should -Be @('ExecutablePath')
        @($json.PSObject.Properties.Name | Where-Object { $_ -ne '_comment' }) | Should -Be @('Agent')
        $json.Agent.ClientUserName | Should -Be 'Cliente'
        $json.Agent.Shell.ExecutablePath | Should -Be (Join-Path (Join-Path $script:root 'Shell') 'Underdome.Shell.exe')
    }

    It 'conserva un appsettings.Local.json già installato e scarta quello del pacchetto' {
        $package = New-TestStationPackage -Path (Join-Path $TestDrive "pkg-local-$([guid]::NewGuid().ToString('N'))") -WithLocalSettings
        $agentDir = Join-Path $script:root 'Agent'
        $null = New-Item -ItemType Directory -Path $agentDir -Force
        Set-Content -LiteralPath (Join-Path $script:root '.underdome-station') -Value 'marcatore' -Encoding utf8NoBOM
        $existing = '{ "Agent": { "ClientUserName": "Cliente", "MacAddressOverride": "AA-BB-CC-DD-EE-FF" } }'
        Set-Content -LiteralPath (Join-Path $agentDir 'appsettings.Local.json') -Value $existing -NoNewline -Encoding utf8NoBOM
        Set-Content -LiteralPath (Join-Path $agentDir 'vecchio.dll') -Value 'vecchio' -Encoding utf8NoBOM

        & $script:installScript -PackagePath $package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false

        Get-Content -LiteralPath (Join-Path $agentDir 'appsettings.Local.json') -Raw | Should -Be $existing
        Join-Path $agentDir 'vecchio.dll' | Should -Not -Exist -Because 'la copia sostituisce completamente la cartella'
        Join-Path $script:root 'Shell/appsettings.Local.json' | Should -Not -Exist
    }

    It 'scarta appsettings.Local.json del pacchetto anche alla prima installazione' {
        $package = New-TestStationPackage -Path (Join-Path $TestDrive "pkg-local2-$([guid]::NewGuid().ToString('N'))") -WithLocalSettings

        & $script:installScript -PackagePath $package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false

        Get-Content -LiteralPath (Join-Path $script:root 'Agent/appsettings.Local.json') -Raw | Should -Not -Match 'PartialCleanupAcknowledged'
        Should -Invoke Write-Warning -ParameterFilter { $Message -match 'Scartato' }
    }

    It 'il testo dello script non scrive mai il consenso alla pulizia parziale né segreti' {
        $script:installContent | Should -Not -Match 'PartialCleanupAcknowledged\s*='
        $script:installContent | Should -Not -Match '(?i)--code|enrollment-code|Read-Host'
        $output = Get-AgentLocalSettingContent -ClientUserName 'Cliente' -ShellExecutablePath 'X:\Underdome\Shell\Underdome.Shell.exe'
        $output | Should -Not -Match 'PartialCleanupAcknowledged'
    }

    It 'allinea Shell:AgentExecutablePath e Shell:ClientUiDirectory alla cartella d installazione' {
        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false

        $shell = (Get-Content -LiteralPath (Join-Path $script:root 'Shell/appsettings.json') -Raw | ConvertFrom-Json).Shell
        $shell.AgentExecutablePath | Should -Be (Join-Path (Join-Path $script:root 'Agent') 'Underdome.Agent.exe')
        $shell.ClientUiDirectory | Should -Be (Join-Path $script:root 'ClientUi')
        $shell.AppHost | Should -Be 'app.underdome.example'
    }

    It 'WebView2 Runtime assente: solo un avviso, l installazione continua (Q75)' {
        Mock Test-WebView2Runtime { $false }

        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false

        Should -Invoke Write-Warning -Times 1 -Exactly -ParameterFilter { $Message -match 'WebView2' }
        Should -Invoke New-Service -Times 1 -Exactly
    }
}

Describe 'Q75 rilevamento del WebView2 Runtime' {
    It 'Test-WebView2Runtime riconosce la chiave pv e ignora 0.0.0.0' {
        Mock Get-ItemProperty { [pscustomobject]@{ pv = '0.0.0.0' } } -ParameterFilter { $LiteralPath -eq 'k1' }
        Mock Get-ItemProperty { $null } -ParameterFilter { $LiteralPath -eq 'k2' }
        Mock Get-ItemProperty { [pscustomobject]@{ pv = '131.0.2903.70' } } -ParameterFilter { $LiteralPath -eq 'k3' }

        Test-WebView2Runtime -RegistryKeys @('k1', 'k2') | Should -BeFalse
        Test-WebView2Runtime -RegistryKeys @('k1', 'k3') | Should -BeTrue
    }
}

Describe 'SC-01: ACL della cartella d installazione (criterio 4)' {
    It 'New-StationAcl: Users solo lettura ed esecuzione, SYSTEM e Administrators controllo completo, ereditarietà disattivata' {
        $acl = New-StationAcl
        $acl.AreAccessRulesProtected | Should -BeTrue
        $rules = @($acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]))
        $rules.Count | Should -Be 3
        foreach ($rule in $rules) {
            $rule.AccessControlType | Should -Be 'Allow'
            $rule.IsInherited | Should -BeFalse
            $rule.InheritanceFlags | Should -Be ([System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit')
        }
        $bySid = @{}
        foreach ($rule in $rules) { $bySid[$rule.IdentityReference.Value] = $rule.FileSystemRights }

        $bySid['S-1-5-18'] | Should -Be ([System.Security.AccessControl.FileSystemRights]::FullControl)
        $bySid['S-1-5-32-544'] | Should -Be ([System.Security.AccessControl.FileSystemRights]::FullControl)
        $users = $bySid['S-1-5-32-545']
        # Windows aggiunge sempre Synchronize a ReadAndExecute.
        $synchronize = [int][System.Security.AccessControl.FileSystemRights]::Synchronize
        ([int]$users -band (-bnot $synchronize)) | Should -Be ([int][System.Security.AccessControl.FileSystemRights]::ReadAndExecute -band (-bnot $synchronize))
        $writeBits = [System.Security.AccessControl.FileSystemRights]'WriteData, AppendData, WriteExtendedAttributes, WriteAttributes, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership'
        ([int]$users -band [int]$writeBits) | Should -Be 0 -Because 'il cliente non deve poter scrivere né cancellare i binari'
        $bySid.Keys | Should -Not -Contain 'S-1-1-0' -Because 'nessuna voce per Everyone'
        $bySid.Keys | Should -Not -Contain 'S-1-5-11' -Because 'nessuna voce per Authenticated Users'
    }

    It 'applica l ACL alla cartella d installazione con Set-Acl' {
        Initialize-InstallMock
        $package = New-TestStationPackage -Path (Join-Path $TestDrive 'pkg-acl')
        $root = Join-Path $TestDrive 'install-acl'

        & $script:installScript -PackagePath $package -ClientUserName 'Cliente' -InstallRoot $root -Confirm:$false

        Should -Invoke Set-Acl -Times 1 -Exactly -ParameterFilter {
            $LiteralPath -eq $root -and $AclObject.AreAccessRulesProtected
        }
    }
}

Describe 'Sicurezza della cartella d installazione e del pacchetto' {
    BeforeEach {
        Initialize-InstallMock
        Mock Copy-Item {}
        $script:package = New-TestStationPackage -Path (Join-Path $TestDrive "pkg-$([guid]::NewGuid().ToString('N'))")
    }

    It 'rifiuta -InstallRoot <Case>' -ForEach @(
        @{ Case = 'relativo'; Root = 'Underdome' }
        @{ Case = 'uguale a Program Files'; Root = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles) }
        @{ Case = 'radice di unità'; Root = [System.IO.Path]::GetPathRoot([Environment]::SystemDirectory) }
        @{ Case = 'uguale alla cartella di Windows'; Root = [Environment]::GetFolderPath([Environment+SpecialFolder]::Windows) }
    ) {
        { & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $Root -Confirm:$false } |
            Should -Throw -ExpectedMessage '*-InstallRoot*'
        Should -Invoke Copy-Item -Times 0 -Exactly
        Should -Invoke Set-Acl -Times 0 -Exactly
    }

    It 'rifiuta una cartella esistente non vuota senza marcatore' {
        $root = Join-Path $TestDrive 'altro-programma'
        $null = New-Item -ItemType Directory -Path $root -Force
        Set-Content -LiteralPath (Join-Path $root 'file.txt') -Value 'altro' -Encoding utf8NoBOM

        { & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $root -Confirm:$false } |
            Should -Throw -ExpectedMessage '*non è un''installazione Underdome*'
        Should -Invoke Set-Acl -Times 0 -Exactly
    }

    It 'rifiuta un pacchetto incompleto' {
        Remove-Item -LiteralPath (Join-Path $script:package 'ClientUi/index.html')

        { & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot (Join-Path $TestDrive 'nuova') -Confirm:$false } |
            Should -Throw -ExpectedMessage '*Pacchetto incompleto*index.html*'
        Should -Invoke New-Service -Times 0 -Exactly
    }

    It 'non chiede l elevazione da solo e non tocca utenti, shell di Windows o criteri (M6)' {
        $script:installContent | Should -Not -Match '(?i)-Verb\s+RunAs'
        $script:installContent | Should -Not -Match '(?i)\b(New-LocalUser|Set-LocalUser|Add-LocalGroupMember|Remove-LocalGroupMember|Set-ExecutionPolicy)\b'
        $script:installContent | Should -Not -Match '(?i)Winlogon|AutoAdminLogon|\\Policies\\|AppLocker|Set-ItemProperty|New-ItemProperty'
        $script:installContent | Should -Not -Match '(?i)enroll\s+--'
    }
}
