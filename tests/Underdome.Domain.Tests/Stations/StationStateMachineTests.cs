using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;

namespace Underdome.Domain.Tests.Stations;

// Req: CV-01, CV-02, CV-03, SC-10, SC-13, TR-05, TR-06 - macchina a stati della postazione
// (docs/plans/006-domain-station-state-machine.md, par. 5.2 e 7).
public sealed class StationStateMachineTests
{
    private const ActorType Agent = ActorType.Agent;
    private const ActorType Client = ActorType.Client;
    private const ActorType Operator = ActorType.Operator;
    private const ActorType System = ActorType.System;

    /// <summary>
    /// Copia indipendente della tabella 5.2 del piano: non legge StationStateMachine.Transitions,
    /// cosi' un errore nel codice non si ripete nel test.
    /// </summary>
    private static readonly (StationState From, StationTrigger Trigger, StationState To, ActorType[] Sources)[] ExpectedTable =
    [
        (StationState.Off, StationTrigger.AgentStarted, StationState.Booting, [Agent]),
        (StationState.Booting, StationTrigger.BootCompletedNoSession, StationState.Cleaning, [Agent]),
        (StationState.Booting, StationTrigger.BootCompletedSessionOpen, StationState.SessionOpen, [Agent]),
        (StationState.Booting, StationTrigger.BootCompletedInGame, StationState.InGame, [Agent]),
        (StationState.Booting, StationTrigger.BootCompletedMaintenance, StationState.Maintenance, [Agent]),
        (StationState.Ready, StationTrigger.AccessRequested, StationState.AccessRequested, [Client]),
        (StationState.AccessRequested, StationTrigger.AccessRejected, StationState.Ready, [Operator]),
        (StationState.AccessRequested, StationTrigger.AccessExpired, StationState.Ready, [System]),
        (StationState.AccessRequested, StationTrigger.AccessCancelled, StationState.Ready, [Client]),
        (StationState.AccessRequested, StationTrigger.AccessAccepted, StationState.SessionOpen, [Operator]),
        (StationState.Ready, StationTrigger.SessionOpened, StationState.SessionOpen, [Operator]),
        (StationState.SessionOpen, StationTrigger.FirstGameStarted, StationState.InGame, [Agent]),
        (StationState.SessionOpen, StationTrigger.Paused, StationState.SessionOpen, [Operator]),
        (StationState.SessionOpen, StationTrigger.Resumed, StationState.SessionOpen, [Operator]),
        (StationState.InGame, StationTrigger.Paused, StationState.InGame, [Operator]),
        (StationState.InGame, StationTrigger.Resumed, StationState.InGame, [Operator]),
        (StationState.SessionOpen, StationTrigger.SessionEnded, StationState.Closing, [Client, Operator]),
        (StationState.InGame, StationTrigger.SessionEnded, StationState.Closing, [Client, Operator]),
        (StationState.Closing, StationTrigger.BillSettled, StationState.Cleaning, [Operator, System]),
        (StationState.Cleaning, StationTrigger.CleanupSucceeded, StationState.Ready, [Agent]),
        (StationState.Cleaning, StationTrigger.CleanupFailed, StationState.Blocked, [Agent]),
        (StationState.Blocked, StationTrigger.RetryCleanup, StationState.Cleaning, [Operator]),
        (StationState.Blocked, StationTrigger.EnterMaintenance, StationState.Maintenance, [Operator]),
        (StationState.Ready, StationTrigger.EnterMaintenance, StationState.Maintenance, [Operator, System]),
        (StationState.Maintenance, StationTrigger.MaintenanceCompleted, StationState.Cleaning, [Agent]),
        (StationState.Ready, StationTrigger.Shutdown, StationState.Off, [Operator, System]),
        (StationState.Maintenance, StationTrigger.Shutdown, StationState.Off, [Operator, System]),
        (StationState.Blocked, StationTrigger.Shutdown, StationState.Off, [Operator, System]),
        // Q06 / D-26: riavvio imprevisto da ogni stato tranne Spenta.
        (StationState.Booting, StationTrigger.AgentRestarted, StationState.Booting, [Agent]),
        (StationState.Maintenance, StationTrigger.AgentRestarted, StationState.Booting, [Agent]),
        (StationState.Ready, StationTrigger.AgentRestarted, StationState.Booting, [Agent]),
        (StationState.AccessRequested, StationTrigger.AgentRestarted, StationState.Booting, [Agent]),
        (StationState.SessionOpen, StationTrigger.AgentRestarted, StationState.Booting, [Agent]),
        (StationState.InGame, StationTrigger.AgentRestarted, StationState.Booting, [Agent]),
        (StationState.Closing, StationTrigger.AgentRestarted, StationState.Booting, [Agent]),
        (StationState.Cleaning, StationTrigger.AgentRestarted, StationState.Booting, [Agent]),
        (StationState.Blocked, StationTrigger.AgentRestarted, StationState.Booting, [Agent]),
    ];

