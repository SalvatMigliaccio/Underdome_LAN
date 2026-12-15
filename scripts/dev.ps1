#Requires -Version 7.4
<#
.SYNOPSIS
  Avvia l'ambiente di sviluppo locale: server, pannello, frontend postazione, FakeAgent e postazione locale (D-03, Q24, Q52, piani 028 e 046).
.DESCRIPTION
  Per ogni componente scelto apre una finestra PowerShell separata (si chiudono una per una):
    - Server:    dotnet watch su src/Underdome.Server (URL da appsettings.Development.json);
    - Panel:     vite dev del pacchetto @underdome/panel (porta da web/panel/vite.config.ts);
    - Client:    vite dev del pacchetto @underdome/client-ui;
    - PanelTest: avvia Server + Panel, verifica/crea un operatore Admin di sviluppo (-EnsureAdmin
                 attivo per default, disattivabile con -EnsureAdmin:$false) e può lanciare uno o
                 più FakeAgent interattivi (-FakeAgents).
    - Station:   postazione vera sul PC di sviluppo (piano 046): server (solo se non risponde già),
                 build di client-ui, build Debug di agente e shell, agente da console in una finestra con
                 DOTNET_ENVIRONMENT=Development (SessionMode CurrentUser), che avvia la shell compilata
                 con Shell:ClientUiDirectory = web/client-ui/dist. Nessuna installazione, nessun privilegio:
                 solo la prima registrazione (codice generato con 'admin enrollment-code') richiede
                 PowerShell come Amministratore (D-29), e il codice passa a 'enroll' solo su stdin.
  Nessuna porta, nessun PIN e nessun percorso con lettera di unità è scritto qui (NF-09, SC-14):
  gli URL vengono letti dai file di configurazione dei progetti.
  Avvia solo processi di sviluppo nella sessione dell'utente; con -WhatIf non avvia nulla, non
  esegue richieste di rete e non legge da console.
  Non usa Use-RepoTempDirectory (piano 004, §11): i processi avviati vivono più a lungo dello
  script, quindi non c'è un momento sicuro per svuotare .tmp né per ripristinare TEMP.
.PARAMETER Only
  All (predefinito), Server, Panel, Client, PanelTest o Station.
.PARAMETER FakeAgents
  Numeri di postazione (1..99, senza duplicati) per cui avviare finestre interattive di
  tools/Underdome.FakeAgent con cache token DPAPI CurrentUser in %LOCALAPPDATA%\Underdome\FakeAgent.Dev.
  Il FakeAgent viene compilato una sola volta (dotnet build) e le finestre usano --no-build.
  Se il token manca, il codice monouso generato con 'admin enrollment-code' passa al FakeAgent solo
  nella variabile d'ambiente UNDERDOME_FAKEAGENT_ENROLLMENT_CODE della sua finestra (--code-env),
  mai sulla riga di comando né a video (SC-13, piano 033).
  Con -WhatIf stampa il comando pronto per ogni postazione, con --code-env se il token manca
  (nessun codice generato, nessuna richiesta di rete, nessun Read-Host).
.PARAMETER EnsureAdmin
  Verifica con 'admin operators' che esista almeno un operatore Admin attivo; se manca, chiede
  nome e PIN in modo nascosto (-AsSecureString) e lo passa solo su stdin (--pin-stdin).
  La lunghezza ammessa del PIN viene da Panel:Auth:MinPinLength/MaxPinLength di appsettings.json
  (con override di appsettings.Development.json); il server resta l'autorità (NF-09, piano 033).
  Attivo automaticamente con -Only PanelTest (disattivabile con -EnsureAdmin:$false).
.PARAMETER NoAutoCleanup
  Passa --no-auto-cleanup ai FakeAgent avviati, per testare manualmente clean-ok / clean-fail.
.PARAMETER StationNumber
  Con -Only Station: numero di postazione (1..99) da assegnare all'agente di sviluppo alla prima
  registrazione. Serve solo se l'agente non è ancora registrato (manca agent.settings.json nella
  cartella Agent:DataDirectory di src/Underdome.Agent/appsettings.Development.json).
.PARAMETER HealthTimeoutSeconds
  Tempo massimo di attesa di /health sul server HTTPS prima di invocare la CLI admin o FakeAgent (predefinito 45 s).
.EXAMPLE
  ./scripts/dev.ps1
.EXAMPLE
  ./scripts/dev.ps1 -Only Panel
.EXAMPLE
  ./scripts/dev.ps1 -Only PanelTest -FakeAgents 1,2,7
.EXAMPLE
  ./scripts/dev.ps1 -Only PanelTest -FakeAgents 1,2,7 -WhatIf
.EXAMPLE
  ./scripts/dev.ps1 -Only Station -StationNumber 11 -WhatIf
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateSet('All', 'Server', 'Panel', 'Client', 'PanelTest', 'Station')][string]$Only = 'All',
    [ValidateRange(1, 99)][int[]]$FakeAgents = @(),
    [switch]$EnsureAdmin,
    [switch]$NoAutoCleanup,
    [ValidateRange(1, 99)][int]$StationNumber,
    [ValidateRange(5, 300)][int]$HealthTimeoutSeconds = 45
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
. (Join-Path -Path $PSScriptRoot -ChildPath 'common.ps1')

