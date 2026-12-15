using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Enrollment;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Connection;

/// <summary>
/// <c>Hello</c> e riconciliazione con la risposta del server (piano 037, par. 5.3 e 5.4). Il server e' l'autorita':
/// l'agente adotta sessione e stato del server, ma non torna indietro finche' ha eventi non ancora consegnati.
/// </summary>
// Req: AG-02, TR-04, WL-01
internal sealed class HelloReconciler
{
    private readonly IAgentJournal _journal;
    private readonly IAgentClock _clock;
    private readonly ILocalStateStore _state;
    private readonly ServerDataStore _serverData;
    private readonly IBootState _boot;
    private readonly IAlertReporter _alerts;
    private readonly TimeProvider _time;
    private readonly AgentOptions _options;
    private readonly ILogger<HelloReconciler> _logger;

    public HelloReconciler(
        IAgentJournal journal,
        IAgentClock clock,
        ILocalStateStore state,
        ServerDataStore serverData,
        IBootState boot,
        IAlertReporter alerts,
        TimeProvider time,
        IOptions<AgentOptions> options,
        ILogger<HelloReconciler> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _journal = journal;
        _clock = clock;
        _state = state;
        _serverData = serverData;
        _boot = boot;
        _alerts = alerts;
        _time = time;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary><c>AgentHello</c> con i dati del journal.</summary>
    public async Task<AgentHello> BuildHelloAsync(string macAddress, CancellationToken cancellationToken)
    {
        var state = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
        var sequences = await _journal.GetSequencesAsync(cancellationToken).ConfigureAwait(false);
        var lastCommand = await _journal.GetLastExecutedCommandIdAsync(cancellationToken).ConfigureAwait(false);
        var boot = await _journal.GetBootInfoAsync(cancellationToken).ConfigureAwait(false);
        return new AgentHello(
            AgentProtocol.Version,
            EnrollCommand.AgentVersion,
            macAddress,
            state.State,
            state.OpenSessionId,
            sequences.LastAckedSequence,
            lastCommand,
            await GetLocalCatalogVersionAsync(cancellationToken).ConfigureAwait(false),
            boot.BootedAt ?? _clock.UtcNow);
    }

    /// <summary>Applica la risposta: orologio, configurazione, sequenze, sessione, catalogo.</summary>
    public async Task ApplyAsync(HelloResponse response, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);

        // Par. 5.3: scarto con l'ora del server, salvato per gli avvii senza server.
        var offset = response.ServerTime - _time.GetUtcNow();
        _clock.SetOffset(offset);
        await _journal.SetMetaAsync(JournalMetaKeys.ClockOffsetTicks, offset.Ticks.ToString(CultureInfo.InvariantCulture), cancellationToken)
            .ConfigureAwait(false);
        if (offset.Duration() > TimeSpan.FromSeconds(_options.Clock.WarnSkewSeconds))
        {
            var seconds = (long)offset.TotalSeconds;
            AgentLog.ClockSkewDetected(_logger, seconds, _options.Clock.WarnSkewSeconds);
            _alerts.Report(
                AgentAlertType.AgentError,
                "clock-skew",
                string.Create(CultureInfo.InvariantCulture, $"Orologio della postazione scostato di {seconds} s dal server."));
        }

        // 1. Configurazione.
        await _serverData.SaveConfigAsync(response.Config, cancellationToken).ConfigureAwait(false);

        // 2. Sequenze: si conferma quello che il server ha gia'; se e' indietro si rimanda da li'.
        var sequences = await _journal.GetSequencesAsync(cancellationToken).ConfigureAwait(false);
        if (response.ServerLastSequence > sequences.LastAckedSequence)
        {
            await _journal.AcknowledgeAsync(response.ServerLastSequence, cancellationToken).ConfigureAwait(false);
        }
        else if (response.ServerLastSequence < sequences.LastAckedSequence)
        {
            AgentLog.ServerSequenceBehind(_logger, response.ServerLastSequence, sequences.LastAckedSequence);
        }

        // 3. Sessione: quella aperta dal server vince (aperta mentre la postazione era spenta, o journal perso).
        var local = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
        if (response.OpenSession is { Status: SessionStatusView.Open } session)
        {
            await _serverData.SaveSessionAsync(session, cancellationToken).ConfigureAwait(false);
            if (session.SessionId != local.OpenSessionId)
            {
                local = await _state.UpdateAsync(s => LocalStateStore.WithSession(s, session), cancellationToken).ConfigureAwait(false);
            }
        }

        // Dopo l'avvio lo stato del server e' l'autorita', ma solo quando il server ha gia' tutti i nostri eventi:
        // altrimenti si tornerebbe indietro prima che li applichi. Senza sessione sul server quella locale resta
        // fino a EndSession/BeginCleanup (chiusura offline, docs/04 par. 3).
        var keepLocalSession = response.OpenSession is not { Status: SessionStatusView.Open } && local.OpenSessionId is not null;
        if (_boot.IsCompleted && local.State != response.ServerState && !keepLocalSession)
        {
            var pending = (await _journal.GetSequencesAsync(cancellationToken).ConfigureAwait(false)).PendingEvents;
            if (pending == 0)
            {
                await _state.AdoptServerStateAsync(response.ServerState, response.OpenSession, cancellationToken).ConfigureAwait(false);
            }
        }

        // 5. Catalogo da aggiornare (piano 039).
        if (response.CatalogVersion != await GetLocalCatalogVersionAsync(cancellationToken).ConfigureAwait(false))
        {
            _serverData.NotifyCatalogOutdated(response.CatalogVersion);
        }
    }

    private async Task<long> GetLocalCatalogVersionAsync(CancellationToken cancellationToken)
    {
        var text = await _journal.GetMetaAsync(JournalMetaKeys.CatalogVersion, cancellationToken).ConfigureAwait(false);
        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var version) ? version : 0;
    }
}
