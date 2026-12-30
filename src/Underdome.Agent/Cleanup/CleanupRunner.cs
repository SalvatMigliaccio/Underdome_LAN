using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Commands;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;

namespace Underdome.Agent.Cleanup;

/// <summary>
/// Percorso di pulizia a passi (piano 038, par. 5.4; CV-02, SC-10, Q69):
/// <list type="number">
/// <item><c>CleanupPending = 1</c> nel journal ed evento <c>CleanupStarted</c>;</item>
/// <item>passi di <c>Agent:Cleanup:Steps</c> in ordine, ciascuno con il suo tempo massimo (<c>StepTimeouts</c> o
///   <c>StepTimeoutSeconds</c>, piano 071); in <c>CurrentUser</c> i passi del 071 si saltano (Q70);</item>
/// <item>passo fallito o oltre il tempo → <c>CleanupFailed(codice)</c>, Bloccata; l'avviso sul pannello lo crea il server
///   dall'evento (piano 071, Q119 = A: nessun <c>ReportAlert</c> in piu');</item>
/// <item>tutti riusciti: con l'insieme completo dei passi del 071 in <c>Wts</c> la pulizia e' completa e porta a Pronta senza
///   consenso; altrimenti senza <c>PartialCleanupAcknowledged</c> → <c>CleanupFailed("cleanup-incomplete")</c> (Q69);</item>
/// <item>riuscita → <c>CleanupSucceeded</c>, Pronta, sessione, pausa e richiesta di accesso azzerate.</item>
/// </list>
/// Un solo percorso alla volta; parte solo da Pulizia. Un riavvio a meta' lo ripete (<c>BootCompletedNoSession</c>). Il salto del
/// controllo dei reindirizzamenti chiesto con <c>RetryCleanup</c> (piano 078) passa alla pulizia in <see cref="CleanupRunState.BeginCleanup"/>
/// e si azzera alla fine, riuscita o no.
/// </summary>
// Req: CV-02, SC-10, AG-04, AG-05
internal sealed class CleanupRunner : ICleanupRunner, IDisposable
{
    private readonly IAgentJournal _journal;
    private readonly ILocalStateStore _state;
    private readonly IAgentClock _clock;
    private readonly TimeProvider _time;
    private readonly IReadOnlyList<ICleanupStep> _steps;
    private readonly AgentCleanupOptions _cleanupOptions;
    private readonly bool _partialAcknowledged;
    private readonly bool _complete;
    private readonly bool _devMode;
    private readonly CleanupRunState _runState;
    private readonly ILogger<CleanupRunner> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CleanupRunner(
        IAgentJournal journal,
        ILocalStateStore state,
        IAgentClock clock,
        TimeProvider time,
        IEnumerable<ICleanupStep> availableSteps,
        IOptions<AgentOptions> options,
        ILogger<CleanupRunner> logger,
        CleanupRunState? runState = null)
    {
        ArgumentNullException.ThrowIfNull(availableSteps);
        ArgumentNullException.ThrowIfNull(options);
        _journal = journal;
        _state = state;
        _clock = clock;
        _time = time;
        _logger = logger;
        _runState = runState ?? new CleanupRunState();
        var cleanup = options.Value.Cleanup;
        _cleanupOptions = cleanup;
        _partialAcknowledged = cleanup.PartialCleanupAcknowledged;
        _devMode = options.Value.SessionMode != AgentSessionMode.Wts;

        // Piano 071, par. 5.3: completa solo con tutti i passi del 071, in Wts (in CurrentUser i passi si saltano).
        _complete = !_devMode && CleanupStepNames.CompleteSet.All(name => cleanup.Steps.Contains(name, StringComparer.Ordinal));

        // Ordine da configurazione; un nome senza passo registrato e' un errore di configurazione (gia' fermato dal validatore).
        var byName = availableSteps.ToDictionary(s => s.Name, StringComparer.Ordinal);
        _steps = [.. cleanup.Steps.Select(name => byName.TryGetValue(name, out var step)
            ? step
            : throw new InvalidOperationException($"Passo di pulizia non disponibile: {name}."))];

        if (_partialAcknowledged && _complete)
        {
            AgentLog.PartialCleanupAcknowledgedIgnored(_logger);
        }
        else if (_partialAcknowledged)
        {
            AgentLog.PartialCleanupAcknowledged(_logger);
        }
    }

    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
            if (current.State != StationState.Cleaning)
            {
                // Es. due richieste di pulizia di fila: la seconda trova gia' Pronta o Bloccata.
                AgentLog.CleanupSkipped(_logger, current.State);
                return current.State == StationState.Ready;
            }

            await _state.UpdateAsync(s => s with { CleanupPending = true }, cancellationToken).ConfigureAwait(false);
            await _journal.AppendEventAsync(AgentEventType.CleanupStarted, null, _clock.UtcNow, cancellationToken).ConfigureAwait(false);
            _runState.BeginCleanup(_time.GetUtcNow());
            AgentLog.CleanupStarted(_logger, _steps.Count, _partialAcknowledged);

