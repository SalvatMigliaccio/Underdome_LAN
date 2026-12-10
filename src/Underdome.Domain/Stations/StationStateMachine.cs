using System.Collections.Frozen;
using System.Collections.ObjectModel;
using Underdome.Contracts.Stations;

namespace Underdome.Domain.Stations;

/// <summary>
/// Macchina a stati della postazione come funzione pura (docs/04-progettazione-tecnica.md par. 3,
/// piano 006 par. 5.2). L'elenco delle transizioni e' chiuso: ogni altra coppia (stato, trigger)
/// e' rifiutata. Usata dal server (autorita') e dall'agente (funzionamento offline).
/// </summary>
public static class StationStateMachine
{
    private const ActorType Agent = ActorType.Agent;
    private const ActorType Client = ActorType.Client;
    private const ActorType Operator = ActorType.Operator;
    private const ActorType System = ActorType.System;

    private sealed record Rule(StationTransition Transition, FrozenSet<ActorType> Sources);

    // Tabelle immutabili costruite una volta: nessuno stato statico mutabile.
    private static readonly Rule[] Rules = BuildRules();

    private static readonly FrozenDictionary<(StationState From, StationTrigger Trigger), Rule> RulesByKey =
        Rules.ToFrozenDictionary(r => (r.Transition.From, r.Transition.Trigger));

    private static readonly FrozenDictionary<StationTrigger, FrozenSet<ActorType>> SourcesByTrigger =
        Enum.GetValues<StationTrigger>().ToFrozenDictionary(
            trigger => trigger,
            trigger => Rules
                .Where(r => r.Transition.Trigger == trigger)
                .SelectMany(r => r.Sources)
                .ToFrozenSet());

    /// <summary>Elenco chiuso delle transizioni ammesse.</summary>
    public static IReadOnlyCollection<StationTransition> Transitions { get; } =
        new ReadOnlyCollection<StationTransition>(Rules.Select(r => r.Transition).ToArray());

    /// <summary>Applica il trigger allo stato senza verificare la fonte.</summary>
    public static TransitionResult Apply(StationState current, StationTrigger trigger) =>
        RulesByKey.TryGetValue((current, trigger), out var rule)
            ? TransitionResult.Success(rule.Transition.To)
            : TransitionResult.Rejected(current, TransitionError.NotAllowed);

    /// <summary>
    /// Applica il trigger verificando anche la fonte. Una coppia non ammessa da' sempre
    /// <see cref="TransitionError.NotAllowed"/>; una coppia ammessa con una fonte non ammessa
    /// per quella transizione da' <see cref="TransitionError.SourceNotAllowed"/>.
    /// </summary>
    public static TransitionResult Apply(StationState current, StationTrigger trigger, ActorType source)
    {
        if (!RulesByKey.TryGetValue((current, trigger), out var rule))
        {
            return TransitionResult.Rejected(current, TransitionError.NotAllowed);
        }

        // Req: SC-13 - la fonte si verifica per singola transizione (EnterMaintenance da Bloccata
        // e' ammesso solo dal gestore, D-22; da Pronta anche dal sistema).
        return rule.Sources.Contains(source)
            ? TransitionResult.Success(rule.Transition.To)
            : TransitionResult.Rejected(current, TransitionError.SourceNotAllowed);
    }

    /// <summary>
    /// Fonti che possono far scattare il trigger in almeno una transizione (unione sulle transizioni
    /// del trigger). Per la verifica di una transizione precisa usare
    /// <see cref="Apply(StationState, StationTrigger, ActorType)"/>.
    /// </summary>
    public static IReadOnlySet<ActorType> AllowedSources(StationTrigger trigger) =>
        SourcesByTrigger.TryGetValue(trigger, out var sources) ? sources : FrozenSet<ActorType>.Empty;

