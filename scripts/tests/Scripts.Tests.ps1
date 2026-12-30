#Requires -Version 7.4
# Test Pester (>= 6.0) degli script del repository (piano 004).
# Lavorano solo con l'AST, la lettura dei file o Mock: non eseguono build, test o processi di sviluppo.

BeforeDiscovery {
    $script:repoScripts = @(
        Get-ChildItem -Path (Join-Path $PSScriptRoot '..') -Filter '*.ps1' -File |
            Sort-Object -Property Name |
            ForEach-Object { @{ Name = $_.Name; Path = $_.FullName } }
    )
}

BeforeAll {
    function Get-TestScriptsFolder {
        (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
    }

    function Get-TestScriptAst {
        param([Parameter(Mandatory)][string]$Path)
        $tokens = $null
        $parseErrors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$tokens, [ref]$parseErrors)
        if (@($parseErrors).Count -gt 0) {
            throw "Errori di sintassi in ${Path}: $(@($parseErrors | ForEach-Object { $_.Message }) -join '; ')"
        }
        $ast
    }

    function Test-AstHasCommand {
        param(
            [Parameter(Mandatory)][System.Management.Automation.Language.Ast]$Ast,
            [Parameter(Mandatory)][string]$CommandName,
            [Parameter(Mandatory)][string]$ArgumentsPattern
        )
        # Filtro con foreach e non dentro il predicato di FindAll: PSReviewUnusedParameter
        # non vede l'uso dei parametri nei blocchi annidati.
        $commands = $Ast.FindAll({
                param($node)
                $node -is [System.Management.Automation.Language.CommandAst]
            }, $true)
        foreach ($command in $commands) {
            if ($command.GetCommandName() -eq $CommandName -and $command.Extent.Text -match $ArgumentsPattern) {
                return $true
            }
        }
        $false
    }
}

Describe 'D-03 convenzioni degli script del repository' -ForEach $script:repoScripts {
    It '<Name> non ha errori di sintassi' {
        { Get-TestScriptAst -Path $Path } | Should -Not -Throw
    }

    It '<Name> dichiara #Requires -Version 7 o successiva' {
        $ast = Get-TestScriptAst -Path $Path
        $ast.ScriptRequirements | Should -Not -BeNullOrEmpty
        $ast.ScriptRequirements.RequiredPSVersion.Major | Should -BeGreaterOrEqual 7
    }

    It '<Name> imposta Set-StrictMode -Version Latest' {
        $ast = Get-TestScriptAst -Path $Path
        Test-AstHasCommand -Ast $ast -CommandName 'Set-StrictMode' -ArgumentsPattern '-Version\s+Latest' |
            Should -BeTrue
    }

    It "<Name> imposta `$ErrorActionPreference = 'Stop'" {
        Get-Content -LiteralPath $Path -Raw |
            Should -Match "(?m)^\s*\`$ErrorActionPreference\s*=\s*'Stop'"
    }

    It '<Name> dichiara [CmdletBinding(...)]' {
        $ast = Get-TestScriptAst -Path $Path
        $ast.ParamBlock | Should -Not -BeNullOrEmpty
        @($ast.ParamBlock.Attributes.TypeName.Name) | Should -Contain 'CmdletBinding'
    }
}

Describe 'D-03 Invoke-Native' {
    BeforeAll {
        . (Join-Path (Get-TestScriptsFolder) 'common.ps1')
        Mock Write-Host {}
    }

    It 'lancia un eccezione che cita il passo e il codice di uscita 3' {
        { Invoke-Native -Step 'passo di prova' -ScriptBlock { pwsh -NoProfile -Command 'exit 3' } } |
            Should -Throw -ExpectedMessage "*passo di prova*3*"
    }

    It 'non lancia con codice di uscita 0' {
        { Invoke-Native -Step 'passo riuscito' -ScriptBlock { pwsh -NoProfile -Command 'exit 0' } } |
            Should -Not -Throw
    }
}

Describe 'D-03 Assert-Tool e moduli richiesti (prerequisiti, senza installare nulla)' {
    BeforeAll {
        . (Join-Path (Get-TestScriptsFolder) 'common.ps1')
    }

    It 'si ferma con un messaggio di installazione se node manca' {
        Mock Get-Command { } -ParameterFilter { $Name -contains 'node' }
        { Assert-Tool -Name node } | Should -Throw -ExpectedMessage '*node*Installa Node.js*nodejs.org*'
    }

    It 'si ferma se la versione di node è troppo vecchia' {
        Mock Get-Command { [pscustomobject]@{ Name = 'node.exe' } } -ParameterFilter { $Name -contains 'node' }
        Mock Get-ToolVersion { [version]'20.1.0' } -ParameterFilter { $Name -eq 'node' }
        { Assert-Tool -Name node -MinimumVersion ([version]'26.0') } |
            Should -Throw -ExpectedMessage '*troppo vecchio*20.1.0*26.0*'
    }

    It 'accetta una versione sufficiente' {
        Mock Get-Command { [pscustomobject]@{ Name = 'node.exe' } } -ParameterFilter { $Name -contains 'node' }
        Mock Get-ToolVersion { [version]'26.13.1' } -ParameterFilter { $Name -eq 'node' }
        { Assert-Tool -Name node -MinimumVersion ([version]'26.0') } | Should -Not -Throw
    }

    It 'si ferma se Pester è più vecchio della 6.0 (Q22)' {
        Mock Get-Module { [pscustomobject]@{ Name = 'Pester'; Version = [version]'5.7.1' } } -ParameterFilter { $Name -eq 'Pester' }
        { Assert-PesterVersion } | Should -Throw -ExpectedMessage '*Pester 5.7.1*6.0*Install-PSResource Pester*'
    }

    It 'si ferma se PSScriptAnalyzer manca e dice come installarlo (Q22)' {
        Mock Get-Module { } -ParameterFilter { $Name -eq 'PSScriptAnalyzer' }
        { Assert-ScriptAnalyzer } |
            Should -Throw -ExpectedMessage '*PSScriptAnalyzer*Install-PSResource PSScriptAnalyzer -Scope CurrentUser*'
    }
}

Describe 'Q22 impostazioni di PSScriptAnalyzer (tipi string[])' {
    BeforeAll {
        . (Join-Path (Get-TestScriptsFolder) 'common.ps1')
        $script:settingsPath = Join-Path (Get-TestScriptsFolder) 'PSScriptAnalyzerSettings.psd1'
    }

    It 'le impostazioni complete hanno ExcludeRules e Severity di tipo string[]' {
        $settings = Get-ScriptAnalyzerConfiguration -Path $script:settingsPath
        $settings['ExcludeRules'].GetType() | Should -Be ([string[]])
        $settings['Severity'].GetType() | Should -Be ([string[]])
        $settings['ExcludeRules'] | Should -Contain 'PSUseBOMForUnicodeEncodedFile'
        $settings['ExcludeRules'] | Should -Not -Contain 'PSAvoidUsingWriteHost'
        $settings['Severity'] | Should -Be @('Error', 'Warning')
    }

    It 'le impostazioni degli script di build aggiungono solo PSAvoidUsingWriteHost, sempre string[]' {
        $settings = Get-ScriptAnalyzerConfiguration -Path $script:settingsPath -AdditionalExcludeRules 'PSAvoidUsingWriteHost'
        $settings['ExcludeRules'].GetType() | Should -Be ([string[]])
        $settings['Severity'].GetType() | Should -Be ([string[]])
        @($settings['ExcludeRules'] | Sort-Object) |
            Should -Be @('PSAvoidUsingWriteHost', 'PSUseBOMForUnicodeEncodedFile')
    }

    It 'test.ps1 costruisce le impostazioni solo con Get-ScriptAnalyzerConfiguration' {
        $ast = Get-TestScriptAst -Path (Join-Path (Get-TestScriptsFolder) 'test.ps1')
        $calls = @($ast.FindAll({
                    param($node)
                    $node -is [System.Management.Automation.Language.CommandAst] -and
                    $node.GetCommandName() -eq 'Get-ScriptAnalyzerConfiguration'
                }, $true))
        $calls.Count | Should -Be 2
        Test-AstHasCommand -Ast $ast -CommandName 'Get-ScriptAnalyzerConfiguration' `
            -ArgumentsPattern "-AdditionalExcludeRules\s+'PSAvoidUsingWriteHost'$" | Should -BeTrue
        Test-AstHasCommand -Ast $ast -CommandName 'Import-PowerShellDataFile' `
            -ArgumentsPattern 'PSScriptAnalyzerSettings' | Should -BeFalse
    }

    It 'il modulo vero accetta le impostazioni senza errori di tipo' -Skip:(-not (Get-Module -Name PSScriptAnalyzer -ListAvailable)) {
        $settings = Get-ScriptAnalyzerConfiguration -Path $script:settingsPath -AdditionalExcludeRules 'PSAvoidUsingWriteHost'
        $sample = 'Write-Output "ok"'
        { Invoke-ScriptAnalyzer -ScriptDefinition $sample -Settings $settings -ErrorAction Stop } |
            Should -Not -Throw
    }
}

