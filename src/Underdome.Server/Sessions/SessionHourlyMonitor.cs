using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Sessions;

/// <summary>Sezione <c>Sessions</c> (piano 017, par. 5.3; PN-05, Q47, NF-09). Nessun valore predefinito nel codice:
/// i valori stanno in <c>appsettings.json</c>; una chiave mancante (0) non supera la validazione.</summary>
// Req: PN-05, NF-09
public sealed class SessionMonitoringOptions
{
    public const string SectionName = "Sessions";

    /// <summary>Intervallo in secondi del controllo per gli avvisi orari di sessione (par. 5.3: 60 s).</summary>
    public int HourlyAlertCheckSeconds { get; set; }
}

/// <summary>Validazione all'avvio della sezione <c>Sessions</c> (piano 017, par. 5.3; NF-09, D-30).</summary>
// Req: PN-05, NF-09
public sealed class SessionMonitoringOptionsValidator : IValidateOptions<SessionMonitoringOptions>
{
    public const int MaxHourlyAlertCheckSeconds = 3600;

    public ValidateOptionsResult Validate(string? name, SessionMonitoringOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.HourlyAlertCheckSeconds is < 1 or > MaxHourlyAlertCheckSeconds)
        {
            return ValidateOptionsResult.Fail(
                $"NF-09: Sessions:HourlyAlertCheckSeconds deve essere compreso tra 1 e {MaxHourlyAlertCheckSeconds}.");
        }

        return ValidateOptionsResult.Success;
    }
}

/// <summary>
/// Controlla ogni <c>Sessions:HourlyAlertCheckSeconds</c> le sessioni aperte ed emette un avviso
/// <see cref="AlertType.SessionHourly"/> per ogni ora intera di tempo effettivo fatturabile compiuta
/// (escludendo attesa pre-gioco TR-03 e pause TR-05), solo se <c>Alerts.SessionHourly == true</c>
/// (piano 017, par. 5.3; PN-05, Q47). Attende <c>ApplicationStarted</c>.
/// </summary>
// Req: PN-05, TR-03, TR-05, NF-09
public sealed class SessionHourlyMonitor : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly IOptions<SessionMonitoringOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<SessionHourlyMonitor> _logger;

    public SessionHourlyMonitor(
        IServiceScopeFactory scopes,
        IHostApplicationLifetime lifetime,
        IOptions<SessionMonitoringOptions> options,
        TimeProvider time,
        ILogger<SessionHourlyMonitor> logger)
    {
        _scopes = scopes;
        _lifetime = lifetime;
        _options = options;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await WaitForApplicationStartedAsync(stoppingToken).ConfigureAwait(false);

            var interval = TimeSpan.FromSeconds(_options.Value.HourlyAlertCheckSeconds);
            using var timer = new PeriodicTimer(interval, _time);
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await CheckOnceAsync(stoppingToken).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // Il controllo periodico non deve fermare il servizio: errore registrato, si riprova al giro dopo.
                catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    PanelLog.SessionHourlyMonitorFailed(_logger, ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // arresto del servizio
        }
    }

    /// <summary>Esegue un singolo giro di verifica e restituisce il numero di avvisi creati.</summary>
    public async Task<int> CheckOnceAsync(CancellationToken cancellationToken = default)
    {
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsStore>();
            var enabled = await settings.GetBoolAsync(SettingKeys.AlertsSessionHourly, cancellationToken).ConfigureAwait(false);
            if (!enabled)
            {
                return 0;
            }

            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var openSessions = await db.Sessions.AsNoTracking()
                .Where(s => s.Status == SessionStatus.Open)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            if (openSessions.Count == 0)
            {
                return 0;
            }

            var billing = scope.ServiceProvider.GetRequiredService<ISessionBilling>();
            var alerts = scope.ServiceProvider.GetRequiredService<IAlertWriter>();

            var stationIds = openSessions.Select(s => s.StationId).Distinct().ToList();
            var stationNumbers = await db.Stations.AsNoTracking()
                .Where(s => stationIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, s => s.Number, cancellationToken)
                .ConfigureAwait(false);

            var sessionIds = openSessions.Select(s => s.Id).ToList();
            var existingAlerts = await db.Alerts.AsNoTracking()
                .Where(a => a.SessionId != null
                    && sessionIds.Contains(a.SessionId.Value)
                    && a.Type == AlertType.SessionHourly
                    && a.DetailsJson != null)
                .Select(a => new { SessionId = a.SessionId!.Value, DetailsJson = a.DetailsJson! })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var raisedHoursBySession = new Dictionary<Guid, HashSet<int>>();
            foreach (var existing in existingAlerts)
            {
                if (TryReadHourIndex(existing.DetailsJson, out var hourIndex))
                {
                    if (!raisedHoursBySession.TryGetValue(existing.SessionId, out var set))
                    {
                        set = [];
                        raisedHoursBySession[existing.SessionId] = set;
                    }

                    set.Add(hourIndex);
                }
            }

            var raisedCount = 0;
            foreach (var session in openSessions)
            {
                var result = await billing.CalculateAsync(session, cancellationToken).ConfigureAwait(false);
                var completedHours = (int)(result.EffectiveSeconds / 3600L);
                if (completedHours < 1)
                {
                    continue;
                }

                if (raisedHoursBySession.TryGetValue(session.Id, out var hours) && hours.Contains(completedHours))
                {
                    continue;
                }

                var stationNumber = stationNumbers.GetValueOrDefault(session.StationId, 0);
                await alerts.RaiseAsync(
                    AlertType.SessionHourly,
                    stationId: session.StationId,
                    sessionId: session.Id,
                    details: new
                    {
                        stationId = session.StationId,
                        stationNumber,
                        sessionId = session.Id,
                        hourIndex = completedHours,
                        effectiveSeconds = result.EffectiveSeconds,
                        amountCents = result.AmountCents,
                    },
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                if (!raisedHoursBySession.TryGetValue(session.Id, out hours))
                {
                    hours = [];
                    raisedHoursBySession[session.Id] = hours;
                }

                hours.Add(completedHours);
                raisedCount++;
                PanelLog.SessionHourlyAlertRaised(_logger, stationNumber, completedHours, session.Id);
            }

            return raisedCount;
        }
    }

    private static bool TryReadHourIndex(string detailsJson, out int hourIndex)
    {
        hourIndex = 0;
        try
        {
            using var doc = JsonDocument.Parse(detailsJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("hourIndex", out var prop)
                && prop.TryGetInt32(out hourIndex);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task WaitForApplicationStartedAsync(CancellationToken cancellationToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (_lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
        using (cancellationToken.Register(() => started.TrySetCanceled(cancellationToken)))
        {
            await started.Task.ConfigureAwait(false);
        }
    }
}
