#Requires -Version 7.4
# Test Pester (>= 6.0) di Install-UnderdomeStation.ps1 (piani 046, 053 e 055).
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
        param(
            # Senza: verifica e preparazione della radice dei dati simulate per intero (i test del piano 046 usano la
            # -DataRoot predefinita e non devono mai leggere né toccare il vero %ProgramData%). Con: si usano le funzioni
            # vere contro una -DataRoot in TestDrive, con la sola creazione protetta simulata (piano 053).
            [switch]$RealDataRoot
        )
        if (-not $RealDataRoot) {
            Mock Assert-StationDataTree {}
            Mock Initialize-StationDataRoot {}
        }
        else {
            # Piano 055 (Q94): la radice deve stare direttamente in ProgramData; nei test ProgramData è TestDrive.
            Mock Get-StationProgramDataFolder { $TestDrive }
        }
        # Mai una cartella con ACL protetta davvero, nemmeno in TestDrive (non si potrebbe più cancellare).
        Mock New-StationProtectedDirectory {}
        # Cartelle dei dati assenti, salvo Mock più specifici nei singoli test (la funzione vera ha i suoi test in TestDrive).
        Mock Get-StationPathAttribute { $null }
        # Rete di sicurezza: nessuna lettura del vero ProgramData.
        Mock Get-StationPathAttribute { throw "Test: lettura del vero ProgramData ('$Path')." } -ParameterFilter {
            $Path.StartsWith($env:ProgramData, [System.StringComparison]::OrdinalIgnoreCase)
        }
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

Describe 'SC-01 / SC-07 data root: ACL attesa, identica a quella dell agente (piano 053, criterio 2)' {
    BeforeAll {
        $script:clientSid = 'S-1-5-21-1000-2000-3000-1001'
        $script:fullControlSids = @('S-1-5-18', 'S-1-5-32-544')
    }

    It 'New-StationDataRootSecurity: protetta, SYSTEM e Administrators controllo completo ereditato, cliente RX solo sulla cartella' {
        $acl = New-StationDataRootSecurity -FullControlSids $script:fullControlSids -ClientSid $script:clientSid
        $acl.AreAccessRulesProtected | Should -BeTrue
        $rules = @($acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]))
        $rules.Count | Should -Be 3
        $bySid = @{}
        foreach ($rule in $rules) {
            $rule.AccessControlType | Should -Be 'Allow'
            $rule.IsInherited | Should -BeFalse
            $rule.PropagationFlags | Should -Be ([System.Security.AccessControl.PropagationFlags]::None)
            $bySid[$rule.IdentityReference.Value] = $rule
        }
        foreach ($sid in $script:fullControlSids) {
            $bySid[$sid].FileSystemRights | Should -Be ([System.Security.AccessControl.FileSystemRights]::FullControl)
            $bySid[$sid].InheritanceFlags | Should -Be ([System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit')
        }
        $client = $bySid[$script:clientSid]
        $client.InheritanceFlags | Should -Be ([System.Security.AccessControl.InheritanceFlags]::None)
        $writeBits = [System.Security.AccessControl.FileSystemRights]'WriteData, AppendData, WriteExtendedAttributes, WriteAttributes, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership'
        ([int]$client.FileSystemRights -band [int]$writeBits) | Should -Be 0 -Because 'il cliente non deve poter creare file o cartelle nella radice'
        foreach ($broad in @('S-1-5-32-545', 'S-1-5-11', 'S-1-1-0', 'S-1-5-4', 'S-1-3-0')) {
            $bySid.Keys | Should -Not -Contain $broad -Because 'nessuna voce per Users, Authenticated Users, Everyone, INTERACTIVE o CREATOR OWNER'
        }
    }

    It 'coincide con l equivalente icacls dell agente (TraversableAcl): /inheritance:r, SY e BA (OI)(CI)F, cliente (RX)' {
        $acl = New-StationDataRootSecurity -FullControlSids $script:fullControlSids -ClientSid $script:clientSid
        $sddl = $acl.GetSecurityDescriptorSddlForm([System.Security.AccessControl.AccessControlSections]::Access)
        $sddl | Should -Match '^D:P' -Because 'protetta: nessuna voce ereditata da ProgramData'
        $aces = @([regex]::Matches($sddl, '\([^)]*\)') | ForEach-Object { $_.Value } | Sort-Object)
        # 0x1200a9 = ReadAndExecute + Synchronize, come FileSystemRights.ReadAndExecute nell'agente.
        $aces | Should -Be (@('(A;OICI;FA;;;SY)', '(A;OICI;FA;;;BA)', "(A;;0x1200a9;;;$($script:clientSid))") | Sort-Object)
    }

    It 'Test-StationDirectoryAcl: uguale → vero; voce in più, voce ereditata o protezione assente → falso' {
        $expected = New-StationDataRootSecurity -FullControlSids $script:fullControlSids -ClientSid $script:clientSid
        Test-StationDirectoryAcl -Actual (New-StationDataRootSecurity -FullControlSids $script:fullControlSids -ClientSid $script:clientSid) -Expected $expected | Should -BeTrue

        $withUsers = New-StationDataRootSecurity -FullControlSids $script:fullControlSids -ClientSid $script:clientSid
        $withUsers.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
                [System.Security.Principal.SecurityIdentifier]::new('S-1-5-32-545'), 'ReadAndExecute', 'ContainerInherit, ObjectInherit', 'None', 'Allow'))
        Test-StationDirectoryAcl -Actual $withUsers -Expected $expected | Should -BeFalse

        $clientInherited = [System.Security.AccessControl.DirectorySecurity]::new()
        $clientInherited.SetAccessRuleProtection($true, $false)
        foreach ($sid in $script:fullControlSids) {
            $clientInherited.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
                    [System.Security.Principal.SecurityIdentifier]::new($sid), 'FullControl', 'ContainerInherit, ObjectInherit', 'None', 'Allow'))
        }
        $clientInherited.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
                [System.Security.Principal.SecurityIdentifier]::new($script:clientSid), 'ReadAndExecute', 'ContainerInherit, ObjectInherit', 'None', 'Allow'))
        Test-StationDirectoryAcl -Actual $clientInherited -Expected $expected | Should -BeFalse -Because 'il cliente RX ereditato da Cache e media non va bene sulla radice'

        $unprotected = New-StationDataRootSecurity -FullControlSids $script:fullControlSids -ClientSid $script:clientSid
        $unprotected.SetAccessRuleProtection($false, $false)
        Test-StationDirectoryAcl -Actual $unprotected -Expected $expected | Should -BeFalse
    }
}

