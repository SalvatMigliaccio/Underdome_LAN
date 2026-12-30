using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Commands;

// Req: AG-03, CV-01, D-28, D-22, TR-05, D-19, D-27 - piano 038, criteri 1, 2, 3, 9.
public sealed class CommandProcessorTests
{
    private static readonly DateTimeOffset T0 = AgentUnit.T0;

    private static async Task<(AgentUnit.Kit Kit, CommandKit Commands)> StartAsync(LocalStationState? state = null, bool acknowledged = false)
    {
        var kit = new AgentUnit.Kit(T0, o => o.Cleanup.PartialCleanupAcknowledged = acknowledged);
        await kit.Journal.InitializeAsync(TestContext.Current.CancellationToken);
        await kit.Journal.SaveStateAsync(state ?? LocalStationState.Initial(T0) with { State = StationState.Ready }, TestContext.Current.CancellationToken);
        return (kit, new CommandKit(kit));
    }

    [Fact]
    [Trait("Req", "AG-03")]
    public async Task ShowMessage_SameCommandIdTwice_DeliveredOnceSameResult()
    {
        var (kit, commands) = await StartAsync();
        await using var _ = kit;
        await using var __ = commands;
        var command = CommandKit.Command(CommandType.ShowMessage, new ShowMessagePayload("Chiusura alle 23"));

        var first = await commands.RunAsync(command);
        var second = await commands.RunAsync(command);

        Assert.Single(commands.Notifier.Messages);
        Assert.Equal(CommandOutcome.Succeeded, first.Outcome);
        Assert.Equal(first, second);
    }

    [Fact]
    [Trait("Req", "AG-03")]
    public async Task Lock_ExpiredCommand_Expired()
    {
        var (kit, commands) = await StartAsync();
        await using var _ = kit;
        await using var __ = commands;

        var result = await commands.RunAsync(CommandKit.Command(CommandType.Lock, expiresAt: T0.AddSeconds(-1)));

        Assert.Equal(CommandOutcome.Expired, result.Outcome);
    }

