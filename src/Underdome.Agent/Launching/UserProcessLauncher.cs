using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Win32.SafeHandles;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Hosting;
using Underdome.Agent.Identity;
using Underdome.Agent.Interop;
using Underdome.Agent.Session;
using Underdome.Agent.Shell;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Launching;

/// <summary>
/// Processo avviato come utente cliente. <paramref name="Handle"/> (piano 069, par. 5.3) e' l'handle di creazione del processo,
/// presente solo per la shell (<see cref="IUserProcessLauncher.StartShellAsync"/>): appartiene al chiamante, che lo chiude.
/// </summary>
internal sealed record LaunchedProcess(int ProcessId, DateTimeOffset StartedAt, SafeProcessHandle? Handle = null);

/// <summary>
/// Descrittori di sicurezza in forma binaria auto-relativa per il processo e il thread iniziale (piano 069, par. 5.2), passati a
/// <c>CreateProcessAsUserW</c> come <c>SECURITY_ATTRIBUTES</c>. Costruiti da <see cref="ShellProcessSecurity"/>. Piano 077,
/// par. 5.1 (I-1): <see cref="DefaultDacl"/>, se presente, e' la DACL predefinita (ACL binaria) impostata sul token duplicato per la
/// shell prima della creazione, cosi' anche thread e oggetti creati dopo l'avvio nascono ristretti.
/// </summary>
internal sealed class ProcessSecurity
{
    public ProcessSecurity(byte[] processDescriptor, byte[] threadDescriptor, byte[]? defaultDacl = null)
    {
        ArgumentNullException.ThrowIfNull(processDescriptor);
        ArgumentNullException.ThrowIfNull(threadDescriptor);
        ProcessDescriptor = processDescriptor;
        ThreadDescriptor = threadDescriptor;
        DefaultDacl = defaultDacl;
    }

    public byte[] ProcessDescriptor { get; }

    public byte[] ThreadDescriptor { get; }

    /// <summary>Piano 077: ACL in forma binaria (<c>RawAcl.GetBinaryForm</c>) per <c>TokenDefaultDacl</c>; <see langword="null"/> = invariata.</summary>
    public byte[]? DefaultDacl { get; }
}

/// <summary>Esito dell'avvio nativo: PID e, se richiesto, handle di creazione del processo (di proprieta' del chiamante).</summary>
internal readonly record struct SessionProcessStart(int ProcessId, SafeProcessHandle? Handle);

/// <summary>Avvio non riuscito, con il codice Win32.</summary>
internal class UserProcessStartException : Exception
{
    public UserProcessStartException()
    {
    }

    public UserProcessStartException(string message)
        : base(message)
    {
    }

    public UserProcessStartException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public UserProcessStartException(int win32Error, Exception innerException)
        : base($"Avvio non riuscito (Win32 {win32Error}).", innerException)
    {
        Win32Error = win32Error;
    }

    public int Win32Error { get; }
}

/// <summary>
/// Avvio di programmi <b>come utente cliente</b> nella sua sessione (piano 040, par. 5.2): usato per la shell e, nel 044,
/// per le voci del catalogo. Nessuna shell intermedia, nessuna modifica al processo dopo la creazione.
/// </summary>
// Req: SC-01, AG-12
internal interface IUserProcessLauncher
{
    /// <summary>Voce del catalogo: nessun descrittore, handle del processo chiuso subito (giochi e anticheat invariati).</summary>
    Task<LaunchedProcess> StartAsync(ClientSession session, string executablePath, string? arguments, string? workingDirectory, CancellationToken cancellationToken);

    /// <summary>
    /// Shell (piano 069, par. 5.2-5.3): senza argomenti, con l'handle di creazione restituito in <see cref="LaunchedProcess.Handle"/>
    /// e, in <c>Wts</c>, con il descrittore ristretto di <see cref="ShellProcessSecurity"/> se
    /// <c>Agent:Shell:RestrictProcessAccess</c> e' attivo.
    /// </summary>
    Task<LaunchedProcess> StartShellAsync(ClientSession session, string executablePath, CancellationToken cancellationToken);
}

