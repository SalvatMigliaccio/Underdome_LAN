using Underdome.Contracts.Agents;

namespace Underdome.Server.Commands;

/// <summary>Sezione <c>Commands</c> (piano 011, par. 5.4). Nessun valore predefinito nel codice (NF-09):
/// i valori stanno in <c>appsettings.json</c>; una chiave mancante (0) non supera la validazione.</summary>
// Req: AG-03, NF-09
public sealed class CommandOptions
{
    public const string SectionName = "Commands";

    /// <summary>Scadenza predefinita dei comandi interattivi in secondi (par. 5.4: 30 s).</summary>
    public int DefaultExpirySeconds { get; set; }

    /// <summary>Scadenze specifiche per tipo di comando in secondi (par. 5.4: 600 s per Shutdown, EnterMaintenance, Restart, BeginCleanup).</summary>
    public Dictionary<string, int> ExpiryOverridesSeconds { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Intervallo del servizio di scadenza dei comandi in secondi (par. 5.4: 5 s).</summary>
    public int SweepIntervalSeconds { get; set; }

    /// <summary>Limite per postazione sulle righe di audit dei <c>CommandResult</c> estranei
    /// (piano 030, par. 5.2, Q56: 5 ogni 60 s in <c>appsettings.json</c>).</summary>
    public ForeignResultAuditLimitOptions ForeignResultAuditLimit { get; set; } = new();

    /// <summary>Restituisce la scadenza configurata per <paramref name="type"/>.</summary>
    public TimeSpan GetExpiry(CommandType type)
    {
        var name = type.ToString();
        if (ExpiryOverridesSeconds is not null)
        {
            if (ExpiryOverridesSeconds.TryGetValue(name, out var seconds))
            {
                return TimeSpan.FromSeconds(seconds);
            }

            foreach (var (key, value) in ExpiryOverridesSeconds)
            {
                if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                {
                    return TimeSpan.FromSeconds(value);
                }
            }
        }

        return TimeSpan.FromSeconds(DefaultExpirySeconds);
    }
}

/// <summary>Sotto-sezione <c>Commands:ForeignResultAuditLimit</c>: finestra fissa per postazione (piano 030, par. 5.2).
/// Nessun valore predefinito nel codice (NF-09): una chiave mancante (0) non supera la validazione.</summary>
// Req: NF-04, NF-06, NF-09
public sealed class ForeignResultAuditLimitOptions
{
    public int PermitLimit { get; set; }

    public int WindowSeconds { get; set; }
}
