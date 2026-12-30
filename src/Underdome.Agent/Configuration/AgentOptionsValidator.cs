using System.Buffers;
using System.Globalization;
using System.Net;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Underdome.Agent.Catalog;
using Underdome.Agent.Cleanup;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Configuration;

/// <summary>
/// Cartelle di sistema usate dal validatore (piano 054, par. 5.4; Q94), lette dal sistema con
/// <see cref="Environment.GetFolderPath(Environment.SpecialFolder)"/> e mai dalle variabili d'ambiente. Sostituibile solo nei
/// test (cartelle temporanee: il vero <c>%ProgramData%</c> non si tocca).
/// </summary>
// Req: NF-09, SC-01
internal sealed class SystemFolders
{
    public SystemFolders(string programData)
        : this(
            programData,
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            ReadProfilesDirectory())
    {
    }

    /// <summary>Piano 071: tutte le cartelle scelte dal chiamante (test con cartelle temporanee).</summary>
    public SystemFolders(string programData, string windows, string programFiles, string programFilesX86, string profilesDirectory)
    {
        ProgramData = programData ?? string.Empty;
        Windows = windows ?? string.Empty;
        ProgramFiles = programFiles ?? string.Empty;
        ProgramFilesX86 = programFilesX86 ?? string.Empty;
        ProfilesDirectory = profilesDirectory ?? string.Empty;
    }

    /// <summary>Valori del sistema.</summary>
    public static SystemFolders System { get; } = new(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));

    /// <summary><c>C:\ProgramData</c> (<see cref="Environment.SpecialFolder.CommonApplicationData"/>).</summary>
    public string ProgramData { get; }

    /// <summary><c>C:\Windows</c> (piano 071).</summary>
    public string Windows { get; }

    /// <summary><c>C:\Program Files</c> (piano 071).</summary>
    public string ProgramFiles { get; }

    /// <summary><c>C:\Program Files (x86)</c> (piano 071).</summary>
    public string ProgramFilesX86 { get; }

    /// <summary>
    /// Piano 071: <c>ProfileList\ProfilesDirectory</c> di <c>HKLM</c> (sola lettura) espansa con l'ambiente del processo; vuota se
    /// non leggibile.
    /// </summary>
    public string ProfilesDirectory { get; }

    private static string ReadProfilesDirectory()
    {
        var raw = new Identity.RegistryProfileListReader().ReadProfilesDirectory();
        return string.IsNullOrWhiteSpace(raw) ? string.Empty : Environment.ExpandEnvironmentVariables(raw.Trim());
    }
}

/// <summary>
/// Validazione della sezione <c>Agent</c> all'avvio (piano 036, par. 5.1; <c>ValidateOnStart</c>, errore = codice 3).
/// Nessun avvio parziale: un valore mancante o fuori intervallo ferma l'agente.
/// </summary>
// Req: NF-09, SC-01, SC-13
internal sealed class AgentOptionsValidator : IValidateOptions<AgentOptions>
{
    /// <summary>Prefisso del messaggio quando <c>CurrentUser</c> e' usato fuori da <c>Development</c> (EventId dedicato).</summary>
    public const string SessionModeFailure = "Agent:SessionMode";

    /// <summary>Attesa massima prima del riavvio della shell: lascia margine per creare il processo entro i 3 s di AG-08.</summary>
    public const int MaxShellRestartDelayMilliseconds = 2500;

    /// <summary>Piano 071: massimo di una voce di <c>Agent:Cleanup:StepTimeouts</c> (15 minuti).</summary>
    public const int MaxStepTimeoutSeconds = 900;

    private readonly IHostEnvironment _environment;
    private readonly SystemFolders _folders;

    public AgentOptionsValidator(IHostEnvironment environment, SystemFolders folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        _environment = environment;
        _folders = folders;
    }