/// <summary>Avvio nativo nella sessione del cliente (<see cref="NativeSessions.StartProcessAsSessionUser"/>); sostituibile nei test.</summary>
internal delegate SessionProcessStart SessionProcessStarter(
    int sessionId,
    string executablePath,
    string commandLine,
    string workingDirectory,
    Func<IReadOnlyList<KeyValuePair<string, string>>, IReadOnlyList<KeyValuePair<string, string>>> environmentFilter,
    ProcessSecurity? security,
    bool keepHandle);

/// <summary>
/// <c>Wts</c>: token dell'utente della sessione, desktop <c>winsta0\default</c>, ambiente dell'utente (mai il token di SYSTEM)
/// filtrato da <see cref="ChildEnvironmentPolicy"/> (elenco di variabili ammesse, piano 054) per <b>tutti</b> i processi
/// avviati, shell e voci del catalogo (piano 051, Q87). Solo la shell nasce con il descrittore ristretto e con l'handle di
/// creazione restituito (piano 069, par. 5.2-5.3); con <c>Agent:Shell:RestrictProcessAccess = false</c> nessun descrittore,
/// un <c>Warning</c> e un avviso <c>shell-unrestricted</c> per avvio dell'agente (Q114). Piano 070, par. 5.2: prima di ogni avvio
/// si cerca il profilo registrato del cliente (<see cref="IClientProfileLocator"/>), da cui si ricavano le variabili di identita'
/// e cartelle; senza profilo valido, o con un profilo temporaneo, nessun avvio (<see cref="ProfileUnavailableException"/>).
/// Piano 077, par. 5.1: con <c>RestrictProcessAccess</c> la shell riceve anche la DACL predefinita del token
/// (<see cref="ProcessSecurity.DefaultDacl"/>), salvo <c>Agent:Shell:RestrictDefaultDacl = false</c> (<c>Warning</c> e avviso
/// <c>shell-default-dacl-unrestricted</c> una volta per avvio); le voci del catalogo mai.
/// </summary>
// Req: SC-01, SC-03, SC-04, SC-07, SC-12, AG-07, NF-09
internal sealed class WtsUserProcessLauncher : IUserProcessLauncher
{
    private readonly TimeProvider _time;
    private readonly ChildEnvironmentPolicy _environment;
    private readonly IClientProfileLocator _profiles;
    private readonly SessionProcessStarter _start;
    private readonly bool _restrictShell;
    private readonly bool _restrictDefaultDacl;
    private readonly IAlertReporter _alerts;
    private readonly ILogger<WtsUserProcessLauncher> _logger;
    private int _unrestrictedReported;
    private int _defaultDaclUnrestrictedReported;

    public WtsUserProcessLauncher(
        TimeProvider time,
        ChildEnvironmentPolicy environment,
        IClientProfileLocator profiles,
        IOptions<AgentOptions> options,
        IAlertReporter alerts,
        ILogger<WtsUserProcessLauncher> logger)
        : this(time, environment, profiles, options, alerts, logger, NativeSessions.StartProcessAsSessionUser)
    {
    }

