using System.IO.Pipes;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Interop;
using Underdome.Agent.Processes;
using Underdome.Agent.Session;
using Underdome.Agent.Shell;

namespace Underdome.Agent.Pipes;

/// <summary>Dati del processo client della pipe letti dal sistema (finti nei test).</summary>
// Req: SC-01, AG-12
internal interface IPipeClientIdentity
{
    /// <summary>Processo collegato alla pipe del server, o <see langword="null"/>.</summary>
    int? GetClientProcessId(NamedPipeServerStream pipe);

    /// <summary>Sessione Windows del processo, o <see langword="null"/>.</summary>
    int? GetSessionId(int processId);

    /// <summary>SID dell'utente del token del processo, o <see langword="null"/> se l'accesso è negato.</summary>
    string? GetUserSid(int processId);
}

/// <summary>Implementazione con <c>GetNamedPipeClientProcessId</c>, <c>ProcessIdToSessionId</c> e <c>OpenProcessToken(TOKEN_QUERY)</c>.</summary>
internal sealed class NativePipeClientIdentity : IPipeClientIdentity
{
    public int? GetClientProcessId(NamedPipeServerStream pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        return NativeSessions.TryGetPipeClientProcessId(pipe.SafePipeHandle);
    }

    public int? GetSessionId(int processId) => NativeSessions.TryGetProcessSessionId(processId);

    public string? GetUserSid(int processId) => NativeSessions.TryGetProcessUserSid(processId);
}

/// <summary>Esito della verifica del chiamante; <paramref name="Reason"/> è un codice per il log.</summary>
internal readonly record struct PipeClientVerification(bool Accepted, string Reason)
{
    public static PipeClientVerification Ok { get; } = new(true, "ok");

    /// <summary>Piano 054: processo diverso dalla shell avviata o adottata dal supervisore.</summary>
    public const string NotSupervisedShell = "not-supervised-shell";

    public static PipeClientVerification Reject(string reason) => new(false, reason);
}

/// <summary>
/// Verifica del processo collegato alla pipe prima di leggere qualunque messaggio (piano 041, par. 5.2): immagine uguale a
/// <c>Agent:Shell:ExecutablePath</c>, sessione uguale a quella del cliente, utente del token uguale al cliente; dal piano 054
/// (rilievo I-B) anche PID uguale a quello della shell sorvegliata (<see cref="SupervisedShellProcess"/>): una copia avviata a
/// mano dal cliente, con il proprio ambiente, non e' accettata. Alza l'asticella; la protezione principale resta l'elenco
/// chiuso delle richieste (SC-01, AG-07).
/// </summary>
// Req: SC-01
internal sealed class PipeClientVerifier
{
    private readonly IPipeClientIdentity _identity;
    private readonly IProcessSnapshot _processes;
    private readonly IClientSessionTracker _sessions;
    private readonly SupervisedShellProcess _supervised;
    private readonly AgentOptions _options;

    public PipeClientVerifier(
        IPipeClientIdentity identity,
        IProcessSnapshot processes,
        IClientSessionTracker sessions,
        SupervisedShellProcess supervised,
        IOptions<AgentOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _identity = identity;
        _processes = processes;
        _sessions = sessions;
        _supervised = supervised;
        _options = options.Value;
    }

    public PipeClientVerification Verify(int? processId)
    {
        if (processId is not { } pid)
        {
            return PipeClientVerification.Reject("unknown-process");
        }

        var expectedPath = _options.Shell.ExpandedExecutablePath;
        if (expectedPath.Length == 0)
        {
            return PipeClientVerification.Reject("shell-not-configured");
        }

        if (_sessions.Current is not { } session)
        {
            return PipeClientVerification.Reject("no-client-session");
        }

        if (_supervised.ProcessId != pid)
        {
            return PipeClientVerification.Reject(PipeClientVerification.NotSupervisedShell);
        }

        var path = _processes.TryGetImagePath(pid);
        if (path is null || !SamePath(path, expectedPath))
        {
            return PipeClientVerification.Reject("path-mismatch");
        }

        if (_identity.GetSessionId(pid) != session.SessionId)
        {
            return PipeClientVerification.Reject("session-mismatch");
        }

        var sid = _identity.GetUserSid(pid);
        return sid is not null && string.Equals(sid, session.UserSid, StringComparison.OrdinalIgnoreCase)
            ? PipeClientVerification.Ok
            : PipeClientVerification.Reject("user-mismatch");
    }

    private static bool SamePath(string actual, string expected)
    {
        try
        {
            return string.Equals(Path.GetFullPath(actual), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
