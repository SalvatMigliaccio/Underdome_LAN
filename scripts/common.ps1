#Requires -Version 7.4
<#
.SYNOPSIS
  Funzioni condivise dagli script del repository (build, test, ci, dev).
.DESCRIPTION
  Va caricato con il dot-sourcing: . (Join-Path $PSScriptRoot 'common.ps1').
  Non installa nulla e non modifica il sistema: controlla i prerequisiti ed esegue
  comandi nativi fermandosi al primo errore (piano 004, D-03).
.EXAMPLE
  . (Join-Path $PSScriptRoot 'common.ps1')
  Invoke-Native -Step 'dotnet build' -ScriptBlock { dotnet build Underdome.sln }
#>
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-RepoRoot {
    <#
    .SYNOPSIS
      Percorso della radice del repository (cartella padre di scripts/).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param()
    (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
}

function Get-RepoTempDirectoryPath {
    <#
    .SYNOPSIS
      Percorso della cartella dei temporanei delle corse: <radice del repository>\.tmp.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param()
    Join-Path (Get-RepoRoot) '.tmp'
}

function Use-RepoTempDirectory {
    <#
    .SYNOPSIS
      Crea <radice del repository>\.tmp e vi punta TEMP e TMP, solo per il processo corrente.
    .DESCRIPTION
      Cambia solo $env:TEMP e $env:TMP del processo dello script: li ereditano i processi figli
      (dotnet test, npm, Pester), mentre le variabili di utente e di sistema restano invariate.
      Restituisce i valori originali, da passare a Restore-TempEnvironment in un blocco finally.
      Serve a non riempire il disco di sistema con database, certificati e cartelle dei test
      (piano 004, §11).
    .EXAMPLE
      $tempState = Use-RepoTempDirectory
      try { dotnet test } finally { Restore-TempEnvironment -State $tempState }
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param()
    $path = Get-RepoTempDirectoryPath
    if (Test-Path -LiteralPath $path) {
        $item = Get-Item -LiteralPath $path -Force
        if (-not $item.PSIsContainer -or ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
            throw "'$path' esiste ma non è una cartella normale (file o collegamento): rimuovilo a mano."
        }
    }
    else {
        $null = New-Item -ItemType Directory -Path $path -Force
    }
    $state = [pscustomobject]@{
        Path         = $path
        OriginalTemp = $env:TEMP
        OriginalTmp  = $env:TMP
    }
    $env:TEMP = $path
    $env:TMP = $path
    Write-Verbose "TEMP e TMP del processo: $path"
    $state
}

function Restore-TempEnvironment {
    <#
    .SYNOPSIS
      Rimette TEMP e TMP del processo ai valori salvati da Use-RepoTempDirectory.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][AllowNull()][pscustomobject]$State)
    if ($null -eq $State) { return }
    # Assegnare $null a una variabile d'ambiente la rimuove dal processo (se all'inizio non c'era).
    $env:TEMP = $State.OriginalTemp
    $env:TMP = $State.OriginalTmp
}

function Remove-RepoTempItem {
    <#
    .SYNOPSIS
      Cancella un elemento di .tmp senza mai seguire collegamenti (junction o link simbolici).
    .DESCRIPTION
      Un collegamento viene rimosso come tale, senza toccare la destinazione, che può stare fuori
      dal repository. Le cartelle normali si svuotano ricorsivamente con la stessa regola.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)][System.IO.FileSystemInfo]$Item)
    if (-not $PSCmdlet.ShouldProcess($Item.FullName, 'Cancellazione')) { return }
    if ($Item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
        $Item.Delete()
        return
    }
    if ($Item -is [System.IO.DirectoryInfo]) {
        foreach ($child in @($Item.EnumerateFileSystemInfos())) {
            Remove-RepoTempItem -Item $child
        }
        $Item.Delete()
        return
    }
    $Item.Attributes = [System.IO.FileAttributes]::Normal
    $Item.Delete()
}

