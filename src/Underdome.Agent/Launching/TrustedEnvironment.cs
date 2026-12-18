namespace Underdome.Agent.Launching;

/// <summary>
/// Valori della macchina per le cartelle di sistema dell'ambiente dei processi del cliente (piano 051, par. 5.1). Letti una
/// volta all'avvio dall'ambiente del processo dell'agente: per il servizio SYSTEM e' l'ambiente della macchina (HKLM), che il
/// cliente non puo' modificare. Immutabili. Mai scritti nei log.
/// </summary>
// Req: SC-01
internal sealed class TrustedEnvironment
{
    public TrustedEnvironment(IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var copy = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in values)
        {
            copy[pair.Key] = pair.Value;
        }

        Values = copy;
    }

    /// <summary>Nome → valore della macchina (<see langword="null"/> se la variabile manca).</summary>
    public IReadOnlyDictionary<string, string?> Values { get; }

    /// <summary>Valori dall'ambiente del processo corrente (l'agente).</summary>
    public static TrustedEnvironment FromCurrentProcess() =>
        new(ChildEnvironment.MachineVariables.ToDictionary(name => name, Environment.GetEnvironmentVariable, StringComparer.OrdinalIgnoreCase));

    /// <summary>Filtro da passare all'avvio dei processi del cliente.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Sanitize(IReadOnlyList<KeyValuePair<string, string>> source) =>
        ChildEnvironment.Sanitize(source, Values);
}