function Get-DevServerUrl {
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][string]$RepoRoot)

    $settingsPath = Join-Path -Path $RepoRoot -ChildPath 'src/Underdome.Server/appsettings.Development.json'
    if (-not (Test-Path -LiteralPath $settingsPath)) {
        throw "File di configurazione non trovato: '$settingsPath'."
    }
    $config = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
    $url = [string]$config.Kestrel.Endpoints.Https.Url
    if ([string]::IsNullOrWhiteSpace($url)) {
        throw "Kestrel:Endpoints:Https:Url non configurato in '$settingsPath'."
    }
    $url.TrimEnd('/')
}

function Get-DevPanelUrl {
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][string]$RepoRoot)

    $viteConfigPath = Join-Path -Path $RepoRoot -ChildPath 'web/panel/vite.config.ts'
    if (-not (Test-Path -LiteralPath $viteConfigPath)) {
        return ''
    }
    $content = Get-Content -LiteralPath $viteConfigPath -Raw
    if ($content -match '(?m)^\s*port:\s*(\d+)') {
        return "http://localhost:$($Matches[1])"
    }
    ''
}

function Get-DevPinPolicy {
    <#
    .SYNOPSIS
      Legge Panel:Auth:MinPinLength/MaxPinLength da appsettings.json con override di
      appsettings.Development.json (NF-09, piano 033). Il server resta l'autorità: override in
      appsettings.Local.json o variabili d'ambiente non sono letti qui.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory)][string]$RepoRoot)

    $basePath = Join-Path -Path $RepoRoot -ChildPath 'src/Underdome.Server/appsettings.json'
    $developmentPath = Join-Path -Path $RepoRoot -ChildPath 'src/Underdome.Server/appsettings.Development.json'
    if (-not (Test-Path -LiteralPath $basePath)) {
        throw "File di configurazione non trovato: '$basePath'."
    }

    $values = @{ MinPinLength = $null; MaxPinLength = $null }
    foreach ($path in @($basePath, $developmentPath)) {
        if (-not (Test-Path -LiteralPath $path)) {
            continue
        }
        $config = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
        # Accesso con PSObject.Properties: con Set-StrictMode Latest una proprietà assente lancerebbe.
        $panel = $config.PSObject.Properties['Panel']
        if ($null -eq $panel -or $null -eq $panel.Value) {
            continue
        }
        $auth = $panel.Value.PSObject.Properties['Auth']
        if ($null -eq $auth -or $null -eq $auth.Value) {
            continue
        }
        foreach ($key in @('MinPinLength', 'MaxPinLength')) {
            $property = $auth.Value.PSObject.Properties[$key]
            if ($null -ne $property) {
                $values[$key] = $property.Value
            }
        }
    }

    foreach ($key in @('MinPinLength', 'MaxPinLength')) {
        $value = $values[$key]
        if ($null -eq $value) {
            throw "Panel:Auth:$key non configurato in '$basePath' né in '$developmentPath'."
        }
        if (-not ($value -is [int] -or $value -is [long]) -or $value -lt 1 -or $value -gt [int]::MaxValue) {
            throw "Panel:Auth:$key deve essere un intero >= 1 (trovato: '$value')."
        }
    }
    $minLength = [int]$values['MinPinLength']
    $maxLength = [int]$values['MaxPinLength']
    if ($minLength -gt $maxLength) {
        throw "Configurazione del PIN incoerente: Panel:Auth:MinPinLength ($minLength) è maggiore di Panel:Auth:MaxPinLength ($maxLength)."
    }
    [pscustomobject]@{ MinLength = $minLength; MaxLength = $maxLength }
}

function Format-SingleQuotedArgument {
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][string]$Value)

    "'" + ($Value -replace "'", "''") + "'"
}