    internal WtsUserProcessLauncher(
        TimeProvider time,
        ChildEnvironmentPolicy environment,
        IClientProfileLocator profiles,
        IOptions<AgentOptions> options,
        IAlertReporter alerts,
        ILogger<WtsUserProcessLauncher> logger,
        SessionProcessStarter start)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(alerts);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(start);
        _time = time;
        _environment = environment;
        _profiles = profiles;
        _restrictShell = options.Value.Shell.RestrictProcessAccess;
        _restrictDefaultDacl = options.Value.Shell.RestrictDefaultDacl;
        _alerts = alerts;
        _logger = logger;
        _start = start;
    }

    public Task<LaunchedProcess> StartAsync(ClientSession session, string executablePath, string? arguments, string? workingDirectory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var profile = RequireProfile(session);
        return Task.FromResult(Start(session, profile, executablePath, arguments, workingDirectory, security: null, keepHandle: false));
    }

    public Task<LaunchedProcess> StartShellAsync(ClientSession session, string executablePath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);

        // Piano 070: senza profilo nessun avvio, prima di qualunque altro effetto (avviso shell-unrestricted compreso).
        var profile = RequireProfile(session);
        ProcessSecurity? security = null;
        if (_restrictShell)
        {
            // Piano 077, par. 5.1: DACL predefinita del token solo con RestrictProcessAccess attivo.
            security = ShellProcessSecurity.Create(session.UserSid, _restrictDefaultDacl);
            if (!_restrictDefaultDacl && Interlocked.Exchange(ref _defaultDaclUnrestrictedReported, 1) == 0)
            {
                // Ripiego dichiarato se WebView2 non regge la DACL ristretta: mai silenzioso.
                AgentLog.ShellDefaultDaclUnrestricted(_logger);
                _alerts.Report(AgentAlertType.AgentError, "shell-default-dacl-unrestricted", ShellAlertTexts.DefaultDaclUnrestricted);
            }
        }
        else if (Interlocked.Exchange(ref _unrestrictedReported, 1) == 0)
        {
            // Q114: opzione di ripiego per WebView2, mai silenziosa.
            AgentLog.ShellProcessAccessUnrestricted(_logger);
            _alerts.Report(AgentAlertType.AgentError, "shell-unrestricted", ShellAlertTexts.Unrestricted);
        }

        return Task.FromResult(Start(session, profile, executablePath, null, null, security, keepHandle: true));
    }

    /// <summary>
    /// Profilo registrato e non temporaneo del cliente della sessione (piano 070, par. 5.2), altrimenti
    /// <see cref="ProfileUnavailableException"/>. Nel log solo la sessione e il motivo.
    /// </summary>
    private ClientProfile RequireProfile(ClientSession session)
    {
        SecurityIdentifier sid;
        try
        {
            sid = new SecurityIdentifier(session.UserSid);
        }
        catch (ArgumentException)
        {
            AgentLog.ClientProfileUnavailable(_logger, session.SessionId, "invalid-sid");
            throw new ProfileUnavailableException();
        }

        var profile = _profiles.TryGetProfile(sid);
        if (profile is null)
        {
            AgentLog.ClientProfileUnavailable(_logger, session.SessionId, "missing");
            throw new ProfileUnavailableException();
        }

        if (profile.IsTemporary)
        {
            AgentLog.ClientProfileUnavailable(_logger, session.SessionId, "temporary");
            throw new ProfileUnavailableException();
        }

        return profile;
    }

    private LaunchedProcess Start(ClientSession session, ClientProfile profile, string executablePath, string? arguments, string? workingDirectory, ProcessSecurity? security, bool keepHandle)
    {
        var directory = WorkingDirectoryFor(executablePath, workingDirectory);
        try
        {
            var started = _start(
                session.SessionId,
                executablePath,
                CommandLine.Build(executablePath, arguments),
                directory,
                block => _environment.Sanitize(block, profile, session),
                security,
                keepHandle);
            return new LaunchedProcess(started.ProcessId, _time.GetUtcNow(), keepHandle ? started.Handle : null);
        }
        catch (Win32Exception ex)
        {
            throw new UserProcessStartException(ex.NativeErrorCode, ex);
        }
        catch (InvalidDataException ex)
        {
            // Blocco d'ambiente dell'utente non leggibile: avvio fallito, mai l'ambiente non filtrato.
            throw new UserProcessStartException("Ambiente dell'utente non valido.", ex);
        }
    }

    internal static string WorkingDirectoryFor(string executablePath, string? workingDirectory) =>
        string.IsNullOrWhiteSpace(workingDirectory) ? Path.GetDirectoryName(executablePath) ?? Environment.CurrentDirectory : workingDirectory;
}

/// <summary><c>CurrentUser</c> (solo sviluppo, Q70): <c>Process.Start</c> con l'utente corrente, senza shell.</summary>
internal sealed class CurrentUserProcessLauncher : IUserProcessLauncher
{
    private readonly TimeProvider _time;