Describe 'D-03 dev.ps1' {
    BeforeAll {
        Mock Start-Process {}
        Mock Write-Host {}
    }

    It 'con -Only Panel -WhatIf non avvia alcun processo' {
        & (Join-Path (Get-TestScriptsFolder) 'dev.ps1') -Only Panel -WhatIf
        Should -Invoke Start-Process -Times 0 -Exactly
    }

    It 'con -Only Panel avvia solo il pannello' {
        & (Join-Path (Get-TestScriptsFolder) 'dev.ps1') -Only Panel
        Should -Invoke Start-Process -Times 1 -Exactly
        Should -Invoke Start-Process -Times 1 -Exactly -ParameterFilter {
            ($ArgumentList -join ' ') -match '@underdome/panel'
        }
    }

    It 'con -Only All avvia server, pannello e frontend della postazione' {
        & (Join-Path (Get-TestScriptsFolder) 'dev.ps1') -Only All
        Should -Invoke Start-Process -Times 3 -Exactly
        Should -Invoke Start-Process -Times 1 -Exactly -ParameterFilter { ($ArgumentList -join ' ') -match 'dotnet watch' }
        Should -Invoke Start-Process -Times 1 -Exactly -ParameterFilter { ($ArgumentList -join ' ') -match '@underdome/client-ui' }
    }
}

