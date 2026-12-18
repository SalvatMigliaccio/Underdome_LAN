#Requires -Version 7.4
# Test Pester QA (verifica indipendente dei piani 052 e 053): coerenza fra l'ACL della radice dei dati scritta da
# Install-UnderdomeStation.ps1 e quella dell'agente (ProtectedDirectories.TraversableAcl).
# REGOLA 6 di CLAUDE.md: nessuno script eseguito; si caricano solo le definizioni delle funzioni dall'AST e si
# lavora su oggetti DirectorySecurity in memoria. Nessuna cartella, ACL o servizio toccati.

BeforeAll {
    . (Join-Path -Path $PSScriptRoot -ChildPath 'StationTestSupport.ps1')
    $script:installScript = Join-Path -Path (Get-StationScriptFolder) -ChildPath 'Install-UnderdomeStation.ps1'
    . ([scriptblock]::Create((Get-StationFunctionDefinition -Path $script:installScript)))

    # Stesso SID e stesse voci del test xUnit gemello QaDataRootAclCoherenceTests (tests/Underdome.Agent.Tests/Storage).
    $script:clientSid = 'S-1-5-21-1000-2000-3000-1001'
    $script:agentSddl = "D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;;0x1200a9;;;$($script:clientSid))"
    $script:settings = Import-PowerShellDataFile -LiteralPath (Join-Path -Path (Get-StationScriptFolder) -ChildPath 'UnderdomeStation.psd1')
}

Describe 'SC-01 / SC-07 QA: radice dei dati, ACL dello script uguale a quella dell agente (piani 052 e 053)' {
    It 'una radice con l ACL scritta dall agente risulta già attesa per lo script (nessun Set-Acl alla reinstallazione)' {
        $fromAgent = [System.Security.AccessControl.DirectorySecurity]::new()
        $fromAgent.SetSecurityDescriptorSddlForm($script:agentSddl, [System.Security.AccessControl.AccessControlSections]::Access)
        $expected = New-StationDataRootSecurity -FullControlSids $script:settings.DataRoot.FullControlSids -ClientSid $script:clientSid

        Test-StationDirectoryAcl -Actual $fromAgent -Expected $expected | Should -BeTrue
    }

    It 'le costanti di UnderdomeStation.psd1 producono le stesse voci di TraversableAcl (SY e BA completo ereditato, cliente RX)' {
        $acl = New-StationDataRootSecurity -FullControlSids $script:settings.DataRoot.FullControlSids -ClientSid $script:clientSid
        $sddl = $acl.GetSecurityDescriptorSddlForm([System.Security.AccessControl.AccessControlSections]::Access)
        $actual = @([regex]::Matches($sddl, '\([^)]*\)') | ForEach-Object { $_.Value } | Sort-Object)
        $wanted = @([regex]::Matches($script:agentSddl, '\([^)]*\)') | ForEach-Object { $_.Value } | Sort-Object)
        $sddl | Should -Match '^D:P'
        $actual | Should -Be $wanted
    }

    It 'proprietari ammessi uguali a quelli dell agente: solo SYSTEM e Administrators' {
        @($script:settings.DataRoot.TrustedOwnerSids | Sort-Object) | Should -Be @('S-1-5-18', 'S-1-5-32-544')
    }

    It 'una radice con la sola voce del cliente mancante (agente senza utente cliente risolto) non è uguale: lo script la riallinea' {
        $withoutClient = [System.Security.AccessControl.DirectorySecurity]::new()
        $withoutClient.SetSecurityDescriptorSddlForm('D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)', [System.Security.AccessControl.AccessControlSections]::Access)
        $expected = New-StationDataRootSecurity -FullControlSids $script:settings.DataRoot.FullControlSids -ClientSid $script:clientSid

        Test-StationDirectoryAcl -Actual $withoutClient -Expected $expected | Should -BeFalse
    }
}

Describe 'NF-09 / SC-01 QA 054/055: stesse regole sulla radice e su CacheDirectory dell agente' {
    # Tabella identica a RootCases di QaOwnerAndRootRulesCoherenceTests (tests/Underdome.Agent.Tests/Storage): ogni riga deve
    # dare lo stesso esito in Assert-SafeDataRoot e in AgentOptionsValidator.CheckDataRoot. Solo testo dei percorsi
    # (ProgramData finta 'C:\QaPD'): nessuna cartella letta o creata.
    It 'Data <Data>, Cache <Cache>, ProgramData <ProgramData> → valida: <Valid>' -ForEach @(
        @{ Data = 'C:\QaPD\Underdome\Agent'; Cache = 'C:\QaPD\Underdome\Cache'; ProgramData = 'C:\QaPD'; Valid = $true }
        @{ Data = 'C:\QaPD\AltroNome\Agent'; Cache = 'C:\QaPD\AltroNome\Cache'; ProgramData = 'C:\QaPD'; Valid = $true }
        @{ Data = 'c:\qapd\underdome\Agent'; Cache = 'C:\QAPD\UNDERDOME\Cache'; ProgramData = 'C:\QaPD\'; Valid = $true }
        @{ Data = 'D:\Dati\Underdome\Agent'; Cache = 'D:\Dati\Underdome\Cache'; ProgramData = 'C:\QaPD'; Valid = $false }
        @{ Data = 'C:\QaPD\X\Underdome\Agent'; Cache = 'C:\QaPD\X\Underdome\Cache'; ProgramData = 'C:\QaPD'; Valid = $false }
        @{ Data = 'C:\QaPD\Agent'; Cache = 'C:\QaPD\Cache'; ProgramData = 'C:\QaPD'; Valid = $false }
        @{ Data = 'C:\QaPD\Underdome\Agent'; Cache = 'C:\QaPD\Underdome\Agent'; ProgramData = 'C:\QaPD'; Valid = $false }
        @{ Data = 'C:\QaPD\Underdome\Agent'; Cache = 'C:\QaPD\Underdome\Agent\Cache'; ProgramData = 'C:\QaPD'; Valid = $false }
        @{ Data = 'C:\QaPD\Underdome\Cache\Agent'; Cache = 'C:\QaPD\Underdome\Cache'; ProgramData = 'C:\QaPD'; Valid = $false }
        @{ Data = 'C:\QaPD\Underdome\Agent'; Cache = 'C:\QaPD\Altro\Cache'; ProgramData = 'C:\QaPD'; Valid = $false }
        @{ Data = 'C:\QaPD\Underdome\Agent'; Cache = 'C:\QaPD\Underdome\Cache'; ProgramData = ''; Valid = $false }
    ) {
        # Lo script richiede -DataRoot uguale al padre di Agent:DataDirectory: si passa proprio quello.
        $dataRoot = [System.IO.Path]::GetDirectoryName($Data)
        $call = { Assert-SafeDataRoot -Path $dataRoot -PackageDataDirectory $Data -PackageCacheDirectory $Cache -ProgramDataFolder $ProgramData }
        if ($Valid) {
            $call | Should -Not -Throw
        }
        else {
            $call | Should -Throw
        }
    }

    It 'CreationOwnerSid (Administrators) è fra i proprietari che l agente accetta (SYSTEM, Administrators)' {
        $script:settings.DataRoot.CreationOwnerSid | Should -Be 'S-1-5-32-544'
        $script:settings.DataRoot.TrustedOwnerSids | Should -Contain $script:settings.DataRoot.CreationOwnerSid
    }
}