function Get-FakeAgentCommand {
    <#
    .SYNOPSIS
      Compone il comando del FakeAgent per una finestra PowerShell (sempre con --no-build: la
      compilazione unica avviene prima di aprire le finestre).
    .DESCRIPTION
      Con -UseEnrollmentCodeVariable il comando contiene solo '--code-env <NOME>', mai il valore
      del codice (SC-13, piano 033), e dopo la chiusura del FakeAgent rimuove la variabile anche
      dall'ambiente della finestra (che resta aperta con -NoExit).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$ServerUrl,
        [Parameter(Mandatory)][string]$Mac,
        [Parameter(Mandatory)][string]$TokenFile,
        [switch]$UseEnrollmentCodeVariable,
        [ValidatePattern('^[A-Z][A-Z0-9_]{0,63}$')][string]$EnrollmentCodeVariable = 'UNDERDOME_FAKEAGENT_ENROLLMENT_CODE',
        [switch]$NoAutoCleanup
    )

    $parts = [System.Collections.Generic.List[string]]::new()
    foreach ($part in @(
            'dotnet', 'run', '--project', 'tools/Underdome.FakeAgent', '--no-build', '--',
            '--server', (Format-SingleQuotedArgument -Value $ServerUrl),
            '--mac', (Format-SingleQuotedArgument -Value $Mac),
            '--trust-dev-certificate',
            '--token-file', (Format-SingleQuotedArgument -Value $TokenFile)
        )) {
        $parts.Add($part)
    }
    if ($UseEnrollmentCodeVariable) {
        $parts.Add('--code-env')
        $parts.Add($EnrollmentCodeVariable)
    }
    if ($NoAutoCleanup) {
        $parts.Add('--no-auto-cleanup')
    }
    $command = $parts -join ' '
    if ($UseEnrollmentCodeVariable) {
        $command += "; Remove-Item -Path Env:$EnrollmentCodeVariable -ErrorAction SilentlyContinue"
    }
    $command
}

function Wait-ServerHealth {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$ServerUrl,
        [Parameter(Mandatory)][int]$TimeoutSeconds
    )

    $serverUri = [uri]$ServerUrl
    if (-not $serverUri.IsLoopback) {
        throw "L'attesa di readiness con certificato dev è consentita solo su localhost/loopback (ricevuto: $ServerUrl)."
    }

    $healthUrl = "$ServerUrl/health"
    Write-Host "Attesa readiness del server su $healthUrl (timeout ${TimeoutSeconds}s)..." -ForegroundColor Cyan
    $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($stopwatch.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        try {
            $response = Invoke-WebRequest -Uri $healthUrl -Method Get -SkipCertificateCheck -TimeoutSec 3 -ErrorAction Stop
            if ($response.StatusCode -eq 200) {
                Write-Host "Server pronto su $ServerUrl." -ForegroundColor Green
                return
            }
        }
        catch {
            Write-Verbose "Server non ancora pronto: $($_.Exception.Message)"
        }
        Start-Sleep -Seconds 1
    }

    throw "Il server non ha risposto su $healthUrl entro ${TimeoutSeconds}s. Controlla la finestra 'Underdome dev - Server' e verifica di aver eseguito 'dotnet dev-certs https --trust'."
}

function Invoke-ServerAdminCli {
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)][string]$RepoRoot,
        [Parameter(Mandatory)][string[]]$AdminArguments,
        [securestring]$StdinSecret
    )

    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = 'dotnet'
    $startInfo.WorkingDirectory = $RepoRoot
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.RedirectStandardInput = ($null -ne $StdinSecret)
    $startInfo.CreateNoWindow = $true

    $startInfo.ArgumentList.Add('run')
    $startInfo.ArgumentList.Add('--project')
    $startInfo.ArgumentList.Add('src/Underdome.Server')
    $startInfo.ArgumentList.Add('--no-build')
    $startInfo.ArgumentList.Add('--')
    $startInfo.ArgumentList.Add('admin')
    foreach ($arg in $AdminArguments) {
        $startInfo.ArgumentList.Add($arg)
    }

    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $startInfo
    try {
        $null = $process.Start()
        if ($null -ne $StdinSecret) {
            $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($StdinSecret)
            try {
                $plain = [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
                $process.StandardInput.WriteLine($plain)
                $process.StandardInput.Flush()
                $process.StandardInput.Close()
            }
            finally {
                [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
                # La stringa gestita non si può azzerare (immutabile, gestita dal GC): si toglie
                # solo il riferimento, così resta in memoria il meno possibile (limite noto).
                $plain = $null
            }
        }
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        [pscustomobject]@{
            ExitCode = $process.ExitCode
            StdOut   = $stdoutTask.GetAwaiter().GetResult()
            StdErr   = $stderrTask.GetAwaiter().GetResult()
        }
    }
    finally {
        $process.Dispose()
    }
}

function Test-DevServerReady {
    <#
    .SYNOPSIS
      Una sola prova di /health sul server di sviluppo (solo loopback): vero se risponde 200.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param([Parameter(Mandatory)][string]$ServerUrl)

    if (-not ([uri]$ServerUrl).IsLoopback) {
        return $false
    }
    try {
        $response = Invoke-WebRequest -Uri "$ServerUrl/health" -Method Get -SkipCertificateCheck -TimeoutSec 3 -ErrorAction Stop
        return $response.StatusCode -eq 200
    }
    catch {
        Write-Verbose "Server non attivo: $($_.Exception.Message)"
        return $false
    }
}

function Get-DevAgentDataDirectory {
    <#
    .SYNOPSIS
      Agent:DataDirectory di src/Underdome.Agent/appsettings.Development.json, con le variabili espanse
      (NF-09, piano 046): lì 'enroll' scrive agent.settings.json.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][string]$RepoRoot)

    $settingsPath = Join-Path -Path $RepoRoot -ChildPath 'src/Underdome.Agent/appsettings.Development.json'
    if (-not (Test-Path -LiteralPath $settingsPath)) {
        throw "File di configurazione non trovato: '$settingsPath'."
    }
    $config = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
    $agent = $config.PSObject.Properties['Agent']
    $value = if ($null -ne $agent -and $null -ne $agent.Value.PSObject.Properties['DataDirectory']) { [string]$agent.Value.DataDirectory } else { '' }
    $expanded = [Environment]::ExpandEnvironmentVariables($value.Trim())
    if ([string]::IsNullOrWhiteSpace($expanded) -or -not [System.IO.Path]::IsPathFullyQualified($expanded)) {
        throw "Agent:DataDirectory mancante o non assoluto in '$settingsPath'."
    }
    $expanded
}