    public ValidateOptionsResult Validate(string? name, AgentOptions options)
    {
        var failures = Collect(options, _environment.EnvironmentName, _folders);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    /// <summary>Elenco degli errori (vuoto = valida), con la cartella <c>ProgramData</c> del sistema.</summary>
    public static List<string> Collect(AgentOptions options, string environmentName) =>
        Collect(options, environmentName, SystemFolders.System);

    /// <summary>Elenco degli errori (vuoto = valida), con la cartella <c>ProgramData</c> scelta e le altre del sistema.</summary>
    public static List<string> Collect(AgentOptions options, string environmentName, string programData) =>
        Collect(options, environmentName, string.Equals(programData, SystemFolders.System.ProgramData, StringComparison.Ordinal)
            ? SystemFolders.System
            : new SystemFolders(programData));

    /// <summary>Elenco degli errori (vuoto = valida). Messaggi senza segreti: mai token o codici.</summary>
    public static List<string> Collect(AgentOptions options, string environmentName, SystemFolders folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var programData = folders.ProgramData;
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        var isDevelopment = string.Equals(environmentName, Environments.Development, StringComparison.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(options.ServiceName))
        {
            failures.Add("Agent:ServiceName e' obbligatorio.");
        }

        RequireRootedDirectory(options.ExpandedDataDirectory, "Agent:DataDirectory", failures);
        RequireRootedDirectory(options.ExpandedCacheDirectory, "Agent:CacheDirectory", failures);

        if (!Enum.IsDefined(options.SessionMode))
        {
            failures.Add($"{SessionModeFailure} non valido.");
        }
        else if (options.SessionMode == AgentSessionMode.CurrentUser && !isDevelopment)
        {
            // Req: SC-01, Q70 - fuori dallo sviluppo l'agente gira solo come servizio SYSTEM.
            failures.Add($"{SessionModeFailure} = CurrentUser e' ammesso solo nell'ambiente Development.");
        }

        if (options.SessionMode == AgentSessionMode.Wts && string.IsNullOrWhiteSpace(options.ClientUserName))
        {
            failures.Add("Agent:ClientUserName e' obbligatorio con SessionMode = Wts.");
        }

        if (options.SessionMode == AgentSessionMode.Wts)
        {
            CheckDataRoot(options, programData, failures);
            CheckChildEnvironment(options, failures);
            CheckLauncherData(options, folders, failures);
            CheckClientGroups(options.ClientGroups, failures);
        }

        if (!string.IsNullOrWhiteSpace(options.MacAddressOverride) && !MacAddressFormat.TryNormalize(options.MacAddressOverride, out _))
        {
            failures.Add("Agent:MacAddressOverride non e' un MAC unicast valido.");
        }

        RequireRange(options.Journal.LastAliveIntervalSeconds, 1, 3600, "Agent:Journal:LastAliveIntervalSeconds", failures);
        RequireRange(options.Journal.ExecutedCommandsRetention, 1, 100_000, "Agent:Journal:ExecutedCommandsRetention", failures);
        RequireRange(options.Journal.GapThresholdSeconds, 1, 3600, "Agent:Journal:GapThresholdSeconds", failures);
        RequireRange(options.Clock.WarnSkewSeconds, 1, 86_400, "Agent:Clock:WarnSkewSeconds", failures);
        RequireRange(options.Boot.WaitForServerSeconds, 1, 600, "Agent:Boot:WaitForServerSeconds", failures);
        RequireRange(options.Outbox.MaxBatchSize, 1, 200, "Agent:Outbox:MaxBatchSize", failures);
        RequireRange(options.Outbox.RetryIntervalSeconds, 1, 3600, "Agent:Outbox:RetryIntervalSeconds", failures);
        RequireRange(options.Alerts.MaxQueuedOffline, 1, 10_000, "Agent:Alerts:MaxQueuedOffline", failures);

        // Piano 038: pulizia, messaggi e chiamata dello staff.
        RequireRange(options.Cleanup.StepTimeoutSeconds, 1, 3600, "Agent:Cleanup:StepTimeoutSeconds", failures);
        RequireRange(options.Messages.PendingTtlMinutes, 1, 1440, "Agent:Messages:PendingTtlMinutes", failures);
        RequireRange(options.StaffCall.MinIntervalSeconds, 1, 3600, "Agent:StaffCall:MinIntervalSeconds", failures);
        foreach (var step in options.Cleanup.Steps)
        {
            if (!CleanupStepNames.Known.Contains(step))
            {
                failures.Add($"Agent:Cleanup:Steps contiene un passo sconosciuto: {step}.");
            }
        }

        if (options.Cleanup.Steps.Distinct(StringComparer.Ordinal).Count() != options.Cleanup.Steps.Count)
        {
            failures.Add("Agent:Cleanup:Steps contiene passi ripetuti.");
        }

        // Piano 071, par. 5.2: ordine canonico (sottoinsiemi ammessi) e tempi massimi per passo.
        if (!CleanupStepNames.IsCanonicalOrder(options.Cleanup.Steps))
        {
            failures.Add("Agent:Cleanup:Steps non rispetta l'ordine dei passi: " + string.Join(", ", CleanupStepNames.CanonicalOrder) + ".");
        }

        foreach (var (step, seconds) in options.Cleanup.StepTimeouts)
        {
            if (!CleanupStepNames.Known.Contains(step))
            {
                failures.Add($"Agent:Cleanup:StepTimeouts contiene un passo sconosciuto: {step}.");
            }
            else
            {
                RequireRange(seconds, 1, MaxStepTimeoutSeconds, "Agent:Cleanup:StepTimeouts:" + step, failures);
            }
        }

        // Piano 040: supervisione della shell (AG-08: nuovo processo entro 3 s, Q67) e sessione del cliente.
        RequireRange(options.Shell.RestartDelayMilliseconds, 0, MaxShellRestartDelayMilliseconds, "Agent:Shell:RestartDelayMilliseconds", failures);
        RequireRange(options.Shell.CrashLoopDelayMilliseconds, 0, MaxShellRestartDelayMilliseconds, "Agent:Shell:CrashLoopDelayMilliseconds", failures);
        RequireRange(options.Shell.CrashLoopThreshold, 1, 1000, "Agent:Shell:CrashLoopThreshold", failures);
        RequireRange(options.Shell.CrashLoopWindowSeconds, 1, 3600, "Agent:Shell:CrashLoopWindowSeconds", failures);
        RequireRange(options.Shell.StartRetryDelayMilliseconds, 100, 60_000, "Agent:Shell:StartRetryDelayMilliseconds", failures);
        // Piano 054: attesa dell'uscita di una shell estranea (Q93).
        RequireRange(options.Shell.ForeignShellExitTimeoutMilliseconds, 100, 10_000, "Agent:Shell:ForeignShellExitTimeoutMilliseconds", failures);
        RequireRange(options.Session.PollIntervalMilliseconds, 100, 60_000, "Agent:Session:PollIntervalMilliseconds", failures);
        // Piano 039: catalogo in cache, immagini, voci installate (NF-09). Al massimo 500 voci: limite di ReportInstalled.
        RequireRange(options.Catalog.MaxItems, 1, 500, "Agent:Catalog:MaxItems", failures);
        RequireRange(options.Media.MaxBytes, 1024, 52_428_800, "Agent:Media:MaxBytes", failures);
        RequireRange(options.Installed.ScanIntervalMinutes, 1, 1440, "Agent:Installed:ScanIntervalMinutes", failures);

        // Piano 041: named pipe della shell.
        if (string.IsNullOrWhiteSpace(options.Pipe.Name)
            || options.Pipe.Name.Length > 200
            || options.Pipe.Name.Any(c => c is '\\' or '/' or ':' || char.IsControl(c)))
        {
            failures.Add("Agent:Pipe:Name e' obbligatorio (nome semplice, senza '\\', '/' o ':').");
        }

        RequireRange(options.Pipe.HelloTimeoutSeconds, 1, 60, "Agent:Pipe:HelloTimeoutSeconds", failures);
        RequireRange(options.Pipe.MaxRequestsPerSecond, 1, 1000, "Agent:Pipe:MaxRequestsPerSecond", failures);
        // Piano 054: attesa del PID della shell sorvegliata (corsa al riavvio).
        RequireRange(options.Pipe.SupervisedShellWaitMilliseconds, 0, 10_000, "Agent:Pipe:SupervisedShellWaitMilliseconds", failures);

        ValidateLaunch(options, failures);
        ValidateCloseAndShutdown(options, failures);

        var shellPath = options.Shell.ExpandedExecutablePath;
        if (shellPath.Length > 0
            && (!Path.IsPathFullyQualified(shellPath)
                || shellPath.Contains('%', StringComparison.Ordinal)
                || !shellPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
        {
            failures.Add("Agent:Shell:ExecutablePath deve essere il percorso assoluto di un file .exe (o vuoto).");
        }

        if (options.Reconnect.DelaysSeconds.Count == 0 || options.Reconnect.DelaysSeconds.Any(d => d is < 1 or > 3600))
        {
            failures.Add("Agent:Reconnect:DelaysSeconds deve contenere almeno un valore tra 1 e 3600.");
        }

        ValidateServer(options, isDevelopment, failures);
        return failures;
    }

    /// <summary>Piano 077, par. 5.2: caratteri mai ammessi nel nome di un gruppo locale.</summary>
    private static readonly SearchValues<char> InvalidGroupNameCharacters = SearchValues.Create("\\/\"[]:;|=,+*?<>@");

    /// <summary>
    /// Piano 077, par. 5.2 (solo <c>Wts</c>): <c>Agent:ClientGroups</c>. Nomi di 1-256 caratteri senza caratteri di controllo ne'
    /// <c>\ / " [ ] : ; | = , + * ? &lt; &gt; @</c>; <c>Required</c> obbligatorio e non dentro <c>Forbidden</c>.
    /// </summary>
    private static void CheckClientGroups(AgentClientGroupsOptions groups, List<string> failures)
    {
        if (!IsValidGroupName(groups.Required))
        {
            failures.Add("Agent:ClientGroups:Required deve essere il nome di un gruppo locale (1-256 caratteri, senza \\ / \" [ ] : ; | = , + * ? < > @).");
        }

        foreach (var name in groups.Forbidden)
        {
            if (!IsValidGroupName(name))
            {
                failures.Add("Agent:ClientGroups:Forbidden contiene un nome di gruppo non valido (1-256 caratteri, senza \\ / \" [ ] : ; | = , + * ? < > @).");
                break;
            }
        }

        if (!string.IsNullOrWhiteSpace(groups.Required)
            && groups.Forbidden.Any(f => string.Equals(f?.Trim(), groups.Required.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            failures.Add("Agent:ClientGroups:Required non puo' comparire anche in Agent:ClientGroups:Forbidden.");
        }
    }

    private static bool IsValidGroupName(string? name)
    {
        var trimmed = name?.Trim();
        return trimmed is { Length: >= 1 and <= 256 }
            && trimmed.AsSpan().IndexOfAny(InvalidGroupNameCharacters) < 0
            && !trimmed.Any(char.IsControl);
    }

    /// <summary>Vero se <paramref name="url"/> e' un indirizzo HTTPS assoluto senza credenziali, query o frammento.</summary>
    public static bool IsValidServerUrl(string? url, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed)
            || parsed.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(parsed.UserInfo)
            || !string.IsNullOrEmpty(parsed.Query)
            || !string.IsNullOrEmpty(parsed.Fragment)
            || parsed.AbsolutePath != "/")
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    /// <summary>Vero per <c>localhost</c>, <c>127.0.0.1</c> e <c>::1</c> (e ogni indirizzo di loopback).</summary>
    public static bool IsLoopbackHost(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (string.Equals(uri.IdnHost, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(uri.IdnHost, out var address) && IPAddress.IsLoopback(address);
    }

    /// <summary>Normalizza l'impronta SHA-256: maiuscole, senza separatori; <see langword="null"/> se non valida.</summary>
    public static string? NormalizeSha256(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var hex = value.Trim().Replace(":", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal);
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex.ToUpperInvariant() : null;
    }

    private static void ValidateServer(AgentOptions options, bool isDevelopment, List<string> failures)
    {
        var server = options.Server;
        var trustDev = options.Tls.TrustDevelopmentCertificate;

        if (trustDev && !isDevelopment)
        {
            failures.Add("Agent:Tls:TrustDevelopmentCertificate e' ammesso solo nell'ambiente Development.");
        }

        if (!options.IsEnrolled)
        {
            // Non registrata: nessun altro campo del server deve esserci (configurazione a meta').
            if (!string.IsNullOrWhiteSpace(server.CaCertificateFile) || !string.IsNullOrWhiteSpace(server.CaSha256))
            {
                failures.Add("Agent:Server:Url mancante ma CA configurata: ripetere enroll.");
            }

            return;
        }

        if (!IsValidServerUrl(server.Url, out var uri))
        {
            failures.Add("Agent:Server:Url deve essere un indirizzo https:// assoluto senza percorso, query o credenziali.");
            return;
        }

        if (trustDev && !IsLoopbackHost(uri!))
        {
            failures.Add("Agent:Tls:TrustDevelopmentCertificate e' ammesso solo verso localhost, 127.0.0.1 o ::1.");
        }

        var hasCaFile = !string.IsNullOrWhiteSpace(server.CaCertificateFile);
        var hasCaSha = !string.IsNullOrWhiteSpace(server.CaSha256);
        if (!hasCaFile && !hasCaSha && trustDev)
        {
            return;
        }

        if (!hasCaFile || !Path.IsPathFullyQualified(server.ExpandedCaCertificateFile))
        {
            failures.Add("Agent:Server:CaCertificateFile deve essere un percorso assoluto.");
        }

        if (NormalizeSha256(server.CaSha256) is null)
        {
            failures.Add("Agent:Server:CaSha256 deve essere un'impronta SHA-256 di 64 cifre esadecimali.");
        }
    }

    /// <summary>Piano 044: avvio delle voci e riconoscimento dei processi (NF-09, SC-03).</summary>
    private static void ValidateCloseAndShutdown(AgentOptions options, List<string> failures)
    {
        // Piano 045: tempi della chiusura e dello spegnimento solo da configurazione (NF-09).
        RequireRange(options.Close.GraceSeconds, 1, 120, "Agent:Close:GraceSeconds", failures);
        RequireRange(options.Close.ShellAckTimeoutSeconds, 1, 30, "Agent:Close:ShellAckTimeoutSeconds", failures);
        RequireRange(options.Close.PollIntervalMilliseconds, 100, 5000, "Agent:Close:PollIntervalMilliseconds", failures);
        RequireRange(options.Shutdown.DelaySeconds, 1, 600, "Agent:Shutdown:DelaySeconds", failures);

        // Il passo di pulizia deve poter finire la chiusura (attesa della shell + attesa dell'uscita) entro il suo tempo.
        if (options.Cleanup.Steps.Contains(CleanupStepNames.CloseClientApplications, StringComparer.Ordinal)
            && options.Cleanup.TimeoutFor(CleanupStepNames.CloseClientApplications).TotalSeconds <= options.Close.GraceSeconds + options.Close.ShellAckTimeoutSeconds)
        {
            failures.Add("Il tempo massimo del passo CloseClientApplications (Agent:Cleanup:StepTimeoutSeconds o StepTimeouts) deve superare Agent:Close:GraceSeconds + Agent:Close:ShellAckTimeoutSeconds.");
        }
    }

    private static void ValidateLaunch(AgentOptions options, List<string> failures)
    {
        var launch = options.Launch;
        RequireRange(launch.DebounceSeconds, 1, 600, "Agent:Launch:DebounceSeconds", failures);
        RequireRange(launch.TimeoutSeconds, 10, 86_400, "Agent:Launch:TimeoutSeconds", failures);
        RequireRange(options.Processes.ScanIntervalSeconds, 1, 60, "Agent:Processes:ScanIntervalSeconds", failures);

        // Solo schemi dell'elenco chiuso di LaunchCommandShape: la configurazione puo' restringere, mai allargare.
        if (launch.AllowedSchemes.Count == 0 || launch.AllowedSchemes.Any(s => LaunchCommandShape.AllowedSchemes.All(a => !string.Equals(a.Scheme, s, StringComparison.Ordinal))))
        {
            failures.Add("Agent:Launch:AllowedSchemes deve contenere solo schemi ammessi (steam, com.epicgames.launcher, battlenet, riotclient).");
        }

        if (launch.ForbiddenHandlerExecutables.Count == 0 || launch.ForbiddenHandlerExecutables.Any(n => !IsExeFileName(n)))
        {
            failures.Add("Agent:Launch:ForbiddenHandlerExecutables deve contenere nomi di file .exe.");
        }

        foreach (var (launcher, names) in launch.LauncherProcessNames)
        {
            if (!Enum.TryParse<CatalogLauncher>(launcher, ignoreCase: true, out var parsed)
                || parsed == CatalogLauncher.None
                || int.TryParse(launcher, out _))
            {
                failures.Add($"Agent:Launch:LauncherProcessNames contiene un launcher sconosciuto: {launcher}.");
            }
            else if (names.Count == 0 || names.Any(n => !IsExeFileName(n)))
            {
                failures.Add($"Agent:Launch:LauncherProcessNames:{launcher} deve contenere nomi di file .exe.");
            }
        }
    }

    private static bool IsExeFileName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Length is > 4 and <= 260
        && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static void RequireRootedDirectory(string expanded, string key, List<string> failures)
    {
        if (string.IsNullOrWhiteSpace(expanded) || !Path.IsPathFullyQualified(expanded) || expanded.Contains('%', StringComparison.Ordinal))
        {
            failures.Add($"{key} deve essere un percorso assoluto.");
        }
    }

    /// <summary>
    /// Piano 054, par. 5.1 (Q92): elenco delle variabili dell'utente ammesse nell'ambiente dei processi del cliente. Vuoto, nomi
    /// malformati, prefissi vietati o nomi di <see cref="Launching.ChildEnvironment.ForbiddenUserVariables"/> → errore. Piano 070:
    /// i nomi di <see cref="Launching.ChildEnvironment.ProfileDerivedVariables"/> sono validi (si ignorano; <c>Information</c>
    /// all'avvio da <see cref="Launching.ChildEnvironmentPolicy"/>).
    /// </summary>
    // Req: NF-09, SC-01, SC-04
    internal static void CheckChildEnvironment(AgentOptions options, List<string> failures)
    {
        var names = options.ChildEnvironment.UserVariables;
        if (names.Count == 0)
        {
            failures.Add("Agent:ChildEnvironment:UserVariables deve contenere almeno una variabile.");
            return;
        }

        foreach (var name in names)
        {
            switch (Launching.ChildEnvironment.CheckUserVariableName(name))
            {
                case null:
                    break;
                case "forbidden-prefix":
                    failures.Add($"Agent:ChildEnvironment:UserVariables contiene una variabile con un prefisso vietato: {name}.");
                    break;
                case "forbidden-name":
                    failures.Add($"Agent:ChildEnvironment:UserVariables contiene una variabile vietata: {name}.");
                    break;
                default:
                    failures.Add("Agent:ChildEnvironment:UserVariables contiene un nome non valido (vuoto, con '=', spazi ai bordi o piu' lungo di 255 caratteri).");
                    break;
            }
        }
    }

    /// <summary>
    /// Piano 071, par. 5.4: voci di <c>Agent:Cleanup:LauncherData</c> (solo <c>Wts</c>). <c>Root</c> assoluto, locale, normalizzato,
    /// non radice di un'unita', non dentro <c>Windows</c> o la radice dei dati dell'agente, non uguale o dentro <c>ProgramData</c> e
    /// <c>ProfilesDirectory</c> (piano 078, M-1), non uguale a <c>Program Files</c> o <c>Program Files (x86)</c>; schemi secondo
    /// <see cref="LauncherDataRules"/>.
    /// </summary>
    // Req: SC-06, SC-07, NF-09
    internal static void CheckLauncherData(AgentOptions options, SystemFolders folders, List<string> failures)
    {
        var dataRoot = IsUsableAbsolute(options.ExpandedDataDirectory)
            ? Normalize(Storage.ProtectedDirectories.RootOf(Normalize(Path.GetFullPath(options.ExpandedDataDirectory))))
            : string.Empty;
        for (var i = 0; i < options.Cleanup.LauncherData.Count; i++)
        {
            var entry = options.Cleanup.LauncherData[i];
            var key = string.Create(CultureInfo.InvariantCulture, $"Agent:Cleanup:LauncherData:{i}");
            if (!LauncherDataRules.IsValidLauncherName(entry.Launcher))
            {
                failures.Add($"{key}:Launcher e' obbligatorio (nome semplice, al massimo 64 caratteri).");
            }

            if (LauncherDataRules.CheckRoot(entry.ExpandedRoot, folders, dataRoot) is { } rootReason)
            {
                failures.Add($"{key}:Root non valido ({rootReason}).");
            }

            if (entry.Patterns.Count == 0)
            {
                failures.Add($"{key}:Patterns deve contenere almeno uno schema.");
            }

            foreach (var pattern in entry.Patterns)
            {
                if (LauncherDataRules.CheckPattern(pattern) is { } patternReason)
                {
                    failures.Add($"{key}:Patterns contiene uno schema non valido ({patternReason}): {pattern}.");
                }
            }
        }
    }

    /// <summary>
    /// Piano 052, par. 5.1 e piano 054, par. 5.4: radice (padre di DataDirectory) protetta dall'agente, direttamente dentro
    /// ProgramData (Q94: la cartella letta dal sistema, non dalle variabili d'ambiente); CacheDirectory diversa da DataDirectory,
    /// non annidata e nella stessa radice.
    /// </summary>
    // Req: NF-09, SC-01
    internal static void CheckDataRoot(AgentOptions options, List<string> failures) =>
        CheckDataRoot(options, SystemFolders.System.ProgramData, failures);

    /// <inheritdoc cref="CheckDataRoot(AgentOptions, List{string})"/>
    /// <param name="programData">Cartella <c>ProgramData</c> del sistema (nei test una cartella temporanea).</param>
    internal static void CheckDataRoot(AgentOptions options, string programData, List<string> failures)
    {
        var data = options.ExpandedDataDirectory;
        var cache = options.ExpandedCacheDirectory;
        if (!IsUsableAbsolute(data) || !IsUsableAbsolute(cache))
        {
            // Gia' segnalato da RequireRootedDirectory.
            return;
        }

        var fullData = Normalize(Path.GetFullPath(data));
        var fullCache = Normalize(Path.GetFullPath(cache));
        if (string.Equals(fullData, fullCache, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("Agent:CacheDirectory deve essere diversa da Agent:DataDirectory.");
            return;
        }

        if (fullCache.StartsWith(fullData + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || fullData.StartsWith(fullCache + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("Agent:CacheDirectory e Agent:DataDirectory non possono essere una dentro l'altra.");
            return;
        }

        var root = Normalize(Storage.ProtectedDirectories.RootOf(fullData));
        if (root.Length == 0 || string.Equals(root, Normalize(Path.GetPathRoot(root) ?? string.Empty), StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("Agent:DataDirectory non puo' stare direttamente nella radice di un'unita'.");
            return;
        }

        var system = new[]
        {
            programData,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        };
        if (system.Any(folder => folder.Length > 0 && string.Equals(Normalize(folder), root, StringComparison.OrdinalIgnoreCase)))
        {
            failures.Add("Agent:DataDirectory deve stare in una cartella dedicata (non direttamente in ProgramData, Program Files o Windows).");
        }

        var parent = Normalize(Storage.ProtectedDirectories.RootOf(root));
        if (programData.Length == 0 || !string.Equals(parent, Normalize(Path.GetFullPath(programData)), StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("La radice dei dati (padre di Agent:DataDirectory) deve stare direttamente in ProgramData.");
        }

        var cacheRoot = Normalize(Storage.ProtectedDirectories.RootOf(fullCache));
        if (!string.Equals(cacheRoot, root, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("Agent:CacheDirectory deve stare nella stessa cartella padre di Agent:DataDirectory.");
        }
    }

    private static bool IsUsableAbsolute(string path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && !path.Contains('%', StringComparison.Ordinal);

    private static string Normalize(string path) =>
        path.Length > 3 ? path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : path;

    private static void RequireRange(int value, int min, int max, string key, List<string> failures)
    {
        if (value < min || value > max)
        {
            failures.Add(string.Create(CultureInfo.InvariantCulture, $"{key} deve essere tra {min} e {max}."));
        }
    }
}
