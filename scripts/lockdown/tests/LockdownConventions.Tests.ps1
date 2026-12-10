#Requires -Version 7.4
# Test Pester (>= 6.0) di convenzione per scripts/lockdown (piano 004).
# REGOLA 6 di CLAUDE.md: questi test analizzano gli script con l'AST o leggono i file;
# non eseguono MAI uno script di lockdown e non toccano utenti, registro, criteri o servizi.

BeforeDiscovery {
    $script:lockdownScripts = @(
        Get-ChildItem -Path (Join-Path $PSScriptRoot '..') -Filter '*.ps1' -File -Recurse |
            Where-Object { $_.Name -notlike '*.Tests.ps1' } |
            Sort-Object -Property FullName |
            ForEach-Object { @{ Name = $_.Name; Path = $_.FullName } }
    )
}

BeforeAll {
    function Get-LockdownFolder {
        (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
    }

    function Get-LockdownScriptAst {
        param([Parameter(Mandatory)][string]$Path)
        $tokens = $null
        $parseErrors = $null
        # Solo analisi sintattica: ParseFile non esegue nulla.
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$tokens, [ref]$parseErrors)
        if (@($parseErrors).Count -gt 0) {
            throw "Errori di sintassi in ${Path}: $(@($parseErrors | ForEach-Object { $_.Message }) -join '; ')"
        }
        $ast
    }
}

# Oggi in scripts/lockdown non ci sono script (arrivano in M6): zero casi, previsto.
# Pester 6 rifiuta un -ForEach vuoto se non lo si dichiara con -AllowNullOrEmptyForEach.
Describe 'SC-01 / D-15 convenzioni degli script di lockdown' -ForEach $script:lockdownScripts -AllowNullOrEmptyForEach {
    It '<Name> dichiara [CmdletBinding(SupportsShouldProcess)] (supporta -WhatIf)' {
        $ast = Get-LockdownScriptAst -Path $Path
        $ast.ParamBlock | Should -Not -BeNullOrEmpty
        $binding = @($ast.ParamBlock.Attributes | Where-Object { $_.TypeName.Name -eq 'CmdletBinding' })
        $binding.Count | Should -Be 1
        @($binding[0].NamedArguments.ArgumentName) | Should -Contain 'SupportsShouldProcess'
    }

    It '<Name> dichiara #Requires -Version 7 o successiva' {
        $ast = Get-LockdownScriptAst -Path $Path
        $ast.ScriptRequirements | Should -Not -BeNullOrEmpty
        $ast.ScriptRequirements.RequiredPSVersion.Major | Should -BeGreaterOrEqual 7
    }

    It '<Name> imposta Set-StrictMode -Version Latest' {
        $ast = Get-LockdownScriptAst -Path $Path
        $strict = $ast.FindAll({
                param($node)
                $node -is [System.Management.Automation.Language.CommandAst] -and
                $node.GetCommandName() -eq 'Set-StrictMode'
            }, $true) | Where-Object { $_.Extent.Text -match '-Version\s+Latest' }
        @($strict).Count | Should -BeGreaterThan 0
    }
}

Describe 'D-15 avvertenza PC di sviluppo' {
    It 'scripts/lockdown/README.md esiste e vieta l esecuzione sul PC di sviluppo' {
        $readme = Join-Path (Get-LockdownFolder) 'README.md'
        $readme | Should -Exist
        Get-Content -LiteralPath $readme -Raw | Should -Match 'Non eseguire mai sul PC di sviluppo'
    }
}