Describe 'SC-01 data root: lettura degli attributi senza seguire i collegamenti (piano 053)' {
    It 'Get-StationPathAttribute: assente → $null; cartella; file; junction anche con destinazione sparita' {
        $base = Join-Path $TestDrive "attr-$([guid]::NewGuid().ToString('N'))"
        $null = New-Item -ItemType Directory -Path $base
        Get-StationPathAttribute -Path (Join-Path $base 'assente') | Should -BeNullOrEmpty

        $folder = Join-Path $base 'cartella'
        $null = New-Item -ItemType Directory -Path $folder
        $attributes = Get-StationPathAttribute -Path $folder
        ($attributes -band [System.IO.FileAttributes]::Directory) | Should -Not -Be 0
        ($attributes -band [System.IO.FileAttributes]::ReparsePoint) | Should -Be 0

        $file = Join-Path $base 'file.txt'
        Set-Content -LiteralPath $file -Value 'x' -Encoding utf8NoBOM
        ((Get-StationPathAttribute -Path $file) -band [System.IO.FileAttributes]::Directory) | Should -Be 0

        # Junction solo dentro TestDrive (non serve l'amministratore).
        $target = Join-Path $base 'destinazione'
        $null = New-Item -ItemType Directory -Path $target
        $junction = Join-Path $base 'collegamento'
        $null = New-Item -ItemType Junction -Path $junction -Target $target
        ((Get-StationPathAttribute -Path $junction) -band [System.IO.FileAttributes]::ReparsePoint) | Should -Not -Be 0
        Remove-Item -LiteralPath $target
        ((Get-StationPathAttribute -Path $junction) -band [System.IO.FileAttributes]::ReparsePoint) | Should -Not -Be 0 -Because 'una junction con destinazione assente esiste comunque'
        Get-StationDirectoryProblem -Path $junction -TrustedOwnerSids @('S-1-5-18', 'S-1-5-32-544') | Should -BeLike '*collegamento*'
        [System.IO.Directory]::Delete($junction)
    }
}