    public static TheoryData<StationState, StationTrigger, StationState> AllowedTransitions()
    {
        var data = new TheoryData<StationState, StationTrigger, StationState>();
        foreach (var row in ExpectedTable)
        {
            data.Add(row.From, row.Trigger, row.To);
        }

        return data;
    }

    public static TheoryData<StationState, StationTrigger, ActorType> AllowedTransitionsWithSource()
    {
        var data = new TheoryData<StationState, StationTrigger, ActorType>();
        foreach (var row in ExpectedTable)
        {
            foreach (var source in row.Sources)
            {
                data.Add(row.From, row.Trigger, source);
            }
        }

        return data;
    }

    public static TheoryData<StationState, StationTrigger, ActorType> AllowedTransitionsWithForbiddenSource()
    {
        var data = new TheoryData<StationState, StationTrigger, ActorType>();
        foreach (var row in ExpectedTable)
        {
            foreach (var source in Enum.GetValues<ActorType>().Except(row.Sources))
            {
                data.Add(row.From, row.Trigger, source);
            }
        }

        return data;
    }

    public static TheoryData<StationState, StationTrigger> ForbiddenPairs()
    {
        var allowed = ExpectedTable.Select(r => (r.From, r.Trigger)).ToHashSet();
        var data = new TheoryData<StationState, StationTrigger>();
        foreach (var state in Enum.GetValues<StationState>())
        {
            foreach (var trigger in Enum.GetValues<StationTrigger>())
            {
                if (!allowed.Contains((state, trigger)))
                {
                    data.Add(state, trigger);
                }
            }
        }

        return data;
    }

    // Criterio 1
    [Theory]
    [MemberData(nameof(AllowedTransitions))]
    [Trait("Req", "CV-01")]
    public void Apply_AllowedTransition_ReturnsExpectedTarget(StationState from, StationTrigger trigger, StationState to)
    {
        var result = StationStateMachine.Apply(from, trigger);

        Assert.True(result.IsSuccess);
        Assert.Equal(to, result.State);
        Assert.Null(result.Error);
    }

