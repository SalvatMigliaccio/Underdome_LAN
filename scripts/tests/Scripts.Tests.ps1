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