function Find-DevProjectExecutable {
    <#
    .SYNOPSIS
      Eseguibile compilato in Debug di un progetto (bin/Debug/<framework>/<nome>.exe), senza scrivere
      il framework nello script. Il più recente se ce n'è più d'uno.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$RepoRoot,
        [Parameter(Mandatory)][string]$Project,
        [Parameter(Mandatory)][string]$ExecutableName
    )

    $binDebug = Join-Path -Path (Join-Path -Path $RepoRoot -ChildPath $Project) -ChildPath 'bin/Debug'
    $candidate = Get-ChildItem -LiteralPath $binDebug -Filter $ExecutableName -File -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '[\\/]publish[\\/]' } |
        Sort-Object -Property LastWriteTimeUtc -Descending |
        Select-Object -First 1
    if ($null -eq $candidate) {
        throw "Eseguibile '$ExecutableName' non trovato sotto '$binDebug': la compilazione Debug di $Project non è riuscita?"
    }
    $candidate.FullName
}

function Get-DevAgentCommand {
    <#
    .SYNOPSIS
      Comando dell'agente di sviluppo per la sua finestra: eseguibile Debug con le impostazioni passate
      come argomenti dell'host (--Agent:Chiave=valore). Mai codici o segreti (piano 046).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$AgentExecutable,
        [Parameter(Mandatory)][string]$ShellExecutable
    )

    @(
        '&', (Format-SingleQuotedArgument -Value $AgentExecutable),
        (Format-SingleQuotedArgument -Value "--Agent:Shell:ExecutablePath=$ShellExecutable"),
        '--Agent:Tls:TrustDevelopmentCertificate=true'
    ) -join ' '
}

function Invoke-DevAgentEnroll {
    <#
    .SYNOPSIS
      Registra l'agente di sviluppo con 'enroll': il codice monouso va solo su stdin (l'agente lo legge
      senza eco quando l'input è rediretto), mai negli argomenti, a video o nei log (SC-13, piani 033 e 046).
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)][string]$RepoRoot,
        [Parameter(Mandatory)][string]$AgentExecutable,
        [Parameter(Mandatory)][string]$ServerUrl,
        [Parameter(Mandatory)][string]$EnrollmentCode
    )

    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = $AgentExecutable
    $startInfo.WorkingDirectory = $RepoRoot
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.RedirectStandardInput = $true
    $startInfo.CreateNoWindow = $true
    # Solo nel processo figlio: l'ambiente di dev.ps1 non cambia.
    $startInfo.Environment['DOTNET_ENVIRONMENT'] = 'Development'
    foreach ($arg in @('enroll', '--server', $ServerUrl, '--Agent:Tls:TrustDevelopmentCertificate=true')) {
        $startInfo.ArgumentList.Add($arg)
    }

    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $startInfo
    try {
        $null = $process.Start()
        $process.StandardInput.WriteLine($EnrollmentCode)
        $process.StandardInput.Flush()
        $process.StandardInput.Close()
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        [pscustomobject]@{
            ExitCode = $process.ExitCode
            StdOut   = $stdoutTask.GetAwaiter().GetResult()
            StdErr   = $stderrTask.GetAwaiter().GetResult()
        }
    }
    finally {
        $process.Dispose()
    }
}

