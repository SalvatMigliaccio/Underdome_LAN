using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using Underdome.Agent.Interop;
using Underdome.Agent.Session;

namespace Underdome.Agent.Launching;

/// <summary>Processo avviato come utente cliente.</summary>
internal sealed record LaunchedProcess(int ProcessId, DateTimeOffset StartedAt);

/// <summary>Avvio non riuscito, con il codice Win32.</summary>
internal sealed class UserProcessStartException : Exception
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
    Task<LaunchedProcess> StartAsync(ClientSession session, string executablePath, string? arguments, string? workingDirectory, CancellationToken cancellationToken);
}

/// <summary>Avvio nativo nella sessione del cliente (<see cref="NativeSessions.StartProcessAsSessionUser"/>); sostituibile nei test.</summary>
internal delegate int SessionProcessStarter(
    int sessionId,
    string executablePath,
    string commandLine,
    string workingDirectory,
    Func<IReadOnlyList<KeyValuePair<string, string>>, IReadOnlyList<KeyValuePair<string, string>>> environmentFilter);

/// <summary>
/// <c>Wts</c>: token dell'utente della sessione, desktop <c>winsta0\default</c>, ambiente dell'utente (mai il token di SYSTEM)
/// filtrato da <see cref="ChildEnvironmentPolicy"/> (elenco di variabili ammesse, piano 054) per <b>tutti</b> i processi
/// avviati, shell e voci del catalogo (piano 051, Q87).
/// </summary>
// Req: SC-01, SC-03, SC-04, SC-12
internal sealed class WtsUserProcessLauncher : IUserProcessLauncher
{
    private readonly TimeProvider _time;
    private readonly ChildEnvironmentPolicy _environment;
    private readonly SessionProcessStarter _start;

    public WtsUserProcessLauncher(TimeProvider time, ChildEnvironmentPolicy environment)
        : this(time, environment, NativeSessions.StartProcessAsSessionUser)
    {
    }

    internal WtsUserProcessLauncher(TimeProvider time, ChildEnvironmentPolicy environment, SessionProcessStarter start)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(start);
        _time = time;
        _environment = environment;
        _start = start;
    }

    public Task<LaunchedProcess> StartAsync(ClientSession session, string executablePath, string? arguments, string? workingDirectory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var directory = WorkingDirectoryFor(executablePath, workingDirectory);
        try
        {
            var pid = _start(session.SessionId, executablePath, CommandLine.Build(executablePath, arguments), directory, _environment.Sanitize);
            return Task.FromResult(new LaunchedProcess(pid, _time.GetUtcNow()));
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