Describe 'Piano 028 dev.ps1 -Only PanelTest, -FakeAgents, -EnsureAdmin (D-03, NF-09, SC-14)' {
    # Verifica qa-engineer del piano 028. Tutti i processi, le richieste di rete e le letture da
    # console sono simulati con Mock: nessuna finestra, nessun server, nessun Read-Host reale.
    BeforeAll {
        # common.ps1 serve solo perche' Mock trovi Assert-Tool (dev.ps1 lo ricarica nel proprio ambito).
        . (Join-Path (Get-TestScriptsFolder) 'common.ps1')
        $script:devScript = Join-Path (Get-TestScriptsFolder) 'dev.ps1'
        $script:devContent = Get-Content -LiteralPath $script:devScript -Raw
        $script:devAst = Get-TestScriptAst -Path $script:devScript
        $repoRoot = Split-Path -Parent (Get-TestScriptsFolder)
        $settingsPath = Join-Path $repoRoot 'src/Underdome.Server/appsettings.Development.json'
        $script:devServerUrl = ([string](Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json).Kestrel.Endpoints.Https.Url).TrimEnd('/')
    }

    BeforeEach {
        Mock Start-Process {}
        Mock Write-Host {}
        Mock Read-Host { throw 'Read-Host non deve essere chiamato in questo test.' }
        Mock Invoke-WebRequest { throw 'Invoke-WebRequest non deve essere chiamato in questo test.' }
        Mock Start-Sleep {}
        # Nessuna compilazione reale: dotnet e' sempre simulato. Per Assert-Tool risponde a
        # '--version' come un SDK riuscito (codice 0); ogni altra chiamata (build) non fa nulla.
        Mock dotnet {
            if ($args -contains '--version') {
                Set-Variable -Name LASTEXITCODE -Value 0 -Scope Global
                '999.0.0'
            }
        }
    }

    Context 'criterio 1: -WhatIf non avvia processi, non usa la rete e non legge da console' {
        It 'dev.ps1 <Arguments> -WhatIf completa senza errori' -ForEach @(
            @{ Arguments = '(nessun parametro)'; Splat = @{} }
            @{ Arguments = '-Only PanelTest'; Splat = @{ Only = 'PanelTest' } }
            @{ Arguments = '-Only PanelTest -FakeAgents 1,2,7'; Splat = @{ Only = 'PanelTest'; FakeAgents = @(1, 2, 7) } }
            @{ Arguments = '-Only PanelTest -FakeAgents 1,7 -EnsureAdmin -NoAutoCleanup'; Splat = @{ Only = 'PanelTest'; FakeAgents = @(1, 7); EnsureAdmin = $true; NoAutoCleanup = $true } }
        ) {
            $splat = $Splat
            { & $script:devScript @splat -WhatIf } | Should -Not -Throw
            Should -Invoke Start-Process -Times 0 -Exactly
            Should -Invoke Read-Host -Times 0 -Exactly
            Should -Invoke Invoke-WebRequest -Times 0 -Exactly
            Should -Invoke dotnet -Times 0 -Exactly -ParameterFilter { $args -contains 'build' }
        }

        It '-WhatIf -FakeAgents mostra il comando FakeAgent pronto, con --code-env se il token manca (piani 028 e 033)' {
            # PC 7 ha gia' il token DPAPI, PC 1 no; gli altri Test-Path (configurazione, node_modules) rispondono $true.
            Mock Test-Path { [string]$LiteralPath -notlike '*station-1.dpapi' }
            Mock Assert-Tool {}

            & $script:devScript -Only PanelTest -FakeAgents 1, 7 -NoAutoCleanup -WhatIf

            Should -Invoke Write-Host -Times 1 -Exactly -ParameterFilter {
                $text = [string]$Object
                $text -match [regex]::Escape('[FakeAgent PC 1] comando: dotnet run --project tools/Underdome.FakeAgent --no-build --') -and
                $text -match [regex]::Escape("--server '$script:devServerUrl'") -and
                $text -match "--mac '02-00-00-00-00-01'" -and
                $text -match "--token-file '[^']*[\\/]Underdome[\\/]FakeAgent\.Dev[\\/]station-1\.dpapi'" -and
                $text -match [regex]::Escape('--code-env UNDERDOME_FAKEAGENT_ENROLLMENT_CODE') -and
                $text -notmatch '--code ' -and
                $text -match '--no-auto-cleanup'
            }
            Should -Invoke Write-Host -Times 1 -Exactly -ParameterFilter {
                ([string]$Object) -match 'FakeAgent PC 1\] token assente.*admin enrollment-code --station 1.*variabile d''ambiente UNDERDOME_FAKEAGENT_ENROLLMENT_CODE'
            }
            Should -Invoke Write-Host -Times 1 -Exactly -ParameterFilter {
                $text = [string]$Object
                $text -match [regex]::Escape('[FakeAgent PC 7] comando: dotnet run --project tools/Underdome.FakeAgent --no-build --') -and
                $text -match "--mac '02-00-00-00-00-07'" -and
                $text -notmatch '--code'
            }
            Should -Invoke Start-Process -Times 0 -Exactly
            Should -Invoke Read-Host -Times 0 -Exactly
            Should -Invoke Invoke-WebRequest -Times 0 -Exactly
            Should -Invoke dotnet -Times 0 -Exactly -ParameterFilter { $args -contains 'build' }
        }
    }

    Context 'validazione di -FakeAgents' {
        It 'rifiuta numeri di postazione duplicati' {
            { & $script:devScript -Only PanelTest -FakeAgents 1, 2, 1 -WhatIf } |
                Should -Throw -ExpectedMessage '*duplicati*1*'
            Should -Invoke Start-Process -Times 0 -Exactly
        }

        It 'rifiuta numeri fuori da 1..99 (<_>)' -ForEach @(0, 100) {
            { & $script:devScript -Only PanelTest -FakeAgents $_ -WhatIf } | Should -Throw
            Should -Invoke Start-Process -Times 0 -Exactly
        }
    }

    Context 'avvio simulato (Start-Process e rete con Mock)' {
        It '-Only PanelTest -EnsureAdmin:$false avvia solo server e pannello, senza client-ui né CLI admin' {
            & $script:devScript -Only PanelTest -EnsureAdmin:$false
            Should -Invoke Start-Process -Times 2 -Exactly
            Should -Invoke Start-Process -Times 1 -Exactly -ParameterFilter { ($ArgumentList -join ' ') -match 'dotnet watch --project src/Underdome.Server run' }
            Should -Invoke Start-Process -Times 1 -Exactly -ParameterFilter { ($ArgumentList -join ' ') -match '@underdome/panel' }
            Should -Invoke Start-Process -Times 0 -Exactly -ParameterFilter { ($ArgumentList -join ' ') -match '@underdome/client-ui' }
            Should -Invoke Invoke-WebRequest -Times 0 -Exactly
            Should -Invoke Read-Host -Times 0 -Exactly
        }

        It 'con token DPAPI già presente avvia FakeAgent con --token-file, senza --code né codice di registrazione' {
            # Pester 6 non ricade sul cmdlet vero: Test-Path risponde sempre $true (i file reali controllati,
            # configurazione e node_modules, esistono) e i prerequisiti si saltano (lo shim npm.ps1 usa Test-Path).
            Mock Test-Path { $true }
            Mock Assert-Tool {}
            Mock Invoke-WebRequest { [pscustomobject]@{ StatusCode = 200 } }

            & $script:devScript -Only Panel -FakeAgents 3 -NoAutoCleanup

            Should -Invoke Invoke-WebRequest -Times 1 -Exactly -ParameterFilter {
                [string]$Uri -eq "$script:devServerUrl/health" -and $SkipCertificateCheck
            }
            Should -Invoke Start-Process -Times 2 -Exactly
            Should -Invoke Start-Process -Times 1 -Exactly -ParameterFilter {
                $joined = $ArgumentList -join ' '
                $joined -match "Underdome dev - FakeAgent PC 3" -and
                $joined -match 'dotnet run --project tools/Underdome\.FakeAgent --no-build --' -and
                $joined -match [regex]::Escape("--server '$script:devServerUrl'") -and
                $joined -match "--mac '02-00-00-00-00-03'" -and
                $joined -match '--trust-dev-certificate' -and
                $joined -match "--token-file '[^']*[\\/]Underdome[\\/]FakeAgent\.Dev[\\/]station-3\.dpapi'" -and
                $joined -match '--no-auto-cleanup' -and
                $joined -notmatch '--code'
            }
            Should -Invoke Test-Path -Times 1 -Exactly -ParameterFilter { [string]$LiteralPath -like '*station-3.dpapi' }
            Should -Invoke Read-Host -Times 0 -Exactly
        }

        It 'compila il FakeAgent una sola volta prima di aprire le finestre, che usano --no-build (rischio 3)' {
            Mock Test-Path { $true }
            Mock Assert-Tool {}
            Mock Invoke-WebRequest { [pscustomobject]@{ StatusCode = 200 } }
            $callOrder = [System.Collections.Generic.List[string]]::new()
            Mock dotnet { $callOrder.Add(($args -join ' ')) }
            Mock Start-Process { $callOrder.Add(($ArgumentList -join ' ')) }

            & $script:devScript -Only Panel -FakeAgents 2, 5, 9

            Should -Invoke dotnet -Times 1 -Exactly
            Should -Invoke dotnet -Times 1 -Exactly -ParameterFilter {
                ($args -join ' ') -match '^build tools/Underdome\.FakeAgent\b'
            }
            $fakeAgentWindows = @($callOrder | Where-Object { $_ -match 'FakeAgent PC \d' })
            $fakeAgentWindows.Count | Should -Be 3
            foreach ($window in $fakeAgentWindows) {
                $window | Should -Match 'dotnet run --project tools/Underdome\.FakeAgent --no-build --'
            }
            $buildIndex = $callOrder.FindIndex({ param($call) $call -match '^build ' })
            $firstFakeAgent = $callOrder.IndexOf($fakeAgentWindows[0])
            $buildIndex | Should -BeLessThan $firstFakeAgent
            Should -Invoke Read-Host -Times 0 -Exactly
        }

        It 'se il server non risponde su /health entro il timeout si ferma senza avviare FakeAgent' {
            Mock Test-Path { $true }
            Mock Assert-Tool {}
            Mock Invoke-WebRequest { throw 'connessione rifiutata' }

            { & $script:devScript -Only Panel -FakeAgents 4 -HealthTimeoutSeconds 5 } |
                Should -Throw -ExpectedMessage '*non ha risposto*/health*dotnet dev-certs https --trust*'
            Should -Invoke Start-Process -Times 0 -Exactly -ParameterFilter { ($ArgumentList -join ' ') -match 'FakeAgent PC 4' }
            Should -Invoke dotnet -Times 0 -Exactly -ParameterFilter { $args -contains 'build' }
        }
    }

    Context 'criterio 2: nessuna porta, PIN o percorso di prodotto nello script (NF-09)' {
        It 'legge l URL del server da appsettings.Development.json (Kestrel:Endpoints:Https:Url)' {
            $script:devContent | Should -Match 'src/Underdome\.Server/appsettings\.Development\.json'
            $script:devContent | Should -Match '\.Kestrel\.Endpoints\.Https\.Url'
            $script:devContent | Should -Not -Match 'https?://(localhost|127\.0\.0\.1):\d+' -Because 'l URL del server non va scritto nello script'
        }

        It 'non contiene PIN letterali (sequenze isolate di 6-8 cifre)' {
            $script:devContent | Should -Not -Match '(?<![\w-])\d{6,8}(?![\w-])'
        }

        It 'il token DPAPI sta in LocalApplicationData\Underdome\FakeAgent.Dev, senza percorsi assoluti' {
            $script:devContent | Should -Match 'LocalApplicationData'
            $script:devContent | Should -Match "'FakeAgent\.Dev'"
        }
    }

    Context 'criterio 3: PIN solo con -AsSecureString e solo su stdin (SC-14)' {
        It 'ogni Read-Host che chiede un PIN usa -AsSecureString' {
            $pinPrompts = @($script:devAst.FindAll({
                        param($node)
                        $node -is [System.Management.Automation.Language.CommandAst] -and
                        $node.GetCommandName() -eq 'Read-Host' -and
                        $node.Extent.Text -match '(?i)PIN'
                    }, $true))
            $pinPrompts.Count | Should -BeGreaterOrEqual 2
            foreach ($prompt in $pinPrompts) {
                $prompt.Extent.Text | Should -Match '-AsSecureString'
            }
        }

        It 'passa il PIN a create-operator con --pin-stdin e mai con --pin sugli argomenti' {
            Test-AstHasCommand -Ast $script:devAst -CommandName 'Invoke-ServerAdminCli' `
                -ArgumentsPattern "(?s)'create-operator'.*'--pin-stdin'.*-StdinSecret" | Should -BeTrue
            $script:devContent | Should -Not -Match '--pin(?!-stdin)\b'
        }

        It 'il PIN in chiaro va solo su StandardInput, mai in ArgumentList né a video' {
            $script:devContent | Should -Match '\$process\.StandardInput\.WriteLine\(\$plain\)'
            $script:devContent | Should -Not -Match 'ArgumentList\.Add\(\$(plain|pin|candidate)'
            $script:devContent | Should -Not -Match '(?i)Write-(Host|Output|Verbose|Information)[^\r\n]*\$(plain|pinText|pinSecure|candidate)'
            $script:devContent | Should -Match 'ZeroFreeBSTR'
        }
    }

    Context 'regola 6 di CLAUDE.md: dev.ps1 non tocca utenti, registro, criteri o servizi' {
        It 'non usa cmdlet di sistema' {
            $script:devContent | Should -Not -Match '(?i)\b(New-LocalUser|Set-LocalUser|Add-LocalGroupMember|New-Service|Set-Service|Set-ItemProperty|New-ItemProperty|Set-ExecutionPolicy)\b'
            $script:devContent | Should -Not -Match '(?i)HKLM:|HKCU:|\breg(\.exe)?\s+add\b|-Verb\s+RunAs'
        }
    }
}

Describe 'Piano 033 dev.ps1: codice di registrazione, regole del PIN e SecureString (SC-13, SC-14, NF-09)' {
    # Nessun processo, finestra, server o lettura da console reali: tutto con Mock. Le funzioni di
    # dev.ps1 da provare da sole si estraggono dall'AST e si caricano in questo ambito.
    BeforeAll {
        . (Join-Path (Get-TestScriptsFolder) 'common.ps1')
        $script:devScript = Join-Path (Get-TestScriptsFolder) 'dev.ps1'
        $script:devContent = Get-Content -LiteralPath $script:devScript -Raw
        $devAst = Get-TestScriptAst -Path $script:devScript
        foreach ($functionName in @('Get-DevPinPolicy', 'Test-SecurePin', 'Invoke-EnsureAdminOperator', 'Invoke-ServerAdminCli')) {
            $definition = $devAst.Find({
                    param($node)
                    $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $functionName
                }, $false)
            if ($null -eq $definition) {
                throw "Funzione $functionName non trovata in dev.ps1."
            }
            . ([scriptblock]::Create($definition.Extent.Text))
        }

        function ConvertTo-TestSecureString {
            param([Parameter(Mandatory)][string]$Digits)
            $secure = [securestring]::new()
            foreach ($character in $Digits.ToCharArray()) {
                $secure.AppendChar($character)
            }
            $secure
        }

        function Test-IsDisposed {
            param([Parameter(Mandatory)][securestring]$Value)
            # Copy() lancia ObjectDisposedException su un SecureString rilasciato (la lettura di
            # Length in PowerShell non propaga l'eccezione del getter).
            try {
                $Value.Copy().Dispose()
                $false
            }
            catch [System.ObjectDisposedException] {
                $true
            }
            catch {
                $_.Exception.InnerException -is [System.ObjectDisposedException]
            }
        }

        function Write-TestSetting {
            param(
                [Parameter(Mandatory)][string]$Root,
                [Parameter(Mandatory)][string]$FileName,
                [Parameter(Mandatory)][string]$Json
            )
            $folder = Join-Path $Root 'src/Underdome.Server'
            $null = New-Item -ItemType Directory -Path $folder -Force
            Set-Content -LiteralPath (Join-Path $folder $FileName) -Value $Json -Encoding utf8NoBOM
        }
    }

    Context 'criterio 1: codice solo nell ambiente del processo figlio (SC-13)' {
        BeforeEach {
            Mock Write-Host {}
            Mock Read-Host { throw 'Read-Host non deve essere chiamato in questo test.' }
            Mock Start-Sleep {}
            Mock Assert-Tool {}
            Mock Invoke-WebRequest { [pscustomobject]@{ StatusCode = 200 } }
            Mock dotnet {}
            # Token DPAPI assente solo per la postazione 3; configurazione e node_modules esistono.
            Mock Test-Path { [string]$LiteralPath -notlike '*station-3.dpapi' }
            Mock Start-Process {}
            Mock Invoke-ServerAdminCli {
                [pscustomobject]@{ ExitCode = 0; StdOut = "Postazione 3: codice di registrazione ABCD-EFGH (valido 10 minuti)."; StdErr = '' }
            }
        }

        It 'passa il codice con -Environment e --code-env, mai negli argomenti né in output' {
            $output = & $script:devScript -Only Server -FakeAgents 3 -EnsureAdmin:$false *>&1 | Out-String

            Should -Invoke Invoke-ServerAdminCli -Times 1 -Exactly -ParameterFilter {
                ($AdminArguments -join ' ') -eq 'enrollment-code --station 3'
            }
            Should -Invoke Start-Process -Times 1 -Exactly -ParameterFilter {
                $joined = $ArgumentList -join ' '
                $joined -match 'FakeAgent PC 3' -and
                $null -ne $Environment -and
                $Environment['UNDERDOME_FAKEAGENT_ENROLLMENT_CODE'] -eq 'ABCD-EFGH' -and
                $joined -match '--code-env UNDERDOME_FAKEAGENT_ENROLLMENT_CODE' -and
                $joined -match 'Remove-Item -Path Env:UNDERDOME_FAKEAGENT_ENROLLMENT_CODE' -and
                $joined -notmatch 'ABCD-EFGH' -and
                $joined -notmatch '--code '
            }
            # La finestra del server non riceve variabili aggiuntive.
            Should -Invoke Start-Process -Times 1 -Exactly -ParameterFilter {
                ($ArgumentList -join ' ') -match 'dotnet watch' -and $null -eq $Environment
            }
            Should -Invoke Write-Host -Times 0 -Exactly -ParameterFilter { ([string]$Object) -match 'ABCD-EFGH' }
            $output | Should -Not -Match 'ABCD-EFGH'
            [Environment]::GetEnvironmentVariable('UNDERDOME_FAKEAGENT_ENROLLMENT_CODE') | Should -BeNullOrEmpty
        }

        It 'con -WhatIf non genera codici e mostra --code-env (criterio 2)' {
            Mock Test-Path { [string]$LiteralPath -notlike '*station-1.dpapi' }

            & $script:devScript -Only PanelTest -FakeAgents 1, 7 -WhatIf

            Should -Invoke Invoke-ServerAdminCli -Times 0 -Exactly
            Should -Invoke Start-Process -Times 0 -Exactly
            Should -Invoke Read-Host -Times 0 -Exactly
            Should -Invoke Invoke-WebRequest -Times 0 -Exactly
            Should -Invoke Write-Host -Times 1 -Exactly -ParameterFilter {
                ([string]$Object) -match '\[FakeAgent PC 1\] comando: .*--code-env UNDERDOME_FAKEAGENT_ENROLLMENT_CODE'
            }
            Should -Invoke Write-Host -Times 1 -Exactly -ParameterFilter {
                $text = [string]$Object
                $text -match '\[FakeAgent PC 7\] comando: ' -and $text -notmatch '--code'
            }
            Should -Invoke dotnet -Times 0 -Exactly -ParameterFilter { $args -contains 'build' }
        }

        It 'il codice non è mai scritto con Write-Host, Write-Verbose o su file' {
            $script:devContent | Should -Not -Match '(?i)(Write-(Host|Output|Verbose|Information|Warning)|Out-File|Set-Content|Add-Content)[^\r\n]*\$(enrollmentCode|codeResult|codeMatch)\b'
            $script:devContent | Should -Not -Match '''--code'''
            $script:devContent | Should -Not -Match '<CODICE>'
        }
    }

    Context 'criterio 4: regole del PIN dalla configurazione (NF-09)' {
        It 'dev.ps1 non contiene lunghezze del PIN scritte a mano' {
            $script:devContent | Should -Not -Match '\\d\{\d+,\d+\}'
            $script:devContent | Should -Not -Match '\b6\s*[-–]\s*8\b'
            $script:devContent | Should -Match 'MinPinLength'
            $script:devContent | Should -Match 'MaxPinLength'
        }

        It 'Get-DevPinPolicy usa appsettings.json con override di appsettings.Development.json' {
            $root = Join-Path $TestDrive 'override'
            Write-TestSetting -Root $root -FileName 'appsettings.json' -Json '{ "Panel": { "Auth": { "MinPinLength": 6, "MaxPinLength": 8 } } }'
            Write-TestSetting -Root $root -FileName 'appsettings.Development.json' -Json '{ "Kestrel": {}, "Panel": { "Auth": { "MinPinLength": 4, "MaxPinLength": 10 } } }'

            $policy = Get-DevPinPolicy -RepoRoot $root
            $policy.MinLength | Should -Be 4
            $policy.MaxLength | Should -Be 10
        }

        It 'Get-DevPinPolicy usa appsettings.json se Development non ridefinisce i valori' {
            $root = Join-Path $TestDrive 'base'
            Write-TestSetting -Root $root -FileName 'appsettings.json' -Json '{ "Panel": { "Auth": { "MinPinLength": 6, "MaxPinLength": 8 } } }'
            Write-TestSetting -Root $root -FileName 'appsettings.Development.json' -Json '{ "Kestrel": {} }'

            $policy = Get-DevPinPolicy -RepoRoot $root
            $policy.MinLength | Should -Be 6
            $policy.MaxLength | Should -Be 8
        }

        It 'Get-DevPinPolicy legge i valori veri del server del repository' {
            $repoRoot = Split-Path -Parent (Get-TestScriptsFolder)
            $baseConfig = Get-Content -LiteralPath (Join-Path $repoRoot 'src/Underdome.Server/appsettings.json') -Raw | ConvertFrom-Json
            $policy = Get-DevPinPolicy -RepoRoot $repoRoot
            $policy.MinLength | Should -Be $baseConfig.Panel.Auth.MinPinLength
            $policy.MaxLength | Should -Be $baseConfig.Panel.Auth.MaxPinLength
        }

        It 'Get-DevPinPolicy si ferma con errore chiaro se <Case>' -ForEach @(
            @{ Case = 'Min > Max (9/8)'; Base = '{ "Panel": { "Auth": { "MinPinLength": 6, "MaxPinLength": 8 } } }'; Dev = '{ "Panel": { "Auth": { "MinPinLength": 9 } } }'; Expected = '*incoerente*MinPinLength (9)*MaxPinLength (8)*' }
            @{ Case = 'manca MaxPinLength'; Base = '{ "Panel": { "Auth": { "MinPinLength": 6 } } }'; Dev = '{}'; Expected = '*MaxPinLength non configurato*' }
            @{ Case = 'manca la sezione Panel'; Base = '{}'; Dev = '{}'; Expected = '*MinPinLength non configurato*' }
            @{ Case = 'il valore non è intero'; Base = '{ "Panel": { "Auth": { "MinPinLength": "6", "MaxPinLength": 8 } } }'; Dev = '{}'; Expected = '*MinPinLength deve essere un intero*' }
            @{ Case = 'il valore è decimale'; Base = '{ "Panel": { "Auth": { "MinPinLength": 6, "MaxPinLength": 8.5 } } }'; Dev = '{}'; Expected = '*MaxPinLength deve essere un intero*' }
            @{ Case = 'il valore è < 1'; Base = '{ "Panel": { "Auth": { "MinPinLength": 0, "MaxPinLength": 8 } } }'; Dev = '{}'; Expected = '*MinPinLength deve essere un intero >= 1*' }
        ) {
            $root = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
            Write-TestSetting -Root $root -FileName 'appsettings.json' -Json $Base
            Write-TestSetting -Root $root -FileName 'appsettings.Development.json' -Json $Dev
            { Get-DevPinPolicy -RepoRoot $root } | Should -Throw -ExpectedMessage $Expected
        }

        It 'Test-SecurePin con policy 4/10 accetta 4 cifre e rifiuta 11 cifre' {
            Mock Write-Warning {}
            $short = '1' * 4
            $long = '2' * 11
            Test-SecurePin -Pin (ConvertTo-TestSecureString $short) -Confirmation (ConvertTo-TestSecureString $short) -MinLength 4 -MaxLength 10 |
                Should -BeTrue
            Test-SecurePin -Pin (ConvertTo-TestSecureString $long) -Confirmation (ConvertTo-TestSecureString $long) -MinLength 4 -MaxLength 10 |
                Should -BeFalse
            Should -Invoke Write-Warning -Times 1 -Exactly -ParameterFilter { $Message -eq 'Il PIN deve essere composto da 4 a 10 cifre.' }
        }

        It 'Test-SecurePin rifiuta caratteri non numerici e PIN non coincidenti' {
            Mock Write-Warning {}
            Test-SecurePin -Pin (ConvertTo-TestSecureString 'abcd') -Confirmation (ConvertTo-TestSecureString 'abcd') -MinLength 4 -MaxLength 10 |
                Should -BeFalse
            Test-SecurePin -Pin (ConvertTo-TestSecureString ('3' * 5)) -Confirmation (ConvertTo-TestSecureString ('4' * 5)) -MinLength 4 -MaxLength 10 |
                Should -BeFalse
            Should -Invoke Write-Warning -Times 1 -Exactly -ParameterFilter { $Message -eq 'I due PIN non coincidono.' }
        }
    }

    Context 'criterio 5: i SecureString del PIN vengono sempre rilasciati (SC-14)' {
        BeforeEach {
            Mock Write-Host {}
            Mock Write-Warning {}
            Mock Get-DevPinPolicy { [pscustomobject]@{ MinLength = 4; MaxLength = 10 } }
            $script:created = [System.Collections.Generic.List[securestring]]::new()
            $script:pinQueue = [System.Collections.Generic.Queue[string]]::new()
            Mock Read-Host {
                if ($AsSecureString) {
                    $secure = ConvertTo-TestSecureString $script:pinQueue.Dequeue()
                    $script:created.Add($secure)
                    return $secure
                }
                ''
            }
            $script:cliExitCode = 0
            Mock Invoke-ServerAdminCli {
                if ($AdminArguments[0] -eq 'operators') {
                    return [pscustomobject]@{ ExitCode = 0; StdOut = ''; StdErr = '' }
                }
                [pscustomobject]@{ ExitCode = $script:cliExitCode; StdOut = 'Operatore creato.'; StdErr = 'errore simulato' }
            }
        }

        It 'il controllo di rilascio distingue un SecureString vivo da uno rilasciato' {
            $alive = ConvertTo-TestSecureString ('1' * 4)
            Test-IsDisposed -Value $alive | Should -BeFalse
            $alive.Dispose()
            Test-IsDisposed -Value $alive | Should -BeTrue
        }

        It 'successo: il PIN e la conferma vengono rilasciati dopo create-operator' {
            $pin = '5' * 6
            $script:pinQueue.Enqueue($pin)
            $script:pinQueue.Enqueue($pin)

            Invoke-EnsureAdminOperator -RepoRoot 'repo'

            Should -Invoke Invoke-ServerAdminCli -Times 1 -Exactly -ParameterFilter {
                $AdminArguments -contains 'create-operator' -and $null -ne $StdinSecret
            }
            Should -Invoke Read-Host -Times 1 -Exactly -ParameterFilter { $Prompt -eq 'PIN operatore Admin (4-10 cifre, non visibile)' }
            $script:created.Count | Should -Be 2
            foreach ($secure in $script:created) {
                Test-IsDisposed -Value $secure | Should -BeTrue
            }
        }

        It 'PIN non coincidenti per 3 volte: tutti i SecureString rilasciati e nessuna CLI create-operator' {
            foreach ($attempt in 1..3) {
                $script:pinQueue.Enqueue('6' * 6)
                $script:pinQueue.Enqueue('7' * 6)
            }

            { Invoke-EnsureAdminOperator -RepoRoot 'repo' } | Should -Throw -ExpectedMessage '*3 tentativi*'

            Should -Invoke Invoke-ServerAdminCli -Times 0 -Exactly -ParameterFilter { $AdminArguments -contains 'create-operator' }
            $script:created.Count | Should -Be 6
            foreach ($secure in $script:created) {
                Test-IsDisposed -Value $secure | Should -BeTrue
            }
        }

        It 'un tentativo scartato poi uno valido: rilasciati tutti e quattro' {
            $script:pinQueue.Enqueue('8' * 3)
            $script:pinQueue.Enqueue('8' * 3)
            $script:pinQueue.Enqueue('9' * 7)
            $script:pinQueue.Enqueue('9' * 7)

            Invoke-EnsureAdminOperator -RepoRoot 'repo'

            $script:created.Count | Should -Be 4
            foreach ($secure in $script:created) {
                Test-IsDisposed -Value $secure | Should -BeTrue
            }
        }

        It 'errore della CLI (codice 1): il PIN viene rilasciato e lo stderr mostrato' {
            $script:cliExitCode = 1
            $pin = '3' * 8
            $script:pinQueue.Enqueue($pin)
            $script:pinQueue.Enqueue($pin)

            { Invoke-EnsureAdminOperator -RepoRoot 'repo' } | Should -Throw -ExpectedMessage '*fallita (codice 1)*errore simulato*'

            $script:created.Count | Should -Be 2
            foreach ($secure in $script:created) {
                Test-IsDisposed -Value $secure | Should -BeTrue
            }
        }

        It 'eccezione della CLI: il PIN viene rilasciato comunque' {
            Mock Invoke-ServerAdminCli {
                if ($AdminArguments[0] -eq 'operators') {
                    return [pscustomobject]@{ ExitCode = 0; StdOut = ''; StdErr = '' }
                }
                throw 'dotnet non avviabile'
            }
            $pin = '4' * 6
            $script:pinQueue.Enqueue($pin)
            $script:pinQueue.Enqueue($pin)

            { Invoke-EnsureAdminOperator -RepoRoot 'repo' } | Should -Throw -ExpectedMessage '*dotnet non avviabile*'

            foreach ($secure in $script:created) {
                Test-IsDisposed -Value $secure | Should -BeTrue
            }
        }
    }
}

Describe 'Verifica qa-engineer piani 028 e 033 (2026-12-14): guida, elevazione, Admin esistente (D-03, NF-09, SC-13, SC-14)' {
    # Tutto simulato con Mock: nessun processo, finestra, server o lettura da console reali.
    BeforeAll {
        . (Join-Path (Get-TestScriptsFolder) 'common.ps1')
        $script:devScript = Join-Path (Get-TestScriptsFolder) 'dev.ps1'
        $repoRoot = Split-Path -Parent (Get-TestScriptsFolder)
        $script:guidePath = Join-Path $repoRoot 'docs/guides/local-dev-panel.md'
        # Mock richiede che la funzione esista già in questo ambito: la si carica dall'AST di dev.ps1.
        $definition = (Get-TestScriptAst -Path $script:devScript).Find({
                param($node)
                $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Invoke-ServerAdminCli'
            }, $false)
        . ([scriptblock]::Create($definition.Extent.Text))
    }

    Context 'piano 028 criterio 5: guida docs/guides/local-dev-panel.md (NF-10)' {
        It 'la guida esiste' {
            Test-Path -LiteralPath $script:guidePath -PathType Leaf | Should -BeTrue
        }

        It 'documenta il comando unico, i comandi manuali e la prova della build SPA con CSP' {
            $guide = Get-Content -LiteralPath $script:guidePath -Raw
            $guide | Should -Match ([regex]::Escape('./scripts/dev.ps1 -Only PanelTest -FakeAgents'))
            $guide | Should -Match ([regex]::Escape('dotnet watch --project src/Underdome.Server run'))
            $guide | Should -Match ([regex]::Escape('npm --prefix web run dev --workspace @underdome/panel'))
            $guide | Should -Match ([regex]::Escape('admin create-operator'))
            $guide | Should -Match ([regex]::Escape('admin enrollment-code --station'))
            $guide | Should -Match ([regex]::Escape('npm --prefix web run build --workspace @underdome/panel'))
            $guide | Should -Match 'Panel"?:\s*\{?\s*"?StaticRoot'
            $guide | Should -Match 'CSP'
            $guide | Should -Match ([regex]::Escape('dotnet dev-certs https --trust'))
            $guide | Should -Match '-WhatIf'
        }

        It 'piano 033: la guida cita --code-env e le chiavi MinPinLength/MaxPinLength, senza PIN letterali' {
            $guide = Get-Content -LiteralPath $script:guidePath -Raw
            $guide | Should -Match '--code-env'
            $guide | Should -Match 'MinPinLength'
            $guide | Should -Match 'MaxPinLength'
            $guide | Should -Not -Match '--pin\s+\d'
            $guide | Should -Not -Match '(?<![\w-])\d{6,8}(?![\w-])'
        }
    }

    Context 'avvio simulato di FakeAgent senza token' {
        BeforeEach {
            Mock Write-Host {}
            Mock Read-Host { throw 'Read-Host non deve essere chiamato in questo test.' }
            Mock Start-Sleep {}
            Mock Assert-Tool {}
            Mock Invoke-WebRequest { [pscustomobject]@{ StatusCode = 200 } }
            Mock dotnet {}
            Mock Test-Path { [string]$LiteralPath -notlike '*station-4.dpapi' }
            Mock Start-Process {}
        }

        It 'senza elevazione (codice 5 dalla CLI) si ferma con il messaggio D-29 e non apre la finestra FakeAgent' {
            Mock Invoke-ServerAdminCli {
                [pscustomobject]@{ ExitCode = 5; StdOut = ''; StdErr = 'serve elevazione' }
            }

            { & $script:devScript -Only Server -FakeAgents 4 -EnsureAdmin:$false } |
                Should -Throw -ExpectedMessage '*postazione 4*PowerShell come Amministratore (D-29)*'
            Should -Invoke Start-Process -Times 0 -Exactly -ParameterFilter { ($ArgumentList -join ' ') -match 'FakeAgent PC 4' }
        }

        It 'output inatteso della CLI: errore senza ripetere l output (che potrebbe contenere il codice)' {
            Mock Invoke-ServerAdminCli {
                [pscustomobject]@{ ExitCode = 0; StdOut = 'formato diverso WXYZ-9876'; StdErr = '' }
            }

            $thrown = $null
            try {
                & $script:devScript -Only Server -FakeAgents 4 -EnsureAdmin:$false
            }
            catch {
                $thrown = $_
            }
            $thrown | Should -Not -BeNullOrEmpty
            $thrown.Exception.Message | Should -BeLike "*Output inatteso*postazione 4*"
            $thrown.Exception.Message | Should -Not -Match 'WXYZ-9876'
            Should -Invoke Start-Process -Times 0 -Exactly -ParameterFilter { ($ArgumentList -join ' ') -match 'FakeAgent PC 4' }
        }
    }

    Context '-EnsureAdmin con un Admin già attivo' {
        BeforeEach {
            Mock Write-Host {}
            Mock Read-Host { throw 'Read-Host non deve essere chiamato se un Admin esiste già.' }
            Mock Start-Sleep {}
            Mock Assert-Tool {}
            Mock Invoke-WebRequest { [pscustomobject]@{ StatusCode = 200 } }
            Mock dotnet {}
            Mock Test-Path { $true }
            Mock Start-Process {}
            Mock Invoke-ServerAdminCli {
                [pscustomobject]@{ ExitCode = 0; StdOut = "Max      Admin    attivo`nLuca     Operator attivo"; StdErr = '' }
            }
        }

        It 'non chiede il PIN e non chiama create-operator' {
            & $script:devScript -Only PanelTest

            Should -Invoke Invoke-ServerAdminCli -Times 1 -Exactly -ParameterFilter { ($AdminArguments -join ' ') -eq 'operators' }
            Should -Invoke Invoke-ServerAdminCli -Times 0 -Exactly -ParameterFilter { $AdminArguments -contains 'create-operator' }
            Should -Invoke Read-Host -Times 0 -Exactly
            Should -Invoke Start-Process -Times 2 -Exactly
        }
    }
}