function Test-SecurePin {
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)][securestring]$Pin,
        [Parameter(Mandatory)][securestring]$Confirmation,
        [Parameter(Mandatory)][ValidateRange(1, [int]::MaxValue)][int]$MinLength,
        [Parameter(Mandatory)][ValidateRange(1, [int]::MaxValue)][int]$MaxLength
    )

    $pinBstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($Pin)
    $confirmBstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($Confirmation)
    try {
        $pinText = [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($pinBstr)
        $confirmText = [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($confirmBstr)
        if ($pinText -cne $confirmText) {
            Write-Warning 'I due PIN non coincidono.'
            return $false
        }
        # Espressione costruita dai due interi della configurazione (NF-09, piano 033).
        if ($pinText -notmatch "^\d{$MinLength,$MaxLength}$") {
            Write-Warning "Il PIN deve essere composto da $MinLength a $MaxLength cifre."
            return $false
        }
        return $true
    }
    finally {
        [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pinBstr)
        [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($confirmBstr)
        # Le stringhe gestite non si possono azzerare: si tolgono solo i riferimenti (limite noto).
        $pinText = $null
        $confirmText = $null
    }
}

function Invoke-EnsureAdminOperator {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$RepoRoot)

    $listResult = Invoke-ServerAdminCli -RepoRoot $RepoRoot -AdminArguments @('operators')
    if ($listResult.ExitCode -ne 0) {
        throw "Impossibile verificare gli operatori esistenti (codice $($listResult.ExitCode)): $($listResult.StdErr.Trim())"
    }

    if ($listResult.StdOut -match '(?m)\bAdmin\s+attivo\b') {
        Write-Host 'Operatore Admin attivo già presente.' -ForegroundColor DarkGray
        return
    }

    Write-Host 'Nessun operatore Admin attivo trovato: creazione guidata del primo Admin di sviluppo.' -ForegroundColor Yellow
    $rawName = Read-Host -Prompt 'Nome operatore Admin di sviluppo [DevAdmin]'
    $operatorName = if ([string]::IsNullOrWhiteSpace($rawName)) { 'DevAdmin' } else { $rawName.Trim() }

    # Regole del PIN lette una volta dalla configurazione del server (NF-09, piano 033).
    $pinPolicy = Get-DevPinPolicy -RepoRoot $RepoRoot
    $minLength = $pinPolicy.MinLength
    $maxLength = $pinPolicy.MaxLength

    # Ogni SecureString viene rilasciato in tutti i percorsi: tentativi scartati, 3 tentativi
    # falliti, eccezioni ed errore della CLI (SC-14, piano 033).
    $pinSecure = $null
    try {
        for ($attempt = 1; $attempt -le 3; $attempt++) {
            $candidate = $null
            $confirmation = $null
            try {
                $candidate = Read-Host -Prompt "PIN operatore Admin ($minLength-$maxLength cifre, non visibile)" -AsSecureString
                $confirmation = Read-Host -Prompt 'Conferma PIN' -AsSecureString
                if (Test-SecurePin -Pin $candidate -Confirmation $confirmation -MinLength $minLength -MaxLength $maxLength) {
                    $pinSecure = $candidate
                    $candidate = $null
                    break
                }
            }
            finally {
                if ($null -ne $candidate) {
                    $candidate.Dispose()
                }
                if ($null -ne $confirmation) {
                    $confirmation.Dispose()
                }
            }
            if ($attempt -eq 3) {
                throw 'Creazione operatore Admin annullata dopo 3 tentativi non validi.'
            }
        }

        $createResult = Invoke-ServerAdminCli -RepoRoot $RepoRoot `
            -AdminArguments @('create-operator', '--name', $operatorName, '--role', 'Admin', '--pin-stdin') `
            -StdinSecret $pinSecure
    }
    finally {
        if ($null -ne $pinSecure) {
            $pinSecure.Dispose()
        }
    }

    if ($createResult.ExitCode -ne 0) {
        throw "Creazione operatore Admin fallita (codice $($createResult.ExitCode)): $($createResult.StdErr.Trim())"
    }
    Write-Host $createResult.StdOut.Trim() -ForegroundColor Green
}

$duplicates = @($FakeAgents | Group-Object | Where-Object { $_.Count -gt 1 } | ForEach-Object { $_.Name })
if ($duplicates.Count -gt 0) {
    throw "Numeri di postazione duplicati in -FakeAgents: $($duplicates -join ', ')."
}

$shouldEnsureAdmin = if ($PSBoundParameters.ContainsKey('EnsureAdmin')) {
    [bool]$EnsureAdmin
}
else {
    $Only -eq 'PanelTest'
}

$root = Get-RepoRoot
$components = [ordered]@{
    Server = @{ Tools = @('dotnet'); Command = 'dotnet watch --project src/Underdome.Server run' }
    Panel  = @{ Tools = @('node', 'npm'); Command = 'npm --prefix web run dev --workspace @underdome/panel' }
    Client = @{ Tools = @('node', 'npm'); Command = 'npm --prefix web run dev --workspace @underdome/client-ui' }
}
$selected = switch ($Only) {
    'All' { @($components.Keys) }
    'PanelTest' { @('Server', 'Panel') }
    'Station' { @('Server') }
    default { @($Only) }
}
$isStation = $Only -eq 'Station'

$requiredTools = [System.Collections.Generic.List[string]]::new()
foreach ($name in $selected) {
    foreach ($tool in $components[$name].Tools) {
        if (-not $requiredTools.Contains($tool)) {
            $requiredTools.Add($tool)
        }
    }
}
if (($shouldEnsureAdmin -or $FakeAgents.Count -gt 0) -and -not $requiredTools.Contains('dotnet')) {
    $requiredTools.Add('dotnet')
}
if ($isStation) {
    # Build di client-ui (node, npm) e di agente e shell (dotnet).
    foreach ($tool in @('node', 'npm')) {
        if (-not $requiredTools.Contains($tool)) {
            $requiredTools.Add($tool)
        }
    }
}
foreach ($tool in $requiredTools) {
    Assert-Tool -Name $tool
}
if (($selected -contains 'Panel' -or $selected -contains 'Client' -or $isStation) -and
    -not (Test-Path -LiteralPath (Join-Path -Path $root -ChildPath 'web/node_modules'))) {
    throw 'web/node_modules non esiste: esegui prima ./scripts/build.ps1 (che lancia npm ci).'
}

$serverUrl = Get-DevServerUrl -RepoRoot $root
$panelUrl = Get-DevPanelUrl -RepoRoot $root
$pwshPath = (Get-Process -Id $PID).Path
$started = [System.Collections.Generic.List[string]]::new()
$fakeAgentProject = 'tools/Underdome.FakeAgent'
# Il codice monouso passa al FakeAgent solo nell'ambiente del processo figlio (SC-13, piano 033).
$enrollmentCodeVariable = 'UNDERDOME_FAKEAGENT_ENROLLMENT_CODE'
$stationLabel = 'Agente di sviluppo'
$reloadPath = '$env:PATH = [Environment]::GetEnvironmentVariable(''Path'',''Machine'') + '';'' + [Environment]::GetEnvironmentVariable(''Path'',''User'')'

if ($isStation -and -not $WhatIfPreference -and (Test-DevServerReady -ServerUrl $serverUrl)) {
    # Postazione locale: il server si avvia solo se non risponde già (piano 046).
    Write-Host "Server già attivo su ${serverUrl}: non viene avviato di nuovo." -ForegroundColor DarkGray
    $selected = @($selected | Where-Object { $_ -ne 'Server' })
}

foreach ($name in $selected) {
    $command = "$reloadPath; `$Host.UI.RawUI.WindowTitle = 'Underdome dev - $name'; $($components[$name].Command)"
    if ($PSCmdlet.ShouldProcess($name, 'Avvio in una nuova finestra PowerShell')) {
        Start-Process -FilePath $pwshPath -WorkingDirectory $root -ArgumentList @('-NoExit', '-Command', $command)
        $started.Add($name)
    }
}

$needsServerReady = $shouldEnsureAdmin -or ($FakeAgents.Count -gt 0) -or $isStation
if ($needsServerReady) {
    if ($PSCmdlet.ShouldProcess("$serverUrl/health", 'Attesa disponibilità del server HTTPS')) {
        Wait-ServerHealth -ServerUrl $serverUrl -TimeoutSeconds $HealthTimeoutSeconds
    }
}

if ($shouldEnsureAdmin) {
    if ($PSCmdlet.ShouldProcess('Underdome.Server (admin operators / create-operator)', 'Verifica e bootstrap operatore Admin')) {
        Invoke-EnsureAdminOperator -RepoRoot $root
    }
}

if ($FakeAgents.Count -gt 0) {
    $localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
    $tokenDir = Join-Path -Path (Join-Path -Path $localAppData -ChildPath 'Underdome') -ChildPath 'FakeAgent.Dev'

    # Una sola compilazione del FakeAgent, dopo che il server è pronto (quindi Contracts/Domain
    # sono già compilati da dotnet watch): le finestre poi usano --no-build, così più postazioni
    # non compilano lo stesso progetto in contemporanea su obj/ e bin/ (piano 028, rischio 3).
    if ($PSCmdlet.ShouldProcess($fakeAgentProject, 'Compilazione unica del FakeAgent (dotnet build)')) {
        Push-Location -LiteralPath $root
        try {
            Invoke-Native -Step "dotnet build $fakeAgentProject" -ScriptBlock {
                dotnet build $fakeAgentProject --nologo --verbosity quiet
            }
        }
        finally {
            Pop-Location
        }
    }

    foreach ($fakeAgentNumber in $FakeAgents) {
        $label = "FakeAgent PC $fakeAgentNumber"
        $tokenFile = Join-Path -Path $tokenDir -ChildPath "station-$fakeAgentNumber.dpapi"
        $mac = '02-00-00-00-00-{0:D2}' -f $fakeAgentNumber
        $hasToken = Test-Path -LiteralPath $tokenFile

        if (-not $PSCmdlet.ShouldProcess($label, 'Avvio in una nuova finestra PowerShell')) {
            if ($WhatIfPreference) {
                # Con -WhatIf mostra il comando pronto senza rete né console: se il token DPAPI manca,
                # il codice monouso non viene generato; il comando mostra solo --code-env (piano 033).
                $previewCmd = Get-FakeAgentCommand -ServerUrl $serverUrl -Mac $mac -TokenFile $tokenFile `
                    -UseEnrollmentCodeVariable:(-not $hasToken) -EnrollmentCodeVariable $enrollmentCodeVariable `
                    -NoAutoCleanup:$NoAutoCleanup
                if (-not $hasToken) {
                    Write-Host "  [$label] token assente: il codice monouso verrà generato con 'admin enrollment-code --station $fakeAgentNumber' (PowerShell come Amministratore, D-29) e passato al FakeAgent tramite variabile d'ambiente $enrollmentCodeVariable." -ForegroundColor DarkYellow
                }
                Write-Host "  [$label] comando: $previewCmd" -ForegroundColor DarkCyan
            }
            continue
        }

        $enrollmentCode = $null
        if (-not $hasToken) {
            $codeResult = Invoke-ServerAdminCli -RepoRoot $root -AdminArguments @('enrollment-code', '--station', "$fakeAgentNumber")
            if ($codeResult.ExitCode -eq 5) {
                throw "Per registrare per la prima volta la postazione $fakeAgentNumber (file '$tokenFile' assente) avvia PowerShell come Amministratore (D-29). Dal secondo avvio il token DPAPI locale viene riutilizzato senza elevazione."
            }
            if ($codeResult.ExitCode -ne 0) {
                throw "Impossibile generare il codice di registrazione per la postazione $fakeAgentNumber (codice $($codeResult.ExitCode)): $($codeResult.StdErr.Trim())"
            }
            # [regex]::Match e non -match: $Matches conserverebbe il codice nella sessione.
            $codeMatch = [regex]::Match($codeResult.StdOut, 'codice di registrazione\s+([A-Za-z0-9-]+)')
            if (-not $codeMatch.Success) {
                throw "Output inatteso da 'admin enrollment-code' per la postazione $fakeAgentNumber."
            }
            $enrollmentCode = $codeMatch.Groups[1].Value
            $codeMatch = $null
        }

        $useCodeVariable = $null -ne $enrollmentCode
        $fakeAgentCmd = Get-FakeAgentCommand -ServerUrl $serverUrl -Mac $mac -TokenFile $tokenFile `
            -UseEnrollmentCodeVariable:$useCodeVariable -EnrollmentCodeVariable $enrollmentCodeVariable `
            -NoAutoCleanup:$NoAutoCleanup
        $windowCommand = "$reloadPath; `$Host.UI.RawUI.WindowTitle = 'Underdome dev - $label'; $fakeAgentCmd"
        $startArguments = @{
            FilePath         = $pwshPath
            WorkingDirectory = $root
            ArgumentList     = @('-NoExit', '-Command', $windowCommand)
        }
        if ($useCodeVariable) {
            # -Environment (PowerShell 7.4): la variabile esiste solo nell'ambiente del processo
            # figlio, non in quello di dev.ps1 né sulla riga di comando (SC-13, piano 033).
            # DA VERIFICARE SUL PC DI SVILUPPO: la finestra si apre separata e il FakeAgent si registra.
            $startArguments['Environment'] = @{ $enrollmentCodeVariable = $enrollmentCode }
        }
        Start-Process @startArguments
        $startArguments = $null
        $enrollmentCode = $null
        $codeResult = $null
        $started.Add($label)
    }
}

if ($isStation) {
    $agentProject = 'src/Underdome.Agent'
    $shellProject = 'src/Underdome.Shell'
    $clientUiDist = Join-Path -Path $root -ChildPath 'web/client-ui/dist'
    $agentSettingsFile = Join-Path -Path (Get-DevAgentDataDirectory -RepoRoot $root) -ChildPath 'agent.settings.json'
    $isEnrolled = Test-Path -LiteralPath $agentSettingsFile
    if (-not $isEnrolled -and -not $PSBoundParameters.ContainsKey('StationNumber')) {
        throw "L'agente di sviluppo non è ancora registrato ('$agentSettingsFile' assente): indica -StationNumber <1..99> e avvia PowerShell come Amministratore per la prima registrazione (D-29)."
    }

    # Build dopo che il server è pronto (Contracts e Domain già compilati da dotnet watch), come per il FakeAgent.
    if ($PSCmdlet.ShouldProcess('@underdome/client-ui', 'Build del frontend della postazione (npm run build)')) {
        Invoke-Native -Step 'npm run build (@underdome/client-ui)' -ScriptBlock {
            npm --prefix web run build --workspace @underdome/client-ui
        }
    }
    if ($PSCmdlet.ShouldProcess("$agentProject, $shellProject", 'Compilazione Debug di agente e shell (dotnet build)')) {
        Push-Location -LiteralPath $root
        try {
            foreach ($project in @($agentProject, $shellProject)) {
                Invoke-Native -Step "dotnet build $project" -ScriptBlock {
                    dotnet build $project -c Debug --nologo --verbosity quiet
                }
            }
        }
        finally {
            Pop-Location
        }
    }

    if ($WhatIfPreference) {
        # Con -WhatIf nessuna build: i percorsi mostrati sono indicativi (bin/Debug/<framework>).
        $agentExe = Join-Path -Path $root -ChildPath "$agentProject/bin/Debug/<framework>/Underdome.Agent.exe"
        $shellExe = Join-Path -Path $root -ChildPath "$shellProject/bin/Debug/<framework>/Underdome.Shell.exe"
    }
    else {
        $agentExe = Find-DevProjectExecutable -RepoRoot $root -Project $agentProject -ExecutableName 'Underdome.Agent.exe'
        $shellExe = Find-DevProjectExecutable -RepoRoot $root -Project $shellProject -ExecutableName 'Underdome.Shell.exe'
    }

    if (-not $isEnrolled) {
        if ($PSCmdlet.ShouldProcess("$stationLabel (postazione $StationNumber)", "Registrazione con 'enroll', codice monouso solo su stdin")) {
            $codeResult = Invoke-ServerAdminCli -RepoRoot $root -AdminArguments @('enrollment-code', '--station', "$StationNumber")
            if ($codeResult.ExitCode -eq 5) {
                throw "Per registrare per la prima volta l'agente di sviluppo (postazione $StationNumber, file '$agentSettingsFile' assente) avvia PowerShell come Amministratore (D-29). Dal secondo avvio la registrazione viene riutilizzata senza elevazione."
            }
            if ($codeResult.ExitCode -ne 0) {
                throw "Impossibile generare il codice di registrazione per la postazione $StationNumber (codice $($codeResult.ExitCode)): $($codeResult.StdErr.Trim())"
            }
            # [regex]::Match e non -match: $Matches conserverebbe il codice nella sessione.
            $codeMatch = [regex]::Match($codeResult.StdOut, 'codice di registrazione\s+([A-Za-z0-9-]+)')
            if (-not $codeMatch.Success) {
                throw "Output inatteso da 'admin enrollment-code' per la postazione $StationNumber."
            }
            $enrollmentCode = $codeMatch.Groups[1].Value
            $codeMatch = $null
            $codeResult = $null
            try {
                $enrollResult = Invoke-DevAgentEnroll -RepoRoot $root -AgentExecutable $agentExe -ServerUrl $serverUrl -EnrollmentCode $enrollmentCode
            }
            finally {
                $enrollmentCode = $null
            }
            if ($enrollResult.ExitCode -ne 0) {
                throw "Registrazione dell'agente di sviluppo non riuscita (codice $($enrollResult.ExitCode)): $($enrollResult.StdErr.Trim())"
            }
            Write-Host $enrollResult.StdOut.Trim() -ForegroundColor Green
        }
        elseif ($WhatIfPreference) {
            Write-Host "  [$stationLabel] non registrato: il codice monouso verrà generato con 'admin enrollment-code --station $StationNumber' (PowerShell come Amministratore, D-29) e passato a 'enroll' solo su stdin." -ForegroundColor DarkYellow
        }
    }

    $agentCmd = Get-DevAgentCommand -AgentExecutable $agentExe -ShellExecutable $shellExe
    # Variabili solo nell'ambiente della finestra dell'agente (-Environment), che le passa alla shell:
    # ambiente Development (SessionMode CurrentUser) e frontend compilato da disco.
    $stationEnvironment = @{
        DOTNET_ENVIRONMENT       = 'Development'
        Shell__ClientUiDirectory = $clientUiDist
    }
    if ($PSCmdlet.ShouldProcess($stationLabel, 'Avvio in una nuova finestra PowerShell (agente da console, CurrentUser)')) {
        $windowCommand = "$reloadPath; `$Host.UI.RawUI.WindowTitle = 'Underdome dev - $stationLabel'; $agentCmd"
        # DA VERIFICARE SUL PC DI SVILUPPO: l'agente parte, si collega al server e avvia la shell a schermo intero.
        Start-Process -FilePath $pwshPath -WorkingDirectory $root -ArgumentList @('-NoExit', '-Command', $windowCommand) -Environment $stationEnvironment
        $started.Add($stationLabel)
    }
    elseif ($WhatIfPreference) {
        Write-Host "  [$stationLabel] comando: $agentCmd" -ForegroundColor DarkCyan
        Write-Host "  [$stationLabel] ambiente: DOTNET_ENVIRONMENT=Development, Shell__ClientUiDirectory=$clientUiDist" -ForegroundColor DarkCyan
    }
}

if ($started.Count -gt 0) {
    Write-Host "Avviati: $($started -join ', ')." -ForegroundColor Green
    if ($started -contains 'Server') {
        Write-Host "  Server HTTPS: $serverUrl" -ForegroundColor Cyan
    }
    if ($started -contains 'Panel' -and -not [string]::IsNullOrWhiteSpace($panelUrl)) {
        Write-Host "  Pannello dev: $panelUrl" -ForegroundColor Cyan
    }
    if ($started -contains $stationLabel) {
        Write-Host '  Postazione locale: chiudi la finestra dell''agente per fermare agente e shell.' -ForegroundColor Cyan
    }
    if ($FakeAgents.Count -gt 0) {
        Write-Host '  Comandi FakeAgent: req | game [nome] | stop | staff [nota] | gap <min> | end | clean-ok | clean-fail | status | catalog | help | quit' -ForegroundColor DarkCyan
    }
}
else {
    Write-Host 'Nessun componente avviato.'
}