    // Criterio 1, con la fonte
    [Theory]
    [MemberData(nameof(AllowedTransitionsWithSource))]
    [Trait("Req", "CV-01")]
    [Trait("Req", "SC-13")]
    public void Apply_AllowedTransitionFromAllowedSource_ReturnsExpectedTarget(StationState from, StationTrigger trigger, ActorType source)
    {
        var expected = ExpectedTable.Single(r => r.From == from && r.Trigger == trigger).To;

        var result = StationStateMachine.Apply(from, trigger, source);

        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.State);
        Assert.Null(result.Error);
    }

    [Fact]
    [Trait("Req", "CV-01")]
    public void ExpectedTable_Has37Rows_And193ForbiddenPairs()
    {
        Assert.Equal(37, ExpectedTable.Length);
        Assert.Equal(193, ForbiddenPairs().Count);
    }

    // Criterio 2
    [Theory]
    [MemberData(nameof(ForbiddenPairs))]
    [Trait("Req", "CV-01")]
    public void Apply_ForbiddenPair_IsRejectedWithNotAllowed(StationState from, StationTrigger trigger)
    {
        var result = StationStateMachine.Apply(from, trigger);

        Assert.False(result.IsSuccess);
        Assert.Equal(TransitionError.NotAllowed, result.Error);
        Assert.Equal(from, result.State);
    }

    // Criterio 2: una coppia non ammessa resta NotAllowed anche con la fonte, qualunque sia.
    [Theory]
    [MemberData(nameof(ForbiddenPairs))]
    [Trait("Req", "CV-01")]
    public void Apply_ForbiddenPairWithAnySource_IsRejectedWithNotAllowed(StationState from, StationTrigger trigger)
    {
        foreach (var source in Enum.GetValues<ActorType>())
        {
            var result = StationStateMachine.Apply(from, trigger, source);

            Assert.False(result.IsSuccess);
            Assert.Equal(TransitionError.NotAllowed, result.Error);
            Assert.Equal(from, result.State);
        }
    }

    // Criterio 2 bis
    [Fact]
    [Trait("Req", "CV-01")]
    public void Transitions_ContainsExactlyTheExpectedRows()
    {
        var expected = ExpectedTable
            .Select(r => new StationTransition(r.From, r.Trigger, r.To))
            .ToHashSet();

        var actual = StationStateMachine.Transitions;

        Assert.Equal(expected.Count, actual.Count);
        Assert.True(expected.SetEquals(actual));
    }

    [Theory]
    [InlineData(StationTrigger.AccessAccepted, new[] { Operator })]
    [InlineData(StationTrigger.AccessExpired, new[] { System })]
    [InlineData(StationTrigger.SessionEnded, new[] { Client, Operator })]
    [InlineData(StationTrigger.EnterMaintenance, new[] { Operator, System })]
    [InlineData(StationTrigger.AgentRestarted, new[] { Agent })]
    [Trait("Req", "SC-13")]
    public void AllowedSources_ReturnsSourcesOfTrigger(StationTrigger trigger, ActorType[] expected)
    {
        var sources = StationStateMachine.AllowedSources(trigger);

        Assert.True(sources.SetEquals(expected));
    }

    // Criterio 3
    [Theory]
    [InlineData(StationState.AccessRequested, StationTrigger.AccessAccepted, Agent)]
    [InlineData(StationState.Cleaning, StationTrigger.CleanupSucceeded, Operator)]
    [InlineData(StationState.Ready, StationTrigger.SessionOpened, Client)]
    [InlineData(StationState.AccessRequested, StationTrigger.AccessExpired, Operator)]
    [Trait("Req", "SC-13")]
    [Trait("Req", "CV-01")]
    public void Apply_PlanExamplesFromForbiddenSource_AreRejectedWithSourceNotAllowed(StationState from, StationTrigger trigger, ActorType source)
    {
        var result = StationStateMachine.Apply(from, trigger, source);

        Assert.False(result.IsSuccess);
        Assert.Equal(TransitionError.SourceNotAllowed, result.Error);
        Assert.Equal(from, result.State);
    }

    // Criterio 3, esteso a ogni fonte non ammessa di ogni transizione ammessa.
    [Theory]
    [MemberData(nameof(AllowedTransitionsWithForbiddenSource))]
    [Trait("Req", "SC-13")]
    [Trait("Req", "CV-01")]
    public void Apply_AllowedTransitionFromForbiddenSource_IsRejectedWithSourceNotAllowed(StationState from, StationTrigger trigger, ActorType source)
    {
        var result = StationStateMachine.Apply(from, trigger, source);

        Assert.False(result.IsSuccess);
        Assert.Equal(TransitionError.SourceNotAllowed, result.Error);
        Assert.Equal(from, result.State);
    }

    // Criterio 3 / D-22: da Bloccata si entra in manutenzione solo dal pannello.
    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-13")]
    public void Apply_EnterMaintenanceFromBlockedBySystem_IsRejectedWithSourceNotAllowed()
    {
        var result = StationStateMachine.Apply(StationState.Blocked, StationTrigger.EnterMaintenance, System);

        Assert.False(result.IsSuccess);
        Assert.Equal(TransitionError.SourceNotAllowed, result.Error);
        Assert.Equal(StationState.Blocked, result.State);
    }

    // Criterio 4
    [Fact]
    [Trait("Req", "CV-02")]
    public void Apply_BootCompletedNoSession_GoesToCleaning()
    {
        var result = StationStateMachine.Apply(StationState.Booting, StationTrigger.BootCompletedNoSession, Agent);

        Assert.True(result.IsSuccess);
        Assert.Equal(StationState.Cleaning, result.State);
    }

    [Fact]
    [Trait("Req", "CV-02")]
    public void Transitions_IntoReady_OnlyFromCleaningOrAccessRequested()
    {
        var sources = StationStateMachine.Transitions
            .Where(t => t.To == StationState.Ready)
            .Select(t => t.From)
            .ToHashSet();

        Assert.True(sources.SetEquals([StationState.Cleaning, StationState.AccessRequested]));
        Assert.DoesNotContain(
            StationStateMachine.Transitions,
            t => t.From == StationState.Booting && t.To == StationState.Ready);
    }

    // Criterio 5
    [Fact]
    [Trait("Req", "SC-10")]
    public void Apply_CleanupFailed_GoesToBlocked()
    {
        var result = StationStateMachine.Apply(StationState.Cleaning, StationTrigger.CleanupFailed, Agent);

        Assert.True(result.IsSuccess);
        Assert.Equal(StationState.Blocked, result.State);
    }

    [Fact]
    [Trait("Req", "SC-10")]
    [Trait("Req", "D-22")]
    public void Transitions_FromBlocked_AreExactlyRetryMaintenanceShutdownRestart()
    {
        var triggers = StationStateMachine.Transitions
            .Where(t => t.From == StationState.Blocked)
            .Select(t => t.Trigger)
            .ToList();

        Assert.Equal(4, triggers.Count);
        Assert.True(triggers.ToHashSet().SetEquals(
        [
            StationTrigger.RetryCleanup,
            StationTrigger.EnterMaintenance,
            StationTrigger.Shutdown,
            StationTrigger.AgentRestarted,
        ]));
    }

    // Criterio 6
    [Fact]
    [Trait("Req", "CV-03")]
    public void Apply_AccessExpiredFromSystem_ReturnsToReady()
    {
        var result = StationStateMachine.Apply(StationState.AccessRequested, StationTrigger.AccessExpired, System);

        Assert.True(result.IsSuccess);
        Assert.Equal(StationState.Ready, result.State);
    }

    // Criterio 7 bis
    [Fact]
    [Trait("Req", "TR-06")]
    public void AgentRestarted_InGameWithTimeStarted_ResumesInGame()
    {
        var restarted = StationStateMachine.Apply(StationState.InGame, StationTrigger.AgentRestarted, Agent);
        Assert.True(restarted.IsSuccess);
        Assert.Equal(StationState.Booting, restarted.State);

        var trigger = BootDecision.Decide(maintenanceRequested: false, hasOpenSession: true, timeStarted: true);
        var resumed = StationStateMachine.Apply(restarted.State, trigger, Agent);

        Assert.True(resumed.IsSuccess);
        Assert.Equal(StationState.InGame, resumed.State);
    }

    // Criterio 7 ter
    [Fact]
    [Trait("Req", "CV-02")]
    public void AgentRestarted_DuringCleaning_RepeatsCleaning()
    {
        var restarted = StationStateMachine.Apply(StationState.Cleaning, StationTrigger.AgentRestarted, Agent);
        Assert.True(restarted.IsSuccess);
        Assert.Equal(StationState.Booting, restarted.State);

        var trigger = BootDecision.Decide(maintenanceRequested: false, hasOpenSession: false, timeStarted: false);
        var resumed = StationStateMachine.Apply(restarted.State, trigger, Agent);

        Assert.True(resumed.IsSuccess);
        Assert.Equal(StationState.Cleaning, resumed.State);
    }

    // Criterio 8
    [Theory]
    [InlineData(Operator)]
    [InlineData(System)]
    [Trait("Req", "D-19")]
    public void Apply_BillSettledFromClosing_GoesToCleaning(ActorType source)
    {
        var result = StationStateMachine.Apply(StationState.Closing, StationTrigger.BillSettled, source);

        Assert.True(result.IsSuccess);
        Assert.Equal(StationState.Cleaning, result.State);
    }

    // TR-05: la pausa non cambia lo stato.
    [Theory]
    [InlineData(StationState.SessionOpen, StationTrigger.Paused)]
    [InlineData(StationState.SessionOpen, StationTrigger.Resumed)]
    [InlineData(StationState.InGame, StationTrigger.Paused)]
    [InlineData(StationState.InGame, StationTrigger.Resumed)]
    [Trait("Req", "TR-05")]
    public void Apply_PauseOrResume_KeepsState(StationState from, StationTrigger trigger)
    {
        var result = StationStateMachine.Apply(from, trigger, Operator);

        Assert.True(result.IsSuccess);
        Assert.Equal(from, result.State);
    }
}
