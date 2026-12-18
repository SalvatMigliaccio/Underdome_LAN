using System.Collections;

namespace Underdome.Agent.Launching;

/// <summary>
/// Ambiente della macchina per i processi del cliente (piano 051, par. 5.1; piano 054, par. 5.1, Q91): <b>tutto</b> l'ambiente
/// del processo dell'agente, letto una volta all'avvio. Per il servizio SYSTEM e' costruito da <c>HKLM</c> e dalla chiave del
/// servizio, che il cliente non puo' modificare. Immutabile. Mai scritto nei log.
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

    /// <summary>Tutto l'ambiente del processo corrente (l'agente).</summary>
    public static TrustedEnvironment FromCurrentProcess()
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name && name.Length > 0)
            {
                values[name] = entry.Value as string;
            }
        }

        return new TrustedEnvironment(values);
    }
}