            foreach (var step in _steps)
            {
                if (_devMode && CleanupStepNames.WtsOnly.Contains(step.Name))
                {
                    // Q70: in sviluppo nessun passo tocca sessione, profilo o file dello sviluppatore.
                    AgentLog.CleanupStepSkippedDevMode(_logger, step.Name);
                    continue;
                }

                var result = await RunStepAsync(step, cancellationToken).ConfigureAwait(false);
                if (!result.Succeeded)
                {
                    var code = CommandErrorCodes.IsValid(result.ErrorCode) ? result.ErrorCode! : CommandErrorCodes.StepFailed;
                    AgentLog.CleanupStepFailed(_logger, step.Name, code);
                    await FailAsync(code, cancellationToken).ConfigureAwait(false);
                    return false;
                }

                AgentLog.CleanupStepSucceeded(_logger, step.Name);
            }

            if (!_complete && !_partialAcknowledged)
            {
                // Q69: senza i passi di M6 la pulizia non e' completa; senza consenso esplicito mai Pronta (SC-06, SC-10).
                await FailAsync(CommandErrorCodes.CleanupIncomplete, cancellationToken).ConfigureAwait(false);
                return false;
            }

            await _journal.AppendEventAsync(AgentEventType.CleanupSucceeded, null, _clock.UtcNow, cancellationToken).ConfigureAwait(false);
            var applied = await _state.ApplyAsync(
                StationTrigger.CleanupSucceeded,
                ActorType.Agent,
                s => LocalStateStore.WithSession(s, null) with
                {
                    CleanupPending = false,
                    AccessRequestStatus = LocalAccessRequestStatus.None,
                },
                cancellationToken).ConfigureAwait(false);
            AgentLog.CleanupSucceeded(_logger);
            return applied.IsSuccess;
        }
        finally
        {
            // Piano 078, par. 5.2: il salto del controllo dei reindirizzamenti vale per una sola pulizia; se la pulizia non e'
            // partita (stato diverso da Pulizia, errore prima dell'avvio) si scarta.
            _runState.DiscardRedirectionCheckSkip();
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private async Task<CleanupStepResult> RunStepAsync(ICleanupStep step, CancellationToken cancellationToken)
    {
        using var stepCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var running = step.RunAsync(stepCts.Token);
        var timeout = Task.Delay(_cleanupOptions.TimeoutFor(step.Name), _time, stepCts.Token);
        var finished = await Task.WhenAny(running, timeout).ConfigureAwait(false);
        if (finished != running)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await stepCts.CancelAsync().ConfigureAwait(false);
            ObserveLateCompletion(running);
            return CleanupStepResult.Failure(CommandErrorCodes.StepTimeout);
        }

        await stepCts.CancelAsync().ConfigureAwait(false);
        try
        {
            return await running.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Un passo che lancia e' un passo fallito: mai Pronta, dettagli solo nel log.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            AgentLog.CleanupStepError(_logger, step.Name, ex);
            return CleanupStepResult.Failure(CommandErrorCodes.StepFailed);
        }
    }

    private static void ObserveLateCompletion(Task<CleanupStepResult> running) =>
        _ = running.ContinueWith(
            t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    private async Task FailAsync(string code, CancellationToken cancellationToken)
    {
        await _journal.AppendEventAsync(AgentEventType.CleanupFailed, new CleanupFailedPayload(code), _clock.UtcNow, cancellationToken)
            .ConfigureAwait(false);
        await _state.ApplyAsync(StationTrigger.CleanupFailed, ActorType.Agent, s => s with { CleanupPending = false }, cancellationToken)
            .ConfigureAwait(false);
        // Piano 071, Q119 = A: l'avviso sul pannello lo crea il server dall'evento CleanupFailed (con il codice); il testo resta
        // solo nel log.
        AgentLog.CleanupFailed(_logger, code, CleanupMessages.For(code));
    }
}

/// <summary>Descrizioni dei codici di pulizia fallita, solo per il log (piano 071, Q119 = A; mai dati del cliente).</summary>
internal static class CleanupMessages
{
    public static string For(string code) => code switch
    {
        CommandErrorCodes.CleanupIncomplete =>
            "Pulizia incompleta: mancano i passi di pulizia del profilo e dei launcher. Postazione bloccata (consenso PartialCleanupAcknowledged assente).",
        CommandErrorCodes.StepTimeout => "Un passo della pulizia non e' terminato in tempo. Postazione bloccata.",
        CommandErrorCodes.AppsStillRunning => "Alcune applicazioni del cliente non si sono chiuse. Postazione bloccata.",
        CommandErrorCodes.ProfileRedirected => "Cartelle o variabili del cliente spostate fuori dal profilo. Postazione bloccata.",
        CommandErrorCodes.LogoffFailed => "Disconnessione del cliente non riuscita. Postazione bloccata.",
        CommandErrorCodes.ProfileDeleteFailed => "Profilo del cliente non eliminato. Postazione bloccata.",
        CommandErrorCodes.ProfileRemnants => "Restano chiavi o file del profilo del cliente. Postazione bloccata.",
        CommandErrorCodes.LauncherCleanFailed => "Pulizia dei file di un launcher non riuscita. Postazione bloccata.",
        CommandErrorCodes.FreshSessionTimeout => "Nuovo accesso automatico del cliente non avvenuto in tempo. Postazione bloccata.",
        CommandErrorCodes.TemporaryProfile => "Windows ha caricato un profilo temporaneo per il cliente. Postazione bloccata.",
        CommandErrorCodes.ClientAccountRejected =>
            "Account del cliente non ammesso (amministratore, gruppo vietato o fuori dal gruppo dei clienti): nessun logout ne' eliminazione del profilo. Postazione bloccata.",
        _ => "Pulizia della postazione non riuscita. Postazione bloccata.",
    };
}