Describe 'SC-01 data root: installazione con -DataRoot in TestDrive (piano 053, criteri 1-5)' {
    BeforeEach {
        Initialize-InstallMock -RealDataRoot
        $script:id = [guid]::NewGuid().ToString('N')
        $script:dataRoot = Join-Path $TestDrive "data-$script:id"
        $script:package = New-TestStationPackage -Path (Join-Path $TestDrive "pkg-$script:id") `
            -DataDirectory (Join-Path $script:dataRoot 'Agent') -CacheDirectory (Join-Path $script:dataRoot 'Cache')
        $script:root = Join-Path $TestDrive "install-$script:id"
        $script:agentExe = Join-Path (Join-Path $script:root 'Agent') 'Underdome.Agent.exe'
        $script:clientSid = 'S-1-5-21-1000-2000-3000-1001'
        $script:expectedAcl = New-StationDataRootSecurity -FullControlSids @('S-1-5-18', 'S-1-5-32-544') -ClientSid $script:clientSid

        function Get-TestDirectorySecurity {
            param([string]$OwnerSid, [switch]$WithUsers)
            $security = New-StationDataRootSecurity -FullControlSids @('S-1-5-18', 'S-1-5-32-544') -ClientSid 'S-1-5-21-1000-2000-3000-1001'
            if ($WithUsers) {
                $security.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
                        [System.Security.Principal.SecurityIdentifier]::new('S-1-5-32-545'), 'ReadAndExecute', 'ContainerInherit, ObjectInherit', 'None', 'Allow'))
            }
            $security.SetOwner([System.Security.Principal.SecurityIdentifier]::new($OwnerSid))
            $security
        }
    }

    It 'criterio 1: con -WhatIf non crea la radice, non cambia ACL e non crea il servizio' {
        Mock Copy-Item {}
        Mock Set-Content {}

        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -DataRoot $script:dataRoot -Start -WhatIf

        Should -Invoke New-StationProtectedDirectory -Times 0 -Exactly
        Should -Invoke Set-Acl -Times 0 -Exactly
        Should -Invoke New-Service -Times 0 -Exactly
        Should -Invoke Start-Service -Times 0 -Exactly
        Test-Path -LiteralPath $script:dataRoot | Should -BeFalse
    }

    It 'criterio 2: radice assente → creata con l ACL protetta al momento della creazione, dopo la copia e prima del servizio' {
        $order = [System.Collections.Generic.List[string]]::new()
        $agentExe = $script:agentExe
        Mock New-StationProtectedDirectory { $order.Add($(if (Test-Path -LiteralPath $agentExe) { 'data-after-copy' } else { 'data-before-copy' })) }
        Mock New-Service { $order.Add('service'); [pscustomobject]@{ Name = $Name } }
        # Piano 055: verifica dopo la creazione coerente (la creazione vera è simulata).
        Mock Get-StationCreatedDirectoryProblem { $null }

        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -DataRoot $script:dataRoot -Confirm:$false

        $expected = $script:expectedAcl
        Should -Invoke New-StationProtectedDirectory -Times 1 -Exactly -ParameterFilter {
            $Path -eq $script:dataRoot -and $Security.AreAccessRulesProtected -and (Test-StationDirectoryAcl -Actual $Security -Expected $expected)
        }
        @($order) | Should -Be @('data-after-copy', 'service')
        Should -Invoke Set-Acl -Times 0 -Exactly -ParameterFilter { $LiteralPath -eq $script:dataRoot } -Because 'nessun Set-Acl dopo la creazione'
    }

    It 'criterio 3: <Case> → errore chiaro, nessuna modifica, nessun servizio' -ForEach @(
        @{ Case = 'radice reparse point'; Target = ''; Attributes = 'Directory, ReparsePoint'; Owner = 'S-1-5-18'; Expected = '*collegamento*rimuoverla a mano*' }
        @{ Case = 'radice creata dal cliente'; Target = ''; Attributes = 'Directory'; Owner = 'S-1-5-21-1000-2000-3000-1001'; Expected = '*creata da un altro utente*S-1-5-21-1000-2000-3000-1001*' }
        @{ Case = 'radice che è un file'; Target = ''; Attributes = 'Archive'; Owner = 'S-1-5-18'; Expected = '*non è una cartella*' }
        @{ Case = 'Agent reparse point'; Target = 'Agent'; Attributes = 'Directory, ReparsePoint'; Owner = 'S-1-5-18'; Expected = '*Agent*collegamento*' }
        @{ Case = 'Cache\media reparse point'; Target = 'Cache\media'; Attributes = 'Directory, ReparsePoint'; Owner = 'S-1-5-18'; Expected = '*media*collegamento*' }
        @{ Case = 'Cache creata dal cliente'; Target = 'Cache'; Attributes = 'Directory'; Owner = 'S-1-5-21-1000-2000-3000-1001'; Expected = '*Cache*altro utente*' }
    ) {
        $target = if ($Target) { Join-Path $script:dataRoot $Target } else { $script:dataRoot }
        $parents = @($script:dataRoot, (Join-Path $script:dataRoot 'Cache')) | Where-Object { $_ -ne $target -and $target.StartsWith($_ + [System.IO.Path]::DirectorySeparatorChar) }
        $parentList = @($parents)
        $attributes = [System.IO.FileAttributes]$Attributes
        $ownerSid = $Owner
        Mock Get-StationPathAttribute { $attributes } -ParameterFilter { $Path -eq $target }
        Mock Get-StationPathAttribute { [System.IO.FileAttributes]::Directory } -ParameterFilter { $parentList -contains $Path }
        Mock Get-Acl { Get-TestDirectorySecurity -OwnerSid $ownerSid } -ParameterFilter { $LiteralPath -eq $target }
        Mock Get-Acl { Get-TestDirectorySecurity -OwnerSid 'S-1-5-18' } -ParameterFilter { $parentList -contains $LiteralPath }
        Mock Copy-Item {}

        { & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -DataRoot $script:dataRoot -Start -Confirm:$false } |
            Should -Throw -ExpectedMessage $Expected
        Should -Invoke Copy-Item -Times 0 -Exactly -Because 'la verifica avviene prima di qualunque modifica'
        Should -Invoke New-StationProtectedDirectory -Times 0 -Exactly
        Should -Invoke Set-Acl -Times 0 -Exactly
        Should -Invoke New-Service -Times 0 -Exactly
        Should -Invoke Start-Service -Times 0 -Exactly
        Test-Path -LiteralPath $script:root | Should -BeFalse
    }

    It 'criterio 3: Initialize-StationDataRoot ricontrolla subito prima di agire (collegamento comparso dopo le verifiche)' {
        $dataRoot = $script:dataRoot
        Mock Get-StationPathAttribute { [System.IO.FileAttributes]'Directory, ReparsePoint' } -ParameterFilter { $Path -eq $dataRoot }

        { Initialize-StationDataRoot -Path $dataRoot -FullControlSids @('S-1-5-18', 'S-1-5-32-544') -ClientSid $script:clientSid `
                -CreationOwnerSid 'S-1-5-32-544' -TrustedOwnerSids @('S-1-5-18', 'S-1-5-32-544') -Confirm:$false } |
            Should -Throw -ExpectedMessage '*collegamento*'
        Should -Invoke New-StationProtectedDirectory -Times 0 -Exactly
        Should -Invoke Set-Acl -Times 0 -Exactly
    }

    It 'criterio 4: radice presente con <Case> → Set-Acl invocato <Times> volte' -ForEach @(
        @{ Case = 'ACL già attesa (proprietario SYSTEM)'; Owner = 'S-1-5-18'; WithUsers = $false; Times = 0 }
        @{ Case = 'ACL già attesa (proprietario Administrators)'; Owner = 'S-1-5-32-544'; WithUsers = $false; Times = 0 }
        @{ Case = 'Users in più'; Owner = 'S-1-5-18'; WithUsers = $true; Times = 1 }
    ) {
        $dataRoot = $script:dataRoot
        $ownerSid = $Owner
        $users = $WithUsers
        Mock Get-StationPathAttribute { [System.IO.FileAttributes]::Directory } -ParameterFilter { $Path -eq $dataRoot }
        Mock Get-Acl { Get-TestDirectorySecurity -OwnerSid $ownerSid -WithUsers:$users } -ParameterFilter { $LiteralPath -eq $dataRoot }

        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -DataRoot $script:dataRoot -Confirm:$false

        $expected = $script:expectedAcl
        Should -Invoke Set-Acl -Times $Times -Exactly -ParameterFilter { $LiteralPath -eq $dataRoot }
        if ($Times -gt 0) {
            Should -Invoke Set-Acl -Times 1 -Exactly -ParameterFilter { $LiteralPath -eq $dataRoot -and (Test-StationDirectoryAcl -Actual $AclObject -Expected $expected) }
        }
        Should -Invoke New-StationProtectedDirectory -Times 0 -Exactly
        Should -Invoke New-Service -Times 1 -Exactly
    }
}

