# Impostazioni di PSScriptAnalyzer per scripts/ (Q22, piano 004).
# Usate da scripts/test.ps1: qualunque risultato di gravità Warning o Error fa fallire i test.
@{
    # Regole predefinite, solo le gravità che bloccano.
    Severity     = @('Error', 'Warning')

    # PSUseBOMForUnicodeEncodedFile: la decisione Q03 vuole UTF-8 senza BOM ovunque, anche per
    # PowerShell, perché usiamo solo PowerShell 7 (che legge UTF-8 senza BOM per default).
    # La regola esiste per Windows PowerShell 5.1 e contraddirebbe Q03 su ogni file con accenti.
    #
    # PSAvoidUsingWriteHost NON è escluso qui: test.ps1 lo esclude solo per gli script di build
    # in scripts/*.ps1 (build, test, ci, dev, common, setup-claude), che scrivono l'avanzamento
    # per l'utente sulla console. scripts/tests e scripts/lockdown restano con le regole complete.
    ExcludeRules = @(
        'PSUseBOMForUnicodeEncodedFile'
    )
}