    public CurrentUserProcessLauncher(TimeProvider time)
    {
        _time = time;
    }

    public Task<LaunchedProcess> StartAsync(ClientSession session, string executablePath, string? arguments, string? workingDirectory, CancellationToken cancellationToken)
    {
        var info = CreateStartInfo(executablePath, arguments, workingDirectory);
        try
        {
            using var process = Process.Start(info) ?? throw new UserProcessStartException("Processo non creato.");
            return Task.FromResult(new LaunchedProcess(process.Id, _time.GetUtcNow()));
        }
        catch (Win32Exception ex)
        {
            throw new UserProcessStartException(ex.NativeErrorCode, ex);
        }
    }

    /// <summary>
    /// Shell in sviluppo (piano 069, par. 5.3): stesso avvio, ma l'handle di creazione di <see cref="Process"/> passa al chiamante
    /// (<see cref="LaunchedProcess.Handle"/>). L'oggetto <see cref="Process"/> non si rilascia: chiuderebbe l'handle; senza
    /// <c>Dispose</c> il suo finalizzatore non lo tocca e lo chiude solo il proprietario (il supervisore). Nessun descrittore.
    /// </summary>
    public Task<LaunchedProcess> StartShellAsync(ClientSession session, string executablePath, CancellationToken cancellationToken)
    {
        var info = CreateStartInfo(executablePath, null, null);
        try
        {
#pragma warning disable CA2000 // L'handle del processo passa al chiamante; Process non va rilasciato (vedi sopra).
            var process = Process.Start(info) ?? throw new UserProcessStartException("Processo non creato.");
#pragma warning restore CA2000
            return Task.FromResult(new LaunchedProcess(process.Id, _time.GetUtcNow(), process.SafeHandle));
        }
        catch (Win32Exception ex)
        {
            throw new UserProcessStartException(ex.NativeErrorCode, ex);
        }
    }

    /// <summary>
    /// Avvio senza shell con l'ambiente del processo corrente <b>non filtrato</b> (piano 051, criterio 4): serve a
    /// <c>dev.ps1 -Only Station</c> per passare <c>DOTNET_ENVIRONMENT</c> e <c>Shell__ClientUiDirectory</c> alla shell.
    /// </summary>
    internal static ProcessStartInfo CreateStartInfo(string executablePath, string? arguments, string? workingDirectory) => new(executablePath)
    {
        UseShellExecute = false,
        Arguments = arguments ?? string.Empty,
        WorkingDirectory = WtsUserProcessLauncher.WorkingDirectoryFor(executablePath, workingDirectory),
    };
}

/// <summary>
/// Riga di comando con le regole di <c>CommandLineToArgvW</c> (piano 040, par. 5.2): percorso sempre tra virgolette,
/// argomenti quotati solo se servono, barre rovesciate raddoppiate prima delle virgolette.
/// </summary>
// Req: AG-12
internal static class CommandLine
{
    public static string Build(string executablePath, string? arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        if (executablePath.Contains('"', StringComparison.Ordinal))
        {
            throw new ArgumentException("Il percorso non puo' contenere virgolette.", nameof(executablePath));
        }

        var quoted = "\"" + executablePath + "\"";
        return string.IsNullOrEmpty(arguments) ? quoted : quoted + " " + arguments;
    }

    public static string Build(string executablePath, IEnumerable<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return Build(executablePath, string.Join(' ', arguments.Select(Quote)));
    }

    public static string Quote(string argument)
    {
        ArgumentNullException.ThrowIfNull(argument);
        if (argument.Length > 0 && !argument.Any(c => c is ' ' or '\t' or '\n' or '\v' or '"'))
        {
            return argument;
        }

        var builder = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                builder.Append('\\', (backslashes * 2) + 1).Append('"');
            }
            else
            {
                builder.Append('\\', backslashes).Append(c);
            }

            backslashes = 0;
        }

        return builder.Append('\\', backslashes * 2).Append('"').ToString();
    }
}