Describe 'NF-09 -DataRoot non valido (piano 053, criterio 5)' {
    BeforeEach {
        Initialize-InstallMock
        Mock Copy-Item {}
        $script:package = New-TestStationPackage -Path (Join-Path $TestDrive "pkg-$([guid]::NewGuid().ToString('N'))")
        $script:root = Join-Path $TestDrive "install-$([guid]::NewGuid().ToString('N'))"
    }

    It 'rifiuta -DataRoot <Case> prima di qualunque modifica' -ForEach @(
        @{ Case = 'relativo'; DataRoot = 'relativo\x'; Expected = '*-DataRoot*assoluto*' }
        @{ Case = 'radice di unità'; DataRoot = [System.IO.Path]::GetPathRoot([Environment]::SystemDirectory); Expected = '*-DataRoot*sistema*' }
        @{ Case = 'uguale a ProgramData'; DataRoot = [Environment]::GetFolderPath([Environment+SpecialFolder]::CommonApplicationData); Expected = '*-DataRoot*sistema*' }
        @{ Case = 'diverso dalla radice di Agent:DataDirectory del pacchetto'; DataRoot = 'TESTDRIVE'; Expected = '*-DataRoot*Agent:DataDirectory*' }
    ) {
        $value = if ($DataRoot -eq 'TESTDRIVE') { Join-Path $TestDrive 'altra-radice' } else { $DataRoot }

        { & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -DataRoot $value -Confirm:$false } |
            Should -Throw -ExpectedMessage $Expected
        Should -Invoke Copy-Item -Times 0 -Exactly
        Should -Invoke Set-Acl -Times 0 -Exactly
        Should -Invoke New-Service -Times 0 -Exactly
        Should -Invoke Initialize-StationDataRoot -Times 0 -Exactly
        Test-Path -LiteralPath $script:root | Should -BeFalse
    }

    It 'rifiuta un pacchetto senza Agent:DataDirectory' {
        $package = New-TestStationPackage -Path (Join-Path $TestDrive "pkg-nodata-$([guid]::NewGuid().ToString('N'))") -DataDirectory ''

        { & $script:installScript -PackagePath $package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false } |
            Should -Throw -ExpectedMessage '*Agent:DataDirectory mancante*'
        Should -Invoke Copy-Item -Times 0 -Exactly
        Should -Invoke New-Service -Times 0 -Exactly
    }
}

