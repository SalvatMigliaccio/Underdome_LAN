namespace Underdome.Agent.Hosting;

/// <summary>Codici di uscita dell'agente (piano 036, par. 5.1; come D-30 sul server). Con un codice diverso da 0
/// il Gestore servizi riavvia il servizio secondo le azioni di ripristino (AG-01).</summary>
// Req: AG-01, NF-09
internal static class AgentExitCodes
{
    public const int Success = 0;

    /// <summary>Errore operativo: server irraggiungibile, codice rifiutato, errore imprevisto.</summary>
    public const int OperationalError = 1;

    /// <summary>Uso errato della riga di comando o privilegi insufficienti.</summary>
    public const int Usage = 2;

    /// <summary>Configurazione o dati non validi (opzioni, ACL, impronta della CA, journal).</summary>
    public const int InvalidConfiguration = 3;
}

/// <summary>Un controllo di avvio ha fermato l'agente: il componente ha gia' scritto il proprio evento.</summary>
internal sealed class AgentStartupException : Exception
{
    public AgentStartupException(int exitCode, string reason)
        : base(reason)
    {
        ExitCode = exitCode;
    }

    public AgentStartupException()
        : this(AgentExitCodes.InvalidConfiguration, "Avvio interrotto.")
    {
    }

    public AgentStartupException(string message)
        : this(AgentExitCodes.InvalidConfiguration, message)
    {
    }

    public AgentStartupException(string message, Exception innerException)
        : base(message, innerException)
    {
        ExitCode = AgentExitCodes.InvalidConfiguration;
    }

    public int ExitCode { get; }
}
