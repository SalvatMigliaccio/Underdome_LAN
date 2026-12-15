#Requires -Version 7.4
# Test Pester (>= 6.0) di convenzione per scripts/station (piano 046).
# REGOLA 6 di CLAUDE.md: analizzano gli script con l'AST o leggono i file; non eseguono nulla.

BeforeDiscovery {
    $script:stationScripts = @(
        Get-ChildItem -Path (Join-Path $PSScriptRoot '..') -Filter '*.ps1' -File |
            Sort-Object -Property Name |
            ForEach-Object { @{ Name = $_.Name; Path = $_.FullName } }
    )
}

BeforeAll {
    . (Join-Path -Path $PSScriptRoot -ChildPath 'StationTestSupport.ps1')
}

Describe 'Regola 6 / D-15 convenzioni degli script della postazione' -ForEach $script:stationScripts {
    It '<Name> dichiara [CmdletBinding(SupportsShouldProcess, ConfirmImpact = High)]' {
        $ast = Get-StationScriptAst -Path $Path
        $binding = @($ast.ParamBlock.Attributes | Where-Object { $_.TypeName.Name -eq 'CmdletBinding' })
        $binding.Count | Should -Be 1
        @($binding[0].NamedArguments.ArgumentName) | Should -Contain 'SupportsShouldProcess'
        $impact = @($binding[0].NamedArguments | Where-Object { $_.ArgumentName -eq 'ConfirmImpact' })
        $impact.Count | Should -Be 1
        $impact[0].Argument.Extent.Text | Should -Match 'High'
    }

    It '<Name> dichiara #Requires -Version 7 e imposta StrictMode Latest ed ErrorActionPreference Stop' {
        $ast = Get-StationScriptAst -Path $Path
        $ast.ScriptRequirements.RequiredPSVersion.Major | Should -BeGreaterOrEqual 7
        $content = Get-Content -LiteralPath $Path -Raw
        $content | Should -Match '(?m)^Set-StrictMode -Version Latest'
        $content | Should -Match "(?m)^\`$ErrorActionPreference = 'Stop'"
    }

    It '<Name> controlla i privilegi di amministratore prima di tutto, senza elevarsi da solo' {
        $ast = Get-StationScriptAst -Path $Path
        $topLevel = @($ast.EndBlock.Statements | Where-Object { $_ -isnot [System.Management.Automation.Language.FunctionDefinitionAst] })
        # Prima istruzione dopo Set-StrictMode e $ErrorActionPreference: il controllo dell'amministratore.
        $topLevel[2].Extent.Text | Should -Match 'Test-IsAdministrator'
        Get-Content -LiteralPath $Path -Raw | Should -Not -Match '(?i)-Verb\s+RunAs'
    }

    It '<Name> non contiene segreti, codici di registrazione o indirizzi del server' {
        $content = Get-Content -LiteralPath $Path -Raw
        $content | Should -Not -Match '(?i)https?://'
        $content | Should -Not -Match '(?i)--code\b|enrollment-code|ConvertTo-SecureString|-AsPlainText'
        $content | Should -Not -MatchExactly '(?<![\w-])[A-Z0-9]{4}-[A-Z0-9]{4}(?![\w-])' -Because 'nessun codice di registrazione d''esempio'
    }

    It '<Name> non contiene percorsi con lettera di unità fissa (NF-09)' {
        Get-Content -LiteralPath $Path -Raw | Should -Not -Match '(?<![\w$])[A-Za-z]:[\\/]'
    }
}

Describe 'D-15 avvertenza PC di sviluppo' {
    It 'scripts/station/README.md esiste e vieta l esecuzione sul PC di sviluppo' {
        $readme = Join-Path (Get-StationScriptFolder) 'README.md'
        $readme | Should -Exist
        Get-Content -LiteralPath $readme -Raw | Should -Match 'Non eseguire mai sul PC di sviluppo'
    }

    It 'le impostazioni in UnderdomeStation.psd1 si leggono e contengono le azioni di ripristino (AG-01)' {
        $settings = Import-PowerShellDataFile -LiteralPath (Join-Path (Get-StationScriptFolder) 'UnderdomeStation.psd1')
        $settings.Service.RecoveryActions | Should -Match '^restart/\d+(/restart/\d+)+$'
        $settings.Service.RecoveryResetSeconds | Should -BeGreaterThan 0
        $settings.EventSources | Should -Be @('Underdome.Agent', 'Underdome.Shell')
    }
}