Describe 'NF-09 nessuna porta negli script' {
    BeforeAll {
        # Le porte di sviluppo si leggono dai file di configurazione dei progetti (piani 001 e 003),
        # così questo test non contiene a sua volta numeri di porta.
        function Get-DevPort {
            $root = Split-Path -Parent (Get-TestScriptsFolder)
            $settingsPath = Join-Path $root 'src/Underdome.Server/appsettings.Development.json'
            $serverUrl = (Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json).Kestrel.Endpoints.Https.Url
            ([uri]$serverUrl).Port
            foreach ($app in @('client-ui', 'panel')) {
                $viteConfig = Get-Content -LiteralPath (Join-Path $root "web/$app/vite.config.ts") -Raw
                if ($viteConfig -match '(?m)^\s*port:\s*(\d+)') { [int]$Matches[1] }
            }
        }
    }

    It 'trova le tre porte di sviluppo nei file di configurazione' {
        @(Get-DevPort | Select-Object -Unique).Count | Should -Be 3
    }

    It '<Name> non contiene numeri di porta' -ForEach $script:repoScripts {
        $content = Get-Content -LiteralPath $Path -Raw
        foreach ($port in @(Get-DevPort)) {
            $content | Should -Not -Match "\b$port\b" -Because "le porte stanno nella configurazione (NF-09), non in $Name"
        }
    }
}

