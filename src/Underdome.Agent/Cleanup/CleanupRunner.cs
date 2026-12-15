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
/// <item>passi di <c>Agent:Cleanup:Steps</c> in ordine, ciascuno con <c>StepTimeoutSeconds</c>;</item>
/// <item>passo fallito o oltre il tempo → <c>CleanupFailed(codice)</c>, avviso, Bloccata;</item>
/// <item>tutti riusciti ma senza <c>PartialCleanupAcknowledged</c> → <c>CleanupFailed("cleanup-incomplete")</c>: in M4
///   nessuna postazione torna Pronta senza i passi di M6 se non c'e' il consenso esplicito;</item>
/// <item>riuscita → <c>CleanupSucceeded</c>, Pronta, sessione, pausa e richiesta di accesso azzerate.</item>
/// </list>
/// Un solo percorso alla volta; parte solo da Pulizia. Un riavvio a meta' lo ripete (<c>BootCompletedNoSession</c>).
/// </summary>
// Req: CV-02, SC-10, AG-04, AG-05
internal sealed class CleanupRunner : ICleanupRunner, IDisposable
{
    private readonly IAgentJournal _journal;
    private readonly ILocalStateStore _state;
    private readonly IAgentClock _clock;
    private readonly IAlertReporter _alerts;
    private readonly TimeProvider _time;
    private readonly IReadOnlyList<ICleanupStep> _steps;
    private readonly TimeSpan _stepTimeout;
    private readonly bool _partialAcknowledged;
    private readonly ILogger<CleanupRunner> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CleanupRunner(
        IAgentJournal journal,
        ILocalStateStore state,
        IAgentClock clock,
        IAlertReporter alerts,
        TimeProvider time,
        IEnumerable<ICleanupStep> availableSteps,
        IOptions<AgentOptions> options,
        ILogger<CleanupRunner> logger)
    {
        ArgumentNullException.ThrowIfNull(availableSteps);
        ArgumentNullException.ThrowIfNull(options);
        _journal = journal;
        _state = state;
        _clock = clock;
        _alerts = alerts;
        _time = time;
        _logger = logger;
        var cleanup = options.Value.Cleanup;
        _stepTimeout = TimeSpan.FromSeconds(cleanup.StepTimeoutSeconds);
        _partialAcknowledged = cleanup.PartialCleanupAcknowledged;

        // Ordine da configurazione; un nome senza passo registrato e' un errore di configurazione (gia' fermato dal validatore).
        var byName = availableSteps.ToDictionary(s => s.Name, StringComparer.Ordinal);
        _steps = [.. cleanup.Steps.Select(name => byName.TryGetValue(name, out var step)
            ? step
            : throw new InvalidOperationException($"Passo di pulizia non disponibile: {name}."))];

        if (_partialAcknowledged)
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
            AgentLog.CleanupStarted(_logger, _steps.Count, _partialAcknowledged);

            foreach (var step in _steps)
            {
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

            if (!_partialAcknowledged)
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
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private async Task<CleanupStepResult> RunStepAsync(ICleanupStep step, CancellationToken cancellationToken)
    {
        using var stepCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var running = step.RunAsync(stepCts.Token);
        var timeout = Task.Delay(_stepTimeout, _time, stepCts.Token);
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
        AgentLog.CleanupFailed(_logger, code);
        _alerts.Report(AgentAlertType.CleanupFailed, code, CleanupMessages.For(code));
    }
}

/// <summary>Testi degli avvisi di pulizia per il pannello (mai dati del cliente).</summary>
internal static class CleanupMessages
{
    public static string For(string code) => code switch
    {
        CommandErrorCodes.CleanupIncomplete =>
            "Pulizia incompleta: mancano i passi di pulizia del profilo e dei launcher. Postazione bloccata (consenso PartialCleanupAcknowledged assente).",
        CommandErrorCodes.StepTimeout => "Un passo della pulizia non e' terminato in tempo. Postazione bloccata.",
        CommandErrorCodes.AppsStillRunning => "Alcune applicazioni del cliente non si sono chiuse. Postazione bloccata.",
        _ => "Pulizia della postazione non riuscita. Postazione bloccata.",
    };
}