function Clear-RepoTempDirectory {
    <#
    .SYNOPSIS
      Svuota <radice del repository>\.tmp senza cancellare nulla fuori da quella cartella.
    .DESCRIPTION
      Cancella solo il contenuto di .tmp (la cartella resta). I collegamenti dentro .tmp si
      rimuovono senza seguirli. Se .tmp è a sua volta un collegamento non tocca nulla.
      Non lancia eccezioni: gli elementi ancora in uso (per esempio da un processo rimasto vivo)
      restano e vengono segnalati con un avviso, così il blocco finally che la chiama non cambia
      l'esito della corsa.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param()
    $path = Get-RepoTempDirectoryPath
    if (-not (Test-Path -LiteralPath $path)) { return }
    $directory = Get-Item -LiteralPath $path -Force
    if (-not $directory.PSIsContainer -or ($directory.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
        Write-Warning "'$path' non è una cartella normale: non viene svuotata."
        return
    }
    if (-not $PSCmdlet.ShouldProcess($path, 'Svuotamento della cartella dei temporanei')) { return }
    $left = 0
    foreach ($child in @($directory.EnumerateFileSystemInfos())) {
        try {
            Remove-RepoTempItem -Item $child
        }
        catch {
            $left++
            Write-Verbose "Non cancellato: $($child.FullName) ($($_.Exception.Message))"
        }
    }
    if ($left -gt 0) {
        Write-Warning "${left} elementi in '$path' non sono stati cancellati (forse in uso): verranno ripuliti alla prossima corsa."
    }
}

function Invoke-Native {
    <#
    .SYNOPSIS
      Esegue un blocco con comandi nativi e lancia un'eccezione se il codice di uscita non è 0.
    .DESCRIPTION
      Scrive "==> <passo>", esegue il blocco e controlla $LASTEXITCODE. È una doppia
      protezione rispetto a $PSNativeCommandUseErrorActionPreference: l'eccezione cita
      sempre il passo e il codice di uscita.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][scriptblock]$ScriptBlock,
        [Parameter(Mandatory)][string]$Step
    )
    Write-Host "==> $Step" -ForegroundColor Cyan
    Set-Variable -Name LASTEXITCODE -Value 0 -Scope Global
    try {
        & $ScriptBlock | Out-Host
    }
    catch [System.Management.Automation.NativeCommandExitException] {
        throw "Passo '$Step' fallito con codice di uscita $($_.Exception.ExitCode)."
    }
    catch {
        throw "Passo '$Step' fallito: $($_.Exception.Message)"
    }
    $exitCode = Get-Variable -Name LASTEXITCODE -Scope Global -ValueOnly
    if ($exitCode -ne 0) {
        throw "Passo '$Step' fallito con codice di uscita $exitCode."
    }
}

function Get-ToolVersion {
    <#
    .SYNOPSIS
      Versione di uno strumento a riga di comando, letta da "<strumento> --version".
      Restituisce $null se la versione non si può leggere.
    #>
    [CmdletBinding()]
    [OutputType([version])]
    param([Parameter(Mandatory)][string]$Name)
    try {
        $output = @(& $Name --version 2>$null)
    }
    catch {
        return $null
    }
    if ($LASTEXITCODE -ne 0 -or $output.Count -eq 0) { return $null }
    $raw = [string]$output[0]
    if ([string]$raw -match '(\d+)\.(\d+)\.(\d+)') {
        return [version]::new([int]$Matches[1], [int]$Matches[2], [int]$Matches[3])
    }
    return $null
}

function Get-ToolRequirement {
    <#
    .SYNOPSIS
      Versione minima e indicazione di installazione per dotnet, node e npm.
    .DESCRIPTION
      Le versioni minime vengono dai file del repository quando esistono
      (global.json per .NET, web/.nvmrc per Node, Q05 e Q12), così c'è una sola fonte.
    #>
    [CmdletBinding()]
    [OutputType([hashtable])]
    param([Parameter(Mandatory)][ValidateSet('dotnet', 'node', 'npm')][string]$Name)
    $root = Get-RepoRoot
    switch ($Name) {
        'dotnet' {
            $minimum = [version]'10.0'
            $globalJson = Join-Path $root 'global.json'
            if (Test-Path -LiteralPath $globalJson) {
                $sdk = [version](Get-Content -LiteralPath $globalJson -Raw | ConvertFrom-Json).sdk.version
                $minimum = [version]::new($sdk.Major, $sdk.Minor)
            }
            return @{
                MinimumVersion = $minimum
                Hint           = "Installa .NET SDK $minimum (la versione indicata in global.json) da https://dotnet.microsoft.com/download."
            }
        }
        'node' {
            $minimum = [version]'26.0'
            $nvmrc = Join-Path $root 'web/.nvmrc'
            if (Test-Path -LiteralPath $nvmrc) {
                $major = (Get-Content -LiteralPath $nvmrc -Raw).Trim().TrimStart('v')
                $minimum = [version]::new([int]($major -split '\.')[0], 0)
            }
            return @{
                MinimumVersion = $minimum
                Hint           = "Installa Node.js $($minimum.Major) (vedi web/.nvmrc) da https://nodejs.org."
            }
        }
        'npm' {
            return @{
                MinimumVersion = [version]'10.0'
                Hint           = 'npm è incluso in Node.js: reinstalla Node.js (vedi web/.nvmrc) da https://nodejs.org.'
            }
        }
    }
}