Describe 'D-03 temporanei delle corse in <radice>\.tmp (piano 004, §11)' {
    BeforeAll {
        . (Join-Path (Get-TestScriptsFolder) 'common.ps1')

        function Get-TryFinallyCommandName {
            param([Parameter(Mandatory)][string]$Path)
            $ast = Get-TestScriptAst -Path $Path
            $tries = $ast.FindAll({
                    param($node)
                    $node -is [System.Management.Automation.Language.TryStatementAst]
                }, $true)
            foreach ($try in $tries) {
                if ($null -eq $try.Finally) { continue }
                $try.Finally.FindAll({
                        param($node)
                        $node -is [System.Management.Automation.Language.CommandAst]
                    }, $true) | ForEach-Object { $_.GetCommandName() }
            }
        }
    }

    It '<_> chiama Use-RepoTempDirectory e ripristina TEMP/TMP nel blocco finally' -ForEach @('build.ps1', 'test.ps1', 'ci.ps1') {
        $path = Join-Path (Get-TestScriptsFolder) $_
        $ast = Get-TestScriptAst -Path $path
        Test-AstHasCommand -Ast $ast -CommandName 'Use-RepoTempDirectory' -ArgumentsPattern '.' | Should -BeTrue
        @(Get-TryFinallyCommandName -Path $path) | Should -Contain 'Restore-TempEnvironment'
    }

    It '<_> svuota .tmp nel blocco finally, anche se i test falliscono' -ForEach @('test.ps1', 'ci.ps1') {
        @(Get-TryFinallyCommandName -Path (Join-Path (Get-TestScriptsFolder) $_)) |
            Should -Contain 'Clear-RepoTempDirectory'
    }

    It 'dev.ps1 non cambia i temporanei (i processi avviati vivono più dello script)' {
        $ast = Get-TestScriptAst -Path (Join-Path (Get-TestScriptsFolder) 'dev.ps1')
        Test-AstHasCommand -Ast $ast -CommandName 'Use-RepoTempDirectory' -ArgumentsPattern '.' | Should -BeFalse
    }

    It '<Name> non contiene percorsi con lettera di unità fissa' -ForEach $script:repoScripts {
        Get-Content -LiteralPath $Path -Raw | Should -Not -Match '(?<![\w$])[A-Za-z]:[\\/]'
    }

    It '<Name> non modifica variabili di ambiente di utente o di sistema' -ForEach $script:repoScripts {
        $content = Get-Content -LiteralPath $Path -Raw
        $content | Should -Not -Match 'SetEnvironmentVariable'
        $content | Should -Not -Match '(?i)\bsetx\b'
        $content | Should -Not -Match '(?i)HKCU:\\Environment|Session Manager\\Environment'
    }

    Context 'Use-RepoTempDirectory e Restore-TempEnvironment' {
        BeforeEach {
            $script:savedTemp = $env:TEMP
            $script:savedTmp = $env:TMP
            $script:fakeRoot = Join-Path $TestDrive 'repo'
            Mock Get-RepoRoot { $script:fakeRoot }
            Mock New-Item {}
        }

        AfterEach {
            $env:TEMP = $script:savedTemp
            $env:TMP = $script:savedTmp
        }

        It 'crea la cartella e punta TEMP/TMP solo dentro la radice del repository' {
            $state = Use-RepoTempDirectory
            $expected = Join-Path $script:fakeRoot '.tmp'
            $state.Path | Should -Be $expected
            $env:TEMP | Should -Be $expected
            $env:TMP | Should -Be $expected
            Should -Invoke New-Item -Times 1 -Exactly
            Should -Invoke New-Item -Times 0 -Exactly -ParameterFilter {
                -not ([string]$Path).StartsWith($script:fakeRoot + [System.IO.Path]::DirectorySeparatorChar)
            }
        }

        It 'Restore-TempEnvironment rimette i valori originali' {
            $state = Use-RepoTempDirectory
            Restore-TempEnvironment -State $state
            $env:TEMP | Should -Be $script:savedTemp
            $env:TMP | Should -Be $script:savedTmp
        }

        It 'Restore-TempEnvironment senza stato (Use-RepoTempDirectory mai arrivato) non cambia nulla' {
            Restore-TempEnvironment -State $null
            $env:TEMP | Should -Be $script:savedTemp
        }

        It 'si ferma se .tmp è un file e non una cartella' {
            $null = [System.IO.Directory]::CreateDirectory($script:fakeRoot)
            Set-Content -LiteralPath (Join-Path $script:fakeRoot '.tmp') -Value 'x'
            { Use-RepoTempDirectory } | Should -Throw -ExpectedMessage '*non è una cartella normale*'
            $env:TEMP | Should -Be $script:savedTemp
        }
    }

    Context 'Clear-RepoTempDirectory' {
        BeforeEach {
            $script:fakeRoot = Join-Path $TestDrive "repo-$([guid]::NewGuid().ToString('N'))"
            $script:outside = Join-Path $TestDrive "outside-$([guid]::NewGuid().ToString('N'))"
            Mock Get-RepoRoot { $script:fakeRoot }
            $tmp = Join-Path $script:fakeRoot '.tmp'
            $null = [System.IO.Directory]::CreateDirectory((Join-Path $tmp 'db/nested'))
            Set-Content -LiteralPath (Join-Path $tmp 'db/nested/test.db') -Value 'x'
            Set-Content -LiteralPath (Join-Path $tmp 'cert.pfx') -Value 'x'
            (Get-Item -LiteralPath (Join-Path $tmp 'cert.pfx')).Attributes = 'ReadOnly'
            $null = [System.IO.Directory]::CreateDirectory($script:outside)
            Set-Content -LiteralPath (Join-Path $script:outside 'keep.txt') -Value 'x'
            Set-Content -LiteralPath (Join-Path $script:fakeRoot 'repo-file.txt') -Value 'x'
        }

        It 'svuota .tmp, lascia la cartella e non tocca nulla fuori' {
            Clear-RepoTempDirectory
            $tmp = Join-Path $script:fakeRoot '.tmp'
            Test-Path -LiteralPath $tmp | Should -BeTrue
            @(Get-ChildItem -LiteralPath $tmp -Force).Count | Should -Be 0
            Test-Path -LiteralPath (Join-Path $script:fakeRoot 'repo-file.txt') | Should -BeTrue
            Test-Path -LiteralPath (Join-Path $script:outside 'keep.txt') | Should -BeTrue
        }

        It 'rimuove una junction dentro .tmp senza cancellare la destinazione' {
            $link = Join-Path $script:fakeRoot '.tmp/link'
            $null = New-Item -ItemType Junction -Path $link -Target $script:outside
            Clear-RepoTempDirectory
            Test-Path -LiteralPath $link | Should -BeFalse
            Test-Path -LiteralPath (Join-Path $script:outside 'keep.txt') | Should -BeTrue
        }

        It 'non tocca nulla se .tmp è a sua volta una junction' {
            $tmp = Join-Path $script:fakeRoot '.tmp'
            Remove-Item -LiteralPath $tmp -Recurse -Force
            $null = New-Item -ItemType Junction -Path $tmp -Target $script:outside
            Mock Write-Warning {}
            Clear-RepoTempDirectory
            Test-Path -LiteralPath (Join-Path $script:outside 'keep.txt') | Should -BeTrue
            Should -Invoke Write-Warning -Times 1 -Exactly
            (Get-Item -LiteralPath $tmp -Force).Delete()
        }

        It 'con -WhatIf non cancella nulla' {
            Clear-RepoTempDirectory -WhatIf
            Test-Path -LiteralPath (Join-Path $script:fakeRoot '.tmp/cert.pfx') | Should -BeTrue
        }
    }
}

