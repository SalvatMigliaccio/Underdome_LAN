using System.IO;
using System.IO.Pipes;
using Underdome.Shell.Interop;

namespace Underdome.Shell.Pipes;

/// <summary>Dati del processo server della pipe letti dal sistema (finti nei test).</summary>
// Req: SC-01
internal interface IPipeServerIdentity
{
    /// <summary>Processo che ha creato la pipe, o <see langword="null"/>.</summary>
    int? GetServerProcessId(NamedPipeClientStream pipe);

    /// <summary>Sessione Windows del processo, o <see langword="null"/>.</summary>
    int? GetSessionId(int processId);

    /// <summary>Percorso dell'immagine, o <see langword="null"/> se non leggibile.</summary>
    string? GetImagePath(int processId);
}

/// <summary>Implementazione con <c>GetNamedPipeServerProcessId</c>, <c>ProcessIdToSessionId</c> e <c>QueryFullProcessImageNameW</c>.</summary>
internal sealed class NativePipeServerIdentity : IPipeServerIdentity
{
    public int? GetServerProcessId(NamedPipeClientStream pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        return NativeProcesses.TryGetPipeServerProcessId(pipe.SafePipeHandle);
    }

    public int? GetSessionId(int processId) => NativeProcesses.TryGetSessionId(processId);

    public string? GetImagePath(int processId) => NativeProcesses.TryGetImagePath(processId);
}

/// <summary>Esito della verifica del server; <paramref name="Reason"/> è un codice per il log.</summary>
internal readonly record struct PipeServerVerification(bool Accepted, string Reason)
{
    public static PipeServerVerification Ok { get; } = new(true, "ok");

    public static PipeServerVerification Reject(string reason) => new(false, reason);
}

/// <summary>
/// Verifica che dall'altra parte della pipe ci sia l'agente prima di mandare qualunque messaggio (piano 042, par. 5.4):
/// processo nella sessione 0 dei servizi (un processo del cliente non può stare lì; non richiesto in Development, dove
/// l'agente gira da console) e, se il percorso dell'immagine è leggibile e configurato, uguale a
/// <c>Shell:AgentExecutablePath</c>.
/// </summary>
// Req: SC-01
internal sealed class PipeServerVerifier
{
    private readonly IPipeServerIdentity _identity;
    private readonly string _expectedPath;
    private readonly bool _isDevelopment;

    public PipeServerVerifier(IPipeServerIdentity identity, string expectedAgentPath, bool isDevelopment)
    {
        _identity = identity;
        _expectedPath = NormalizePath(expectedAgentPath);
        _isDevelopment = isDevelopment;
    }

    public PipeServerVerification Verify(int? processId)
    {
        if (processId is not { } pid || pid <= 0)
        {
            return PipeServerVerification.Reject("unknown-process");
        }

        if (!_isDevelopment)
        {
            var session = _identity.GetSessionId(pid);
            if (session is null)
            {
                return PipeServerVerification.Reject("session-unknown");
            }

            if (session != 0)
            {
                return PipeServerVerification.Reject("not-service-session");
            }
        }

        if (_expectedPath.Length > 0 && _identity.GetImagePath(pid) is { } actual
            && !string.Equals(NormalizePath(actual), _expectedPath, StringComparison.OrdinalIgnoreCase))
        {
            return PipeServerVerification.Reject("wrong-image-path");
        }

        return PipeServerVerification.Ok;
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.Trim();
        }
    }
}