    [Fact]
    [Trait("Req", "AG-03")]
    public async Task GrantAccess_WithSessionPayload_RejectedMalformed()
    {
        var (kit, commands) = await StartAsync();
        await using var _ = kit;
        await using var __ = commands;

        var result = await commands.RunAsync(CommandKit.Command(CommandType.GrantAccess, new SessionPayload(Guid.NewGuid())));

        Assert.Equal(CommandOutcome.Rejected, result.Outcome);
        Assert.Equal("malformed", result.ErrorCode);
        Assert.Equal(StationState.Ready, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
    }

    [Theory]
    [Trait("Req", "AG-03")]
    [InlineData(CommandType.Shutdown)]
    [InlineData(CommandType.Restart)]
    public async Task CommandWithoutRegisteredHandler_RejectedNotSupported(CommandType type)
    {
        // Il kit registra solo i gestori del piano 038: senza gestore il processore risponde not-supported
        // (spegni e riavvia hanno il loro gestore dal piano 045, vedi PowerCommandHandlerTests).
        var (kit, commands) = await StartAsync();
        await using var _ = kit;
        await using var __ = commands;

        var result = await commands.RunAsync(CommandKit.Command(type));

        Assert.Equal(CommandOutcome.Rejected, result.Outcome);
        Assert.Equal("not-supported", result.ErrorCode);
    }

    [Fact]
    [Trait("Req", "AG-03")]
    public async Task ShowMessage_ControlCharacters_RejectedMalformed()
    {
        var (kit, commands) = await StartAsync();
        await using var _ = kit;
        await using var __ = commands;

        var result = await commands.RunAsync(CommandKit.Command(CommandType.ShowMessage, new ShowMessagePayload("riga1\nriga2")));

        Assert.Equal(CommandOutcome.Rejected, result.Outcome);
        Assert.Equal("malformed", result.ErrorCode);
        Assert.Empty(commands.Notifier.Messages);
    }

    [Fact]
    [Trait("Req", "AG-03")]
    public async Task ShowMessage_ShellNotConnected_PendingForTtl()
    {
        var (kit, commands) = await StartAsync();
        await using var _ = kit;
        await using var __ = commands;
        commands.Notifier.IsShellConnected = false;

        var result = await commands.RunAsync(CommandKit.Command(CommandType.ShowMessage, new ShowMessagePayload("Ciao")));

        Assert.Equal(CommandOutcome.Succeeded, result.Outcome);
        Assert.Equal("Ciao", commands.Pending.Peek()!.Text);
        kit.Time.Advance(TimeSpan.FromMinutes(5));
        Assert.Null(commands.Pending.Peek());
    }

    [Fact]
    [Trait("Req", "CV-01")]
    [Trait("Req", "AG-03")]
    public async Task GrantAccess_LocalReadyAccessRequestedLost_AlignsToSessionOpenWithWarning()
    {
        var (kit, commands) = await StartAsync();
        await using var _ = kit;
        await using var __ = commands;
        var sessionId = Guid.NewGuid();

        var result = await commands.RunAsync(CommandKit.Command(CommandType.GrantAccess, new GrantAccessPayload(Guid.NewGuid(), sessionId)));

        Assert.Equal(CommandOutcome.Succeeded, result.Outcome);
        var state = await kit.State.GetAsync(TestContext.Current.CancellationToken);
        Assert.Equal(StationState.SessionOpen, state.State);
        Assert.Equal(sessionId, state.OpenSessionId);
        Assert.Null(state.TimeStartedAt);
        Assert.Equal(LocalAccessRequestStatus.Accepted, state.AccessRequestStatus);
        Assert.True(CommandKit.HasWarning(commands.SessionLogger, 1504));

        // Esito salvato con lo stato (stessa transazione).
        Assert.Equal(CommandOutcome.Succeeded, (await kit.Journal.TryGetCommandOutcomeAsync(result.CommandId, TestContext.Current.CancellationToken))!.Outcome);
    }

    [Theory]
    [Trait("Req", "D-28")]
    [Trait("Req", "D-22")]
    [Trait("Req", "AG-03")]
    [InlineData(CommandType.Lock, StationState.InGame)]
    [InlineData(CommandType.RetryCleanup, StationState.SessionOpen)]
    [InlineData(CommandType.ExitMaintenance, StationState.Ready)]
    [InlineData(CommandType.EnterMaintenance, StationState.SessionOpen)]
    [InlineData(CommandType.ShowMessage, StationState.Off)]
    public async Task FamilyB_StateNotAllowed_RejectedNotAllowedInState(CommandType type, StationState state)
    {
        var (kit, commands) = await StartAsync(LocalStationState.Initial(T0) with { State = state });
        await using var _ = kit;
        await using var __ = commands;
        var payload = type == CommandType.ShowMessage ? new ShowMessagePayload("x") : null;

        var result = await commands.RunAsync(CommandKit.Command(type, payload));

        Assert.Equal(CommandOutcome.Rejected, result.Outcome);
        Assert.Equal("not-allowed-in-state", result.ErrorCode);
        Assert.Equal(state, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
    }

    [Fact]
    [Trait("Req", "D-28")]
    public async Task Lock_FromAccessRequested_ReadyAndRequestRejected()
    {
        var (kit, commands) = await StartAsync(LocalStationState.Initial(T0) with { State = StationState.AccessRequested, AccessRequestStatus = LocalAccessRequestStatus.Pending });
        await using var _ = kit;
        await using var __ = commands;

        var result = await commands.RunAsync(CommandKit.Command(CommandType.Lock));

        Assert.Equal(CommandOutcome.Succeeded, result.Outcome);
        var state = await kit.State.GetAsync(TestContext.Current.CancellationToken);
        Assert.Equal(StationState.Ready, state.State);
        Assert.Equal(LocalAccessRequestStatus.Rejected, state.AccessRequestStatus);
        Assert.Contains(Underdome.Contracts.Shell.AccessRequestStatus.Rejected, commands.Notifier.AccessStatuses);
    }

    [Fact]
    [Trait("Req", "D-22")]
    public async Task EnterThenExitMaintenance_MaintenanceCompletedThenCleaning()
    {
        var (kit, commands) = await StartAsync(LocalStationState.Initial(T0) with { State = StationState.Blocked });
        await using var _ = kit;
        await using var __ = commands;

        Assert.Equal(CommandOutcome.Succeeded, (await commands.RunAsync(CommandKit.Command(CommandType.EnterMaintenance))).Outcome);
        Assert.Equal(StationState.Maintenance, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);

        Assert.Equal(CommandOutcome.Succeeded, (await commands.RunAsync(CommandKit.Command(CommandType.ExitMaintenance))).Outcome);

        var events = await kit.EventsAsync();
        Assert.Equal(
            [AgentEventType.MaintenanceCompleted, AgentEventType.CleanupStarted, AgentEventType.CleanupFailed],
            events.Select(e => e.Type));

        // Senza consenso (Q69) la pulizia non porta a Pronta.
        Assert.Equal(StationState.Blocked, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
    }

    [Fact]
    [Trait("Req", "D-22")]
    public async Task RetryCleanup_FromBlockedWithConsent_Ready()
    {
        var (kit, commands) = await StartAsync(LocalStationState.Initial(T0) with { State = StationState.Blocked }, acknowledged: true);
        await using var _ = kit;
        await using var __ = commands;

        var result = await commands.RunAsync(CommandKit.Command(CommandType.RetryCleanup));

        Assert.Equal(CommandOutcome.Succeeded, result.Outcome);
        Assert.Equal(StationState.Ready, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
        Assert.Contains(await kit.EventsAsync(), e => e.Type == AgentEventType.CleanupSucceeded);
    }

    // Piano 078, par. 5.2, criterio 4: RetryCleanup ammette solo nessun payload o il salto esplicito; RetryCleanupPayload(false) e'
    // malformato (una sola forma per "controllo attivo", come la validazione del server del 076).
    [Theory]
    [Trait("Req", "AG-03")]
    [Trait("Req", "D-22")]
    [InlineData(null, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task RetryCleanup_Payload_OnlyNullOrSkipTrueValid(bool? skip, bool valid)
    {
        var (kit, commands) = await StartAsync(LocalStationState.Initial(T0) with { State = StationState.Blocked }, acknowledged: true);
        await using var _ = kit;
        await using var __ = commands;
        CommandPayload? payload = skip is { } value ? new RetryCleanupPayload(value) : null;

        var result = await commands.RunAsync(CommandKit.Command(CommandType.RetryCleanup, payload));

        if (valid)
        {
            Assert.Equal(CommandOutcome.Succeeded, result.Outcome);
            Assert.Equal(StationState.Ready, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
        }
        else
        {
            Assert.Equal(CommandOutcome.Rejected, result.Outcome);
            Assert.Equal("malformed", result.ErrorCode);
            Assert.Equal(StationState.Blocked, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
            Assert.Empty(await kit.EventsAsync());
            Assert.Null(kit.RunState.RedirectionCheckSkipCommandId);
        }
    }

    [Fact]
    [Trait("Req", "TR-05")]
    public async Task PauseAndResume_LocalSessionEventsAndIsPaused()
    {
        var sessionId = Guid.NewGuid();
        var (kit, commands) = await StartAsync(LocalStationState.Initial(T0) with { State = StationState.InGame, OpenSessionId = sessionId, TimeStartedAt = T0 });
        await using var _ = kit;
        await using var __ = commands;
        var ct = TestContext.Current.CancellationToken;

        await commands.RunAsync(CommandKit.Command(CommandType.PauseSession, new SessionPayload(sessionId)));
        Assert.True((await kit.State.GetAsync(ct)).IsPaused);
        kit.Time.Advance(TimeSpan.FromMinutes(5));
        await commands.RunAsync(CommandKit.Command(CommandType.ResumeSession, new SessionPayload(sessionId)));

        var state = await kit.State.GetAsync(ct);
        Assert.False(state.IsPaused);
        Assert.Equal(StationState.InGame, state.State);
        var local = await kit.Journal.GetLocalSessionEventsAsync(sessionId, ct);
        Assert.Equal([(int)LocalSessionEventKind.Paused, (int)LocalSessionEventKind.Resumed], local.Select(e => e.Type));
        Assert.Equal(T0.AddMinutes(5), local[1].OccurredAt);

        // Pausa e ripresa sono decise dal gestore: nessun evento verso il server.
        Assert.Empty(await kit.EventsAsync());
    }

    [Fact]
    [Trait("Req", "D-19")]
    [Trait("Req", "D-27")]
    public async Task EndSessionThenBeginCleanup_ClosingAppsClosedThenCleaning()
    {
        var sessionId = Guid.NewGuid();
        var (kit, commands) = await StartAsync(LocalStationState.Initial(T0) with { State = StationState.SessionOpen, OpenSessionId = sessionId }, acknowledged: true);
        await using var _ = kit;
        await using var __ = commands;
        var ct = TestContext.Current.CancellationToken;

        await commands.RunAsync(CommandKit.Command(CommandType.EndSession, new SessionPayload(sessionId)));
        Assert.Equal(StationState.Closing, (await kit.State.GetAsync(ct)).State);
        Assert.Equal(1, commands.AppCloser.Calls);

        var result = await commands.RunAsync(CommandKit.Command(CommandType.BeginCleanup, new SessionPayload(sessionId)));

        Assert.Equal(CommandOutcome.Succeeded, result.Outcome);
        var state = await kit.State.GetAsync(ct);
        Assert.Equal(StationState.Ready, state.State);
        Assert.Null(state.OpenSessionId);
        Assert.False(state.CleanupPending);
    }
}
