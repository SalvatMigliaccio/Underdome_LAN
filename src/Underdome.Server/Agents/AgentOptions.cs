using System.ComponentModel.DataAnnotations;

namespace Underdome.Server.Agents;

/// <summary>Sezione <c>Agents</c> (piano 010, Q22, Q24). Nessun valore predefinito nel codice (NF-09):
/// i valori stanno in <c>appsettings.json</c>; una chiave mancante (0) non supera la validazione.</summary>
// Req: SC-13, AG-02, PN-05, NF-09
public sealed class AgentOptions
{
    public const string SectionName = "Agents";

    /// <summary>Validita' del codice di registrazione monouso (Q22: 10 minuti).</summary>
    [Range(1, 1440)]
    public int EnrollmentCodeLifetimeMinutes { get; set; }

    /// <summary>Limite dei tentativi di registrazione per IP (Q22: 5 al minuto).</summary>
    public EnrollRateLimitOptions EnrollRateLimit { get; set; } = new();

    /// <summary>Keep-alive SignalR del server (Q24: 10 s).</summary>
    [Range(1, 3600)]
    public int HubKeepAliveSeconds { get; set; }

    /// <summary>Timeout del client SignalR (Q24: 30 s).</summary>
    [Range(1, 3600)]
    public int HubClientTimeoutSeconds { get; set; }

    /// <summary>Intervallo dell'heartbeat comunicato all'agente in <c>StationConfig</c> (par. 4: 10 s).</summary>
    [Range(1, 3600)]
    public int HeartbeatIntervalSeconds { get; set; }

    /// <summary>Senza messaggi per questo tempo la postazione e' <c>Offline</c> (Q24: 30 s).</summary>
    [Range(1, 3600)]
    public int OfflineAfterSeconds { get; set; }

    /// <summary>Controllo della presenza (Q24: ogni 5 s).</summary>
    [Range(1, 3600)]
    public int PresenceCheckSeconds { get; set; }

    /// <summary>Dimensione massima di un messaggio dell'hub.</summary>
    [Range(1024, 16 * 1024 * 1024)]
    public int MaxMessageBytes { get; set; }

    /// <summary>Rivalidazione dei token delle connessioni aperte (Q24: 30 s).</summary>
    [Range(1, 3600)]
    public int TokenRevalidationSeconds { get; set; }

    /// <summary>Numero massimo di eventi accettati in un singolo lotto <c>ReportEvents</c> (piano 013: 200).</summary>
    [Range(1, 10000)]
    public int MaxEventsPerBatch { get; set; }

    /// <summary>Scarto massimo ammesso nel futuro per <c>OccurredAt</c> degli eventi dell'agente (Q24, piano 013: 120 s).</summary>
    [Range(1, 3600)]
    public int MaxClockSkewSeconds { get; set; }

    /// <summary>Intervallo massimo dopo <c>ExpiresAt</c> (oltre <see cref="MaxClockSkewSeconds"/>) entro cui un
    /// <c>CleanupStarted</c> si collega a un "Riprova pulizia" consegnato e poi scaduto (piano 056: 60 s).</summary>
    // Req: SC-10, D-22, NF-09
    [Range(0, 600)]
    public int RetryCleanupExpiredGraceSeconds { get; set; }

    /// <summary>Limite di frequenza per postazione su <c>ReportAlert</c> (SC-13, piano 013: 30 ogni 60 s).</summary>
    public AlertRateLimitOptions AlertRateLimit { get; set; } = new();

    /// <summary>Controlli tra valori: il timeout del client supera il keep-alive, l'offline l'heartbeat,
    /// il limite globale di registrazione e' almeno pari a quello per IP e il rate limit degli avvisi e' positivo.</summary>
    public static bool IsConsistent(AgentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.EnrollRateLimit is { PermitLimit: >= 1, WindowSeconds: >= 1 } limit
            && limit.GlobalPermitLimit >= limit.PermitLimit
            && options.AlertRateLimit is { PermitLimit: >= 1, WindowSeconds: >= 1 }
            && options.HubClientTimeoutSeconds > options.HubKeepAliveSeconds
            && options.OfflineAfterSeconds > options.HeartbeatIntervalSeconds;
    }
}

/// <summary>Sotto-sezione <c>Agents:AlertRateLimit</c>: finestra fissa per postazione su <c>ReportAlert</c> (SC-13).</summary>
public sealed class AlertRateLimitOptions
{
    public int PermitLimit { get; set; }

    public int WindowSeconds { get; set; }
}

/// <summary>Sotto-sezione <c>Agents:EnrollRateLimit</c>: finestra fissa per IP remoto e globale (SC-13).</summary>
public sealed class EnrollRateLimitOptions
{
    public int PermitLimit { get; set; }

    public int GlobalPermitLimit { get; set; }

    public int WindowSeconds { get; set; }
}
