# Configurazione di Pester (>= 6.0, Q22) usata da scripts/test.ps1 (piano 004).
# I percorsi sono relativi alla radice del repository: test.ps1 vi si sposta prima di Invoke-Pester.
# I test analizzano (AST, lettura dei file) o simulano (Mock): non eseguono script di lockdown
# né gli script di installazione della postazione (scripts/station, piano 046).
@{
    Run        = @{
        Path     = @('scripts/tests', 'scripts/lockdown', 'scripts/station')
        PassThru = $true
        Exit     = $false
    }
    Output     = @{
        Verbosity = 'Detailed'
    }
    TestResult = @{
        Enabled      = $true
        OutputFormat = 'NUnitXml'
        OutputPath   = 'TestResults/pester.xml'
    }
}
