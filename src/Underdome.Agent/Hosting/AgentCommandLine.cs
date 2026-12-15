namespace Underdome.Agent.Hosting;

/// <summary>Sottocomando richiesto (piano 036, par. 5.1).</summary>
internal enum AgentCommand
{
    /// <summary>Esecuzione normale: servizio o console.</summary>
    Run,
    Enroll,
    Status,
}

/// <summary>Riga di comando divisa tra sottocomando, argomenti del sottocomando e impostazioni per l'host
/// (<c>--Agent:Chiave=valore</c>): il codice di registrazione non arriva mai alla configurazione dell'host.</summary>
internal sealed record AgentCommandLine(AgentCommand Command, IReadOnlyList<string> CommandArgs, string[] HostArgs)
{
    private static readonly string[] EnrollOptions = ["--server", "--ca-file", "--ca-sha256", "--code"];

    /// <summary>Divide <paramref name="args"/>; <see langword="null"/> e un messaggio se il sottocomando e' sconosciuto.</summary>
    public static AgentCommandLine? Parse(string[] args, out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        error = null;
        if (args.Length == 0 || args[0].StartsWith('-'))
        {
            return new AgentCommandLine(AgentCommand.Run, [], args);
        }

        var command = args[0].ToLowerInvariant() switch
        {
            "enroll" => AgentCommand.Enroll,
            "status" => AgentCommand.Status,
            _ => (AgentCommand?)null,
        };
        if (command is null)
        {
            error = "Sottocomando sconosciuto. Usare 'enroll', 'status' o nessun sottocomando.";
            return null;
        }

        var commandArgs = new List<string>();
        var hostArgs = new List<string>();
        for (var i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            var name = arg.Split('=', 2)[0];
            if (command == AgentCommand.Enroll && EnrollOptions.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                commandArgs.Add(arg);
                if (!arg.Contains('=', StringComparison.Ordinal) && i + 1 < args.Length)
                {
                    commandArgs.Add(args[++i]);
                }
            }
            else if (arg.StartsWith("--", StringComparison.Ordinal) && arg.Contains('=', StringComparison.Ordinal))
            {
                hostArgs.Add(arg);
            }
            else
            {
                // Argomento sconosciuto: lo valida il sottocomando (enroll) o e' un errore d'uso (status).
                commandArgs.Add(arg);
            }
        }

        if (command == AgentCommand.Status && commandArgs.Count > 0)
        {
            error = "'status' non accetta argomenti.";
            return null;
        }

        return new AgentCommandLine(command.Value, commandArgs, [.. hostArgs]);
    }
}