Describe 'SC-07 data root: descrittore con proprietario esplicito (piano 055, criterio 2)' {
    BeforeAll {
        $script:clientSid = 'S-1-5-21-1000-2000-3000-1001'
        $script:fullControlSids = @('S-1-5-18', 'S-1-5-32-544')
    }

    It 'New-StationDataRootSecurity -OwnerSid S-1-5-32-544: proprietario Administrators, stesse voci di accesso' {
        $withOwner = New-StationDataRootSecurity -FullControlSids $script:fullControlSids -ClientSid $script:clientSid -OwnerSid 'S-1-5-32-544'
        $withoutOwner = New-StationDataRootSecurity -FullControlSids $script:fullControlSids -ClientSid $script:clientSid
        $sidType = [System.Security.Principal.SecurityIdentifier]

        $withOwner.GetOwner($sidType).Value | Should -Be 'S-1-5-32-544'
        $withOwner.AreAccessRulesProtected | Should -BeTrue
        $left = @(Get-StationAclKey -Rules @($withOwner.GetAccessRules($true, $true, $sidType)))
        $right = @(Get-StationAclKey -Rules @($withoutOwner.GetAccessRules($true, $true, $sidType)))
        ($left -join "`n") | Should -BeExactly ($right -join "`n")
        $withoutOwner.GetOwner($sidType) | Should -BeNullOrEmpty -Because 'senza -OwnerSid il descrittore non ha proprietario'
    }

    It 'UnderdomeStation.psd1: CreationOwnerSid è Administrators ed è fra i proprietari fidati' {
        $settings = Import-PowerShellDataFile -LiteralPath (Join-Path (Get-StationScriptFolder) 'UnderdomeStation.psd1')
        $settings.DataRoot.CreationOwnerSid | Should -Be 'S-1-5-32-544'
        $settings.DataRoot.TrustedOwnerSids | Should -Contain $settings.DataRoot.CreationOwnerSid
    }
}