    private static Rule[] BuildRules()
    {
        var rules = new List<Rule>
        {
            R(StationState.Off, StationTrigger.AgentStarted, StationState.Booting, Agent),

            // Req: CV-02 - senza sessione si passa sempre dalla pulizia, mai direttamente in Pronta.
            R(StationState.Booting, StationTrigger.BootCompletedNoSession, StationState.Cleaning, Agent),
            R(StationState.Booting, StationTrigger.BootCompletedSessionOpen, StationState.SessionOpen, Agent),
            R(StationState.Booting, StationTrigger.BootCompletedInGame, StationState.InGame, Agent),
            R(StationState.Booting, StationTrigger.BootCompletedMaintenance, StationState.Maintenance, Agent),

            R(StationState.Ready, StationTrigger.AccessRequested, StationState.AccessRequested, Client),
            R(StationState.AccessRequested, StationTrigger.AccessRejected, StationState.Ready, Operator),
            R(StationState.AccessRequested, StationTrigger.AccessExpired, StationState.Ready, System),
            R(StationState.AccessRequested, StationTrigger.AccessCancelled, StationState.Ready, Client),
            R(StationState.AccessRequested, StationTrigger.AccessAccepted, StationState.SessionOpen, Operator),
            R(StationState.Ready, StationTrigger.SessionOpened, StationState.SessionOpen, Operator),

            R(StationState.SessionOpen, StationTrigger.FirstGameStarted, StationState.InGame, Agent),

            // Req: TR-05 - la pausa e' un attributo della sessione, lo stato non cambia.
            R(StationState.SessionOpen, StationTrigger.Paused, StationState.SessionOpen, Operator),
            R(StationState.SessionOpen, StationTrigger.Resumed, StationState.SessionOpen, Operator),
            R(StationState.InGame, StationTrigger.Paused, StationState.InGame, Operator),
            R(StationState.InGame, StationTrigger.Resumed, StationState.InGame, Operator),

            R(StationState.SessionOpen, StationTrigger.SessionEnded, StationState.Closing, Client, Operator),
            R(StationState.InGame, StationTrigger.SessionEnded, StationState.Closing, Client, Operator),

            // D-19: pagato o da pagare, il trigger e' lo stesso.
            R(StationState.Closing, StationTrigger.BillSettled, StationState.Cleaning, Operator, System),

            // Req: SC-10 - pulizia fallita: Bloccata, mai Pronta.
            R(StationState.Cleaning, StationTrigger.CleanupSucceeded, StationState.Ready, Agent),
            R(StationState.Cleaning, StationTrigger.CleanupFailed, StationState.Blocked, Agent),

            // D-22: da Bloccata si esce solo dal pannello.
            R(StationState.Blocked, StationTrigger.RetryCleanup, StationState.Cleaning, Operator),
            R(StationState.Blocked, StationTrigger.EnterMaintenance, StationState.Maintenance, Operator),
            R(StationState.Ready, StationTrigger.EnterMaintenance, StationState.Maintenance, Operator, System),
            R(StationState.Maintenance, StationTrigger.MaintenanceCompleted, StationState.Cleaning, Agent),

            R(StationState.Ready, StationTrigger.Shutdown, StationState.Off, Operator, System),
            R(StationState.Maintenance, StationTrigger.Shutdown, StationState.Off, Operator, System),
            R(StationState.Blocked, StationTrigger.Shutdown, StationState.Off, Operator, System),
        };

        // Req: TR-06, CV-02 - D-26: riavvio imprevisto da ogni stato tranne Spenta.
        foreach (var state in Enum.GetValues<StationState>())
        {
            if (state != StationState.Off)
            {
                rules.Add(R(state, StationTrigger.AgentRestarted, StationState.Booting, Agent));
            }
        }

        return [.. rules];
    }

    private static Rule R(StationState from, StationTrigger trigger, StationState to, params ActorType[] sources) =>
        new(new StationTransition(from, trigger, to), sources.ToFrozenSet());
}