function Assert-Tool {
    <#
    .SYNOPSIS
      Si ferma con un messaggio in italiano se uno strumento manca o è troppo vecchio.
      Non installa nulla: l'installazione la fa l'utente.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][ValidateSet('dotnet', 'node', 'npm')][string]$Name,
        [version]$MinimumVersion
    )
    $requirement = Get-ToolRequirement -Name $Name
    if ($null -eq $MinimumVersion) { $MinimumVersion = $requirement.MinimumVersion }

    $command = Get-Command -Name $Name -CommandType Application -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($null -eq $command) {
        throw "Prerequisito mancante: '$Name' non è nel PATH. $($requirement.Hint)"
    }
    $version = Get-ToolVersion -Name $Name
    if ($null -eq $version) {
        throw "Prerequisito non utilizzabile: '$Name --version' non risponde con una versione. $($requirement.Hint)"
    }
    if ($version -lt $MinimumVersion) {
        throw "Prerequisito troppo vecchio: $Name $version, serve almeno $MinimumVersion. $($requirement.Hint)"
    }
    Write-Verbose "$Name $version (minimo $MinimumVersion)"
}

function Assert-PSModuleVersion {
    <#
    .SYNOPSIS
      Si ferma se un modulo PowerShell manca o è più vecchio del minimo. Non lo installa.
    #>
    [CmdletBinding()]
    [OutputType([psmoduleinfo])]
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][version]$MinimumVersion
    )
    $hint = "Installalo tu con: Install-PSResource $Name -Scope CurrentUser (gli script non installano nulla)."
    $module = Get-Module -Name $Name -ListAvailable |
        Sort-Object -Property Version -Descending |
        Select-Object -First 1
    if ($null -eq $module) {
        throw "Modulo PowerShell mancante: $Name (serve almeno $MinimumVersion). $hint"
    }
    if ([version]$module.Version -lt $MinimumVersion) {
        throw "Modulo PowerShell troppo vecchio: $Name $($module.Version), serve almeno $MinimumVersion. $hint"
    }
    $module
}

function Assert-PesterVersion {
    <#
    .SYNOPSIS
      Pester >= 6.0 (Q22).
    #>
    [CmdletBinding()]
    [OutputType([psmoduleinfo])]
    param()
    Assert-PSModuleVersion -Name 'Pester' -MinimumVersion ([version]'6.0')
}

function Assert-ScriptAnalyzer {
    <#
    .SYNOPSIS
      PSScriptAnalyzer obbligatorio in test.ps1 (Q22).
    #>
    [CmdletBinding()]
    [OutputType([psmoduleinfo])]
    param()
    Assert-PSModuleVersion -Name 'PSScriptAnalyzer' -MinimumVersion ([version]'1.21')
}

function Get-ScriptAnalyzerConfiguration {
    <#
    .SYNOPSIS
      Impostazioni per Invoke-ScriptAnalyzer lette da un file .psd1, con i tipi che il modulo vuole.
    .DESCRIPTION
      PSScriptAnalyzer accetta per -Settings solo valori string[] per ExcludeRules, IncludeRules e
      Severity: gli array letti da Import-PowerShellDataFile o costruiti con @() sono object[] e
      il modulo li rifiuta ("has the wrong data type"). Qui si convertono esplicitamente.
      -AdditionalExcludeRules aggiunge regole escluse solo per questa chiamata (piano 004).
    #>
    [CmdletBinding()]
    [OutputType([hashtable])]
    param(
        [Parameter(Mandatory)][string]$Path,
        [string[]]$AdditionalExcludeRules = @()
    )
    $data = Import-PowerShellDataFile -LiteralPath $Path
    $settings = @{}
    foreach ($key in $data.Keys) { $settings[$key] = $data[$key] }
    foreach ($key in @('ExcludeRules', 'IncludeRules', 'Severity')) {
        if ($settings.ContainsKey($key)) {
            $settings[$key] = [string[]]@($settings[$key] | Where-Object { $_ })
        }
    }
    if ($AdditionalExcludeRules.Count -gt 0) {
        $existing = if ($settings.ContainsKey('ExcludeRules')) { $settings['ExcludeRules'] } else { @() }
        $settings['ExcludeRules'] = [string[]]@(@($existing) + $AdditionalExcludeRules |
                Where-Object { $_ } | Select-Object -Unique)
    }
    $settings
}

function Format-Duration {
    <#
    .SYNOPSIS
      Durata in formato hh:mm:ss per i riepiloghi.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][timespan]$Duration)
    $Duration.ToString('hh\:mm\:ss')
}