Describe 'SC-01 data root owner e verifica dopo la creazione (piano 055, criteri 1-4)' {
    BeforeEach {
        Initialize-InstallMock -RealDataRoot
        $script:id = [guid]::NewGuid().ToString('N')
        $script:dataRoot = Join-Path $TestDrive "data-$script:id"
        $script:package = New-TestStationPackage -Path (Join-Path $TestDrive "pkg-$script:id") `
            -DataDirectory (Join-Path $script:dataRoot 'Agent') -CacheDirectory (Join-Path $script:dataRoot 'Cache')
        $script:root = Join-Path $TestDrive "install-$script:id"
        $script:agentExe = Join-Path (Join-Path $script:root 'Agent') 'Underdome.Agent.exe'
        $script:clientSid = 'S-1-5-21-1000-2000-3000-1001'
        $script:expectedAcl = New-StationDataRootSecurity -FullControlSids @('S-1-5-18', 'S-1-5-32-544') -ClientSid $script:clientSid
        # Stato della radice simulata: assente fino a New-StationProtectedDirectory, poi come indicato dal test. Variabile
        # locale (BeforeEach e It condividono l'ambito): dentro i Mock $script: indicherebbe l'ambito dello script installato.
        $rootState = @{
            Created    = $false
            Attributes = [System.IO.FileAttributes]::Directory
            Owner      = 'S-1-5-32-544'
            WithUsers  = $false
            DataRoot   = $script:dataRoot
            AgentExe   = $script:agentExe
            Events     = [System.Collections.Generic.List[string]]::new()
        }

        function Get-TestDirectorySecurity {
            param([string]$OwnerSid, [switch]$WithUsers)
            $security = New-StationDataRootSecurity -FullControlSids @('S-1-5-18', 'S-1-5-32-544') -ClientSid 'S-1-5-21-1000-2000-3000-1001'
            if ($WithUsers) {
                $security.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
                        [System.Security.Principal.SecurityIdentifier]::new('S-1-5-32-545'), 'ReadAndExecute', 'ContainerInherit, ObjectInherit', 'None', 'Allow'))
            }
            $security.SetOwner([System.Security.Principal.SecurityIdentifier]::new($OwnerSid))
            $security
        }

        Mock New-StationProtectedDirectory {
            $rootState.Created = $true
            $rootState.Events.Add($(if (Test-Path -LiteralPath $rootState.AgentExe) { 'data-after-copy' } else { 'data-before-copy' }))
        }
        Mock New-Service { $rootState.Events.Add('service'); [pscustomobject]@{ Name = $Name } }
        Mock Get-StationPathAttribute { if ($rootState.Created) { $rootState.Attributes } else { $null } } -ParameterFilter { $Path -eq $rootState.DataRoot }
        Mock Get-Acl { Get-TestDirectorySecurity -OwnerSid $rootState.Owner -WithUsers:$rootState.WithUsers } -ParameterFilter { $LiteralPath -eq $rootState.DataRoot }
    }

    It 'criterio 1: con -WhatIf nessuna creazione, nessun Set-Acl, nessun servizio e nessuna verifica dopo la creazione' {
        Mock Copy-Item {}
        Mock Set-Content {}
        Mock Get-StationCreatedDirectoryProblem { $null }

        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -DataRoot $script:dataRoot -Start -WhatIf

        Should -Invoke New-StationProtectedDirectory -Times 0 -Exactly
        Should -Invoke Get-StationCreatedDirectoryProblem -Times 0 -Exactly
        Should -Invoke Set-Acl -Times 0 -Exactly
        Should -Invoke New-Service -Times 0 -Exactly
        Should -Invoke Start-Service -Times 0 -Exactly
    }

    It 'criterio 2: radice assente → una sola creazione con proprietario S-1-5-32-544 e le voci del 053, nessun Set-Acl' {
        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -DataRoot $script:dataRoot -Confirm:$false

        $expected = $script:expectedAcl
        Should -Invoke New-StationProtectedDirectory -Times 1 -Exactly
        Should -Invoke New-StationProtectedDirectory -Times 1 -Exactly -ParameterFilter {
            $Path -eq $script:dataRoot -and
            $Security.GetOwner([System.Security.Principal.SecurityIdentifier]).Value -eq 'S-1-5-32-544' -and
            (Test-StationDirectoryAcl -Actual $Security -Expected $expected)
        }
        Should -Invoke Set-Acl -Times 0 -Exactly -ParameterFilter { $LiteralPath -eq $script:dataRoot }
    }

    It 'criterio 3: creazione riuscita e verifiche coerenti → nessun errore, ordine copia → radice → servizio' {
        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -DataRoot $script:dataRoot -Start -Confirm:$false

        @($rootState.Events) | Should -Be @('data-after-copy', 'service')
        Should -Invoke Start-Service -Times 1 -Exactly
    }

    It 'criterio 3: dopo la creazione <Case> → changed-during-create, nessun Set-Acl, nessun servizio' -ForEach @(
        @{ Case = 'collegamento'; Attributes = 'Directory, ReparsePoint'; Owner = 'S-1-5-32-544'; WithUsers = $false; Reason = '*motivo: collegamento*' }
        @{ Case = 'un file al posto della cartella'; Attributes = 'Archive'; Owner = 'S-1-5-32-544'; WithUsers = $false; Reason = '*motivo: non è una cartella*' }
        @{ Case = 'proprietario utente'; Attributes = 'Directory'; Owner = 'S-1-5-21-1000-2000-3000-1001'; WithUsers = $false; Reason = '*motivo: proprietario*S-1-5-21-1000-2000-3000-1001*' }
        @{ Case = 'proprietario SYSTEM (fidato ma diverso da CreationOwnerSid)'; Attributes = 'Directory'; Owner = 'S-1-5-18'; WithUsers = $false; Reason = '*motivo: proprietario*S-1-5-18*' }
        @{ Case = 'ACL con Users in più'; Attributes = 'Directory'; Owner = 'S-1-5-32-544'; WithUsers = $true; Reason = '*motivo: ACL*' }
    ) {
        $rootState.Attributes = [System.IO.FileAttributes]$Attributes
        $rootState.Owner = $Owner
        $rootState.WithUsers = $WithUsers

        $thrown = { & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -DataRoot $script:dataRoot -Start -Confirm:$false } |
            Should -Throw -PassThru
        $message = $thrown.Exception.Message
        $message | Should -BeLike "*La radice dei dati '$($script:dataRoot)' è cambiata durante la creazione (changed-during-create*"
        $message | Should -BeLike $Reason
        $message | Should -BeLike '*rimuoverla a mano*Servizio non creato.'
        Should -Invoke New-StationProtectedDirectory -Times 1 -Exactly
        Should -Invoke Set-Acl -Times 0 -Exactly -ParameterFilter { $LiteralPath -eq $script:dataRoot }
        Should -Invoke New-Service -Times 0 -Exactly
        Should -Invoke Set-Service -Times 0 -Exactly
        Should -Invoke Start-Service -Times 0 -Exactly
        Should -Invoke sc.exe -Times 0 -Exactly
    }

    It 'criterio 3: Get-StationCreatedDirectoryProblem con la cartella sparita dopo la creazione → motivo' {
        Mock Get-StationPathAttribute { $null } -ParameterFilter { $Path -eq $script:dataRoot }

        Get-StationCreatedDirectoryProblem -Path $script:dataRoot -Expected $script:expectedAcl -CreationOwnerSid 'S-1-5-32-544' -TrustedOwnerSids @('S-1-5-18', 'S-1-5-32-544') |
            Should -Be 'cartella assente'
    }

    It 'criterio 4: radice esistente con proprietario SYSTEM e ACL attesa → nessuna modifica; ACL diversa → Set-Acl senza proprietario' {
        $rootState.Created = $true
        $rootState.Owner = 'S-1-5-18'

        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -DataRoot $script:dataRoot -Confirm:$false
        Should -Invoke Set-Acl -Times 0 -Exactly -ParameterFilter { $LiteralPath -eq $script:dataRoot }

        $rootState.WithUsers = $true
        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -DataRoot $script:dataRoot -Confirm:$false

        $expected = $script:expectedAcl
        Should -Invoke Set-Acl -Times 1 -Exactly -ParameterFilter {
            $LiteralPath -eq $script:dataRoot -and
            $null -eq $AclObject.GetOwner([System.Security.Principal.SecurityIdentifier]) -and
            (Test-StationDirectoryAcl -Actual $AclObject -Expected $expected)
        }
        Should -Invoke New-StationProtectedDirectory -Times 0 -Exactly
    }
}

Describe 'NF-09 / Q94 -DataRoot direttamente in ProgramData e CacheDirectory coerente (piano 055, criterio 5)' {
    BeforeEach {
        Initialize-InstallMock
        Mock Copy-Item {}
        $script:root = Join-Path $TestDrive "install-$([guid]::NewGuid().ToString('N'))"
        $script:programData = [Environment]::GetFolderPath([Environment+SpecialFolder]::CommonApplicationData)
    }

    It '-DataRoot <Case> → <Outcome>' -ForEach @(
        @{ Case = 'su un altra unità (Dati\Underdome)'; Kind = 'OtherDrive'; Outcome = 'errore' }
        @{ Case = 'annidata in ProgramData (X\Underdome)'; Kind = 'Nested'; Outcome = 'errore' }
        @{ Case = 'direttamente in ProgramData'; Kind = 'Direct'; Outcome = 'valida' }
    ) {
        $dataRoot = switch ($Kind) {
            'OtherDrive' { $(if ($script:programData.StartsWith('D', [System.StringComparison]::OrdinalIgnoreCase)) { 'E:\Dati\Underdome' } else { 'D:\Dati\Underdome' }) }
            'Nested' { Join-Path (Join-Path $script:programData 'X') 'Underdome' }
            'Direct' { Join-Path $env:ProgramData 'Underdome' }
        }
        $package = New-TestStationPackage -Path (Join-Path $TestDrive "pkg-$([guid]::NewGuid().ToString('N'))") `
            -DataDirectory (Join-Path $dataRoot 'Agent') -CacheDirectory (Join-Path $dataRoot 'Cache')

        if ($Outcome -eq 'errore') {
            { & $script:installScript -PackagePath $package -ClientUserName 'Cliente' -InstallRoot $script:root -DataRoot $dataRoot -Confirm:$false } |
                Should -Throw -ExpectedMessage '*-DataRoot deve stare direttamente in ProgramData*come richiede l''agente*'
            Should -Invoke Copy-Item -Times 0 -Exactly
            Should -Invoke Set-Acl -Times 0 -Exactly
            Should -Invoke Initialize-StationDataRoot -Times 0 -Exactly
            Should -Invoke New-Service -Times 0 -Exactly
            Test-Path -LiteralPath $script:root | Should -BeFalse
        }
        else {
            # Con la copia simulata la cartella Agent non esiste: anche la scrittura dei file è simulata.
            Mock Set-Content {}
            & $script:installScript -PackagePath $package -ClientUserName 'Cliente' -InstallRoot $script:root -DataRoot $dataRoot -Confirm:$false
            Should -Invoke Initialize-StationDataRoot -Times 1 -Exactly
            Should -Invoke New-Service -Times 1 -Exactly
        }
    }

    It 'Agent:CacheDirectory <Case> → errore prima di ogni modifica' -ForEach @(
        @{ Case = 'uguale a DataDirectory'; Cache = 'Agent'; Expected = '*CacheDirectory deve essere diversa*' }
        @{ Case = 'dentro DataDirectory'; Cache = 'Agent\Cache'; Expected = '*una dentro l''altra*' }
        @{ Case = 'che contiene DataDirectory'; Cache = 'PARENT'; Expected = '*una dentro l''altra*' }
        @{ Case = 'in un altra radice'; Cache = 'OTHER'; Expected = '*CacheDirectory*deve stare nella radice dei dati*' }
    ) {
        $dataRoot = Join-Path $env:ProgramData 'Underdome'
        $dataDirectory = Join-Path $dataRoot 'Agent'
        $cache = switch ($Cache) {
            'PARENT' { $dataRoot }
            'OTHER' { Join-Path (Join-Path $env:ProgramData 'Altro') 'Cache' }
            default { Join-Path $dataRoot $Cache }
        }
        $package = New-TestStationPackage -Path (Join-Path $TestDrive "pkg-$([guid]::NewGuid().ToString('N'))") -DataDirectory $dataDirectory -CacheDirectory $cache

        { & $script:installScript -PackagePath $package -ClientUserName 'Cliente' -InstallRoot $script:root -DataRoot $dataRoot -Confirm:$false } |
            Should -Throw -ExpectedMessage $Expected
        Should -Invoke Copy-Item -Times 0 -Exactly
        Should -Invoke Initialize-StationDataRoot -Times 0 -Exactly
        Should -Invoke New-Service -Times 0 -Exactly
    }

    It 'Assert-SafeDataRoot: confronto senza maiuscole e senza separatore finale; ProgramData vuota → errore' {
        $programData = $script:programData
        $data = Join-Path $programData 'Underdome'
        $agent = Join-Path $data 'Agent'
        $cacheDir = Join-Path $data 'Cache'

        Assert-SafeDataRoot -Path ($data.ToUpperInvariant() + '\') -PackageDataDirectory $agent -PackageCacheDirectory $cacheDir -ProgramDataFolder ($programData.ToLowerInvariant() + '\') |
            Should -Be $data.ToUpperInvariant()
        { Assert-SafeDataRoot -Path $data -PackageDataDirectory $agent -PackageCacheDirectory $cacheDir -ProgramDataFolder '' } |
            Should -Throw -ExpectedMessage '*direttamente in ProgramData*'
    }
}

Describe 'NF-08 / AG-06: segnaposto SessionHost nel pacchetto e nell installazione (piano 072, criterio 12)' -Tag 'NF-08' {
    BeforeEach {
        Initialize-InstallMock
        $script:package = New-TestStationPackage -Path (Join-Path $TestDrive "pkg-$([guid]::NewGuid().ToString('N'))")
        $script:root = Join-Path $TestDrive "install-$([guid]::NewGuid().ToString('N'))"
    }

    It 'UnderdomeStation.psd1 dichiara il componente SessionHost e il suo eseguibile' {
        $settings = Import-PowerShellDataFile -LiteralPath (Join-Path (Get-StationScriptFolder) 'UnderdomeStation.psd1')
        $settings.Components.SessionHost | Should -Be 'SessionHost'
        $settings.SessionHostExecutable | Should -Be 'Underdome.SessionHost.exe'
    }

    It 'un pacchetto senza Underdome.SessionHost.exe è incompleto: nessuna copia, nessun servizio' {
        Mock Copy-Item {}
        Remove-Item -LiteralPath (Join-Path $script:package 'SessionHost/Underdome.SessionHost.exe')

        { & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false } |
            Should -Throw -ExpectedMessage '*Pacchetto incompleto*Underdome.SessionHost.exe*'
        Should -Invoke Copy-Item -Times 0 -Exactly
        Should -Invoke New-Service -Times 0 -Exactly
        Should -Invoke Set-Acl -Times 0 -Exactly
    }

    It 'copia SessionHost in -InstallRoot e applica l ACL Users RX ereditata dalla cartella d installazione' {
        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -Confirm:$false

        Join-Path $script:root 'SessionHost/Underdome.SessionHost.exe' | Should -Exist
        # L'ACL si applica una volta alla radice, con ereditarietà verso file e sottocartelle (SessionHost compresa),
        # come per la shell.
        Should -Invoke Set-Acl -Times 1 -Exactly -ParameterFilter {
            $rules = @($AclObject.GetAccessRules($true, $false, [System.Security.Principal.SecurityIdentifier]))
            $users = @($rules | Where-Object { $_.IdentityReference.Value -eq 'S-1-5-32-545' })
            $LiteralPath -eq $script:root -and $AclObject.AreAccessRulesProtected -and $users.Count -eq 1 -and
            $users[0].InheritanceFlags -eq ([System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit') -and
            ([int]$users[0].FileSystemRights -band [int][System.Security.AccessControl.FileSystemRights]::WriteData) -eq 0
        }
    }

    It 'con -WhatIf non copia il segnaposto' {
        & $script:installScript -PackagePath $script:package -ClientUserName 'Cliente' -InstallRoot $script:root -WhatIf

        Join-Path $script:root 'SessionHost' | Should -Not -Exist
    }
}