Describe 'Piano 046 dev.ps1 -Only Station: postazione locale senza installazioni né privilegi (CLAUDE.md regole 5 e 6, SC-13, NF-09)' {
    # Tutto simulato con Mock: nessuna finestra, build, server, agente o lettura da console reali.
    BeforeAll {
        . (Join-Path (Get-TestScriptsFolder) 'common.ps1')
        $script:devScript = Join-Path (Get-TestScriptsFolder) 'dev.ps1'
        $script:devContent = Get-Content -LiteralPath $script:devScript -Raw
        $devAst = Get-TestScriptAst -Path $script:devScript
        foreach ($functionName in @('Invoke-ServerAdminCli', 'Invoke-DevAgentEnroll', 'Find-DevProjectExecutable', 'Test-DevServerReady', 'Get-DevAgentDataDirectory', 'Get-DevAgentCommand', 'Format-SingleQuotedArgument')) {
            $definition = $devAst.Find({
                    param($node)
                    $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $functionName
                }, $false)
            if ($null -eq $definition) {
                throw "Funzione $functionName non trovata in dev.ps1."
            }
            . ([scriptblock]::Create($definition.Extent.Text))
        }
        $script:repoRoot = Split-Path -Parent (Get-TestScriptsFolder)
    }

    BeforeEach {
        Mock Start-Process {}
        Mock Write-Host {}
        Mock Read-Host { throw 'Read-Host non deve essere chiamato in questo test.' }
        Mock Start-Sleep {}
        Mock Assert-Tool {}
        Mock Invoke-WebRequest { [pscustomobject]@{ StatusCode = 200 } }
        Mock Invoke-Native {}
        Mock Test-DevServerReady { $false }
        # Agente di sviluppo non ancora registrato; configurazione e node_modules esistono.
        Mock Test-Path { [string]$LiteralPath -notlike '*agent.settings.json' }
        Mock Find-DevProjectExecutable { "X:\repo\$Project\bin\Debug\fw\$ExecutableName" }
        Mock Invoke-ServerAdminCli {
            [pscustomobject]@{ ExitCode = 0; StdOut = 'Postazione 11: codice di registrazione ABCD-EFGH (valido 10 minuti).'; StdErr = '' }
        }
        Mock Invoke-DevAgentEnroll { [pscustomobject]@{ ExitCode = 0; StdOut = 'Postazione 11 registrata.'; StdErr = '' } }
    }

    Context 'criterio 6: -WhatIf mostra i comandi senza eseguire nulla' {
        It 'nessun processo, build, rete, codice o lettura da console; mostra comando e ambiente dell agente' {
            & $script:devScript -Only Station -StationNumber 11 -WhatIf

            Should -Invoke Start-Process -Times 0 -Exactly
            Should -Invoke Invoke-Native -Times 0 -Exactly
            Should -Invoke Invoke-WebRequest -Times 0 -Exactly
            Should -Invoke Test-DevServerReady -Times 0 -Exactly
            Should -Invoke Invoke-ServerAdminCli -Times 0 -Exactly
            Should -Invoke Invoke-DevAgentEnroll -Times 0 -Exactly
            Should -Invoke Read-Host -Times 0 -Exactly
            Should -Invoke Write-Host -Times 1 -Exactly -ParameterFilter {
                $text = [string]$Object
                $text -match '\[Agente di sviluppo\] comando: & ''[^'']*Underdome\.Agent\.exe''' -and
                $text -match '--Agent:Shell:ExecutablePath=[^'']*Underdome\.Shell\.exe' -and
                $text -match '--Agent:Tls:TrustDevelopmentCertificate=true'
            }
            Should -Invoke Write-Host -Times 1 -Exactly -ParameterFilter {
                $text = [string]$Object
                $text -match 'DOTNET_ENVIRONMENT=Development' -and $text -match 'Shell__ClientUiDirectory=.*[\\/]web[\\/]client-ui[\\/]dist'
            }
            Should -Invoke Write-Host -Times 1 -Exactly -ParameterFilter {
                ([string]$Object) -match 'non registrato.*admin enrollment-code --station 11.*solo su stdin'
            }
        }
    }

    Context 'criterio 6: avvio simulato' {
        It 'prima volta: server, build di client-ui, agente e shell, enroll con il codice solo su stdin, poi la finestra dell agente' {
            $steps = [System.Collections.Generic.List[string]]::new()
            Mock Invoke-Native { $steps.Add($Step) }

            $output = & $script:devScript -Only Station -StationNumber 11 *>&1 | Out-String

            Should -Invoke Start-Process -Times 1 -Exactly -ParameterFilter { ($ArgumentList -join ' ') -match 'dotnet watch --project src/Underdome\.Server run' }
            Should -Invoke Invoke-WebRequest -Times 1 -Exactly
            $steps | Should -Be @('npm run build (@underdome/client-ui)', 'dotnet build src/Underdome.Agent', 'dotnet build src/Underdome.Shell')
            Should -Invoke Invoke-ServerAdminCli -Times 1 -Exactly -ParameterFilter { ($AdminArguments -join ' ') -eq 'enrollment-code --station 11' }
            Should -Invoke Invoke-DevAgentEnroll -Times 1 -Exactly -ParameterFilter {
                $EnrollmentCode -eq 'ABCD-EFGH' -and $AgentExecutable -like '*src/Underdome.Agent*Underdome.Agent.exe'
            }
            Should -Invoke Start-Process -Times 1 -Exactly -ParameterFilter {
                $joined = $ArgumentList -join ' '
                $joined -match 'Underdome dev - Agente di sviluppo' -and
                $joined -match [regex]::Escape("--Agent:Shell:ExecutablePath=X:\repo\src/Underdome.Shell\bin\Debug\fw\Underdome.Shell.exe") -and
                $joined -notmatch 'ABCD-EFGH' -and
                $null -ne $Environment -and
                $Environment['DOTNET_ENVIRONMENT'] -eq 'Development' -and
                $Environment['Shell__ClientUiDirectory'] -match '[\\/]web[\\/]client-ui[\\/]dist$' -and
                -not ($Environment.Values -contains 'ABCD-EFGH')
            }
            Should -Invoke Write-Host -Times 0 -Exactly -ParameterFilter { ([string]$Object) -match 'ABCD-EFGH' }
            $output | Should -Not -Match 'ABCD-EFGH'
            Should -Invoke Read-Host -Times 0 -Exactly
        }

        It 'agente già registrato: nessun codice, nessun enroll, -StationNumber non serve' {
            Mock Test-Path { $true }

            & $script:devScript -Only Station

            Should -Invoke Invoke-ServerAdminCli -Times 0 -Exactly
            Should -Invoke Invoke-DevAgentEnroll -Times 0 -Exactly
            Should -Invoke Start-Process -Times 1 -Exactly -ParameterFilter { ($ArgumentList -join ' ') -match 'Agente di sviluppo' }
        }

        It 'server già attivo: non avvia una seconda finestra del server' {
            Mock Test-Path { $true }
            Mock Test-DevServerReady { $true }

            & $script:devScript -Only Station

            Should -Invoke Start-Process -Times 0 -Exactly -ParameterFilter { ($ArgumentList -join ' ') -match 'dotnet watch' }
            Should -Invoke Start-Process -Times 1 -Exactly
        }

        It 'non registrato e senza -StationNumber: si ferma prima di build e finestre dell agente' {
            { & $script:devScript -Only Station } | Should -Throw -ExpectedMessage '*non è ancora registrato*-StationNumber*D-29*'
            Should -Invoke Invoke-Native -Times 0 -Exactly
            Should -Invoke Start-Process -Times 0 -Exactly -ParameterFilter { ($ArgumentList -join ' ') -match 'Agente di sviluppo' }
        }

        It 'senza elevazione (codice 5): messaggio D-29, nessun enroll e nessuna finestra dell agente' {
            Mock Invoke-ServerAdminCli { [pscustomobject]@{ ExitCode = 5; StdOut = ''; StdErr = 'serve elevazione' } }

            { & $script:devScript -Only Station -StationNumber 11 } | Should -Throw -ExpectedMessage '*postazione 11*PowerShell come Amministratore (D-29)*'
            Should -Invoke Invoke-DevAgentEnroll -Times 0 -Exactly
            Should -Invoke Start-Process -Times 0 -Exactly -ParameterFilter { ($ArgumentList -join ' ') -match 'Agente di sviluppo' }
        }

        It 'enroll fallito: si ferma senza ripetere il codice e senza aprire la finestra dell agente' {
            Mock Invoke-DevAgentEnroll { [pscustomobject]@{ ExitCode = 1; StdOut = ''; StdErr = 'Codice non valido o scaduto.' } }

            $thrown = $null
            try {
                & $script:devScript -Only Station -StationNumber 11
            }
            catch {
                $thrown = $_
            }
            $thrown.Exception.Message | Should -BeLike '*Registrazione dell''agente di sviluppo non riuscita (codice 1)*'
            $thrown.Exception.Message | Should -Not -Match 'ABCD-EFGH'
            Should -Invoke Start-Process -Times 0 -Exactly -ParameterFilter { ($ArgumentList -join ' ') -match 'Agente di sviluppo' }
        }
    }

    Context 'codice solo su stdin, nessuna installazione (regole 5 e 6)' {
        It 'Invoke-DevAgentEnroll scrive il codice solo su StandardInput e mai negli argomenti' {
            $definition = (Get-TestScriptAst -Path $script:devScript).Find({
                    param($node)
                    $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Invoke-DevAgentEnroll'
                }, $false).Extent.Text
            $definition | Should -Match '\$process\.StandardInput\.WriteLine\(\$EnrollmentCode\)'
            $definition | Should -Match 'RedirectStandardInput = \$true'
            $definition | Should -Match "Environment\['DOTNET_ENVIRONMENT'\] = 'Development'"
            ([regex]::Matches($definition, 'EnrollmentCode')).Count | Should -Be 2 -Because 'il codice compare solo nel parametro e in StandardInput.WriteLine'
            $script:devContent | Should -Not -Match '(?i)Write-(Host|Output|Verbose|Information|Warning)[^\r\n]*\$(EnrollmentCode|enrollResult\.StdErr)\b'
        }

        It 'Get-DevAgentCommand non contiene codici e passa le impostazioni come argomenti dell host' {
            $command = Get-DevAgentCommand -AgentExecutable 'a\Underdome.Agent.exe' -ShellExecutable 'b\Underdome.Shell.exe'
            $command | Should -Be "& 'a\Underdome.Agent.exe' '--Agent:Shell:ExecutablePath=b\Underdome.Shell.exe' --Agent:Tls:TrustDevelopmentCertificate=true"
        }

        It 'Get-DevAgentDataDirectory legge Agent:DataDirectory di appsettings.Development.json dell agente (NF-09)' {
            $config = Get-Content -LiteralPath (Join-Path $script:repoRoot 'src/Underdome.Agent/appsettings.Development.json') -Raw | ConvertFrom-Json
            Get-DevAgentDataDirectory -RepoRoot $script:repoRoot |
                Should -Be ([Environment]::ExpandEnvironmentVariables($config.Agent.DataDirectory))
        }

        It 'Test-DevServerReady non interroga indirizzi non loopback' {
            Test-DevServerReady -ServerUrl 'https://tablet.example' | Should -BeFalse
            Should -Invoke Invoke-WebRequest -Times 0 -Exactly
        }

        It 'dev.ps1 non installa servizi e non chiede elevazione' {
            $script:devContent | Should -Not -Match '(?i)\bNew-Service\b|\bsc(\.exe)?\s+create\b|-Verb\s+RunAs|Install-UnderdomeStation'
        }
    }
}

Describe 'Piani 069 e 072 publish-station.ps1 comprende il segnaposto SessionHost (NF-08, AG-06; qa M6)' {
    BeforeAll {
        $script:publishPath = Join-Path (Get-TestScriptsFolder) 'publish-station.ps1'
        $script:publishAst = Get-TestScriptAst -Path $script:publishPath
        $script:publishContent = Get-Content -LiteralPath $script:publishPath -Raw
    }

    It 'pubblica src/Underdome.SessionHost nella sottocartella SessionHost, come agente e shell (framework-dependent)' {
        $script:publishContent | Should -Match "Path\s*=\s*'src/Underdome\.SessionHost';\s*Output\s*=\s*\`$sessionHostOut"
        $script:publishContent | Should -Match "\`$sessionHostOut\s*=\s*Join-Path\s+-Path\s+\`$output\s+-ChildPath\s+'SessionHost'"
        Test-AstHasCommand -Ast $script:publishAst -CommandName 'dotnet' -ArgumentsPattern '--self-contained false' | Should -BeTrue
    }

    It 'toglie appsettings.Local.json e appsettings.Development.json anche dalla cartella SessionHost' {
        $script:publishContent | Should -Match "foreach\s*\(\`$folder in @\(\`$agentOut, \`$shellOut, \`$sessionHostOut\)\)"
    }

    It 'il nome della cartella coincide con il componente SessionHost di scripts/station/UnderdomeStation.psd1' {
        $station = Import-PowerShellDataFile -LiteralPath (Join-Path (Get-TestScriptsFolder) 'station/UnderdomeStation.psd1')
        $station.Components.SessionHost | Should -Be 'SessionHost'
        $station.SessionHostExecutable | Should -Be 'Underdome.SessionHost.exe'
    }
}
