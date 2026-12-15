using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Commands;

// Req: D-08, CV-03, TR-04, AG-02, PN-05 - piano 038, criteri 4, 5, 6.
public sealed class ClientActionsTests
{
    private static readonly DateTimeOffset T0 = AgentUnit.T0;

    private static async Task<(AgentUnit.Kit Kit, CommandKit Commands)> StartAsync(LocalStationState state, bool online = true)
    {
        var kit = new AgentUnit.Kit(T0);
        await kit.Journal.InitializeAsync(TestContext.Current.CancellationToken);
        await kit.Journal.SaveStateAsync(state, TestContext.Current.CancellationToken);
        kit.Link.IsOnline = online;
        return (kit, new CommandKit(kit));
    }

    private static LocalStationState Ready => LocalStationState.Initial(T0) with { State = StationState.Ready };

    [Fact]
    [Trait("Req", "D-08")]
    [Trait("Req", "CV-03")]
    public async Task RequestAccess_ThenRejectedExpiredCancelled_StatusesAndEvents()
    {
        var (kit, commands) = await StartAsync(Ready);
        await using var _ = kit;
        await using var __ = commands;
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(ShellRequestOutcome.Accepted, (await commands.Actions.RequestAccessAsync(ct)).Outcome);
        Assert.Equal(StationState.AccessRequested, (await kit.State.GetAsync(ct)).State);
        Assert.Equal(LocalAccessRequestStatus.Pending, (await kit.State.GetAsync(ct)).AccessRequestStatus);
        await commands.RunAsync(CommandKit.Command(CommandType.DenyAccess, new DenyAccessPayload(Guid.NewGuid(), AccessDenialReason.Rejected)));
        Assert.Equal(LocalAccessRequestStatus.Rejected, (await kit.State.GetAsync(ct)).AccessRequestStatus);

        await commands.Actions.RequestAccessAsync(ct);
        await commands.RunAsync(CommandKit.Command(CommandType.DenyAccess, new DenyAccessPayload(Guid.NewGuid(), AccessDenialReason.Expired)));
        Assert.Equal(LocalAccessRequestStatus.Expired, (await kit.State.GetAsync(ct)).AccessRequestStatus);

        await commands.Actions.RequestAccessAsync(ct);
        Assert.Equal(ShellRequestOutcome.Accepted, (await commands.Actions.CancelAccessRequestAsync(ct)).Outcome);
        var final = await kit.State.GetAsync(ct);
        Assert.Equal(StationState.Ready, final.State);
        Assert.Equal(LocalAccessRequestStatus.Cancelled, final.AccessRequestStatus);

        Assert.Equal(
            [AgentEventType.AccessRequested, AgentEventType.AccessRequested, AgentEventType.AccessRequested, AgentEventType.AccessCancelled],
            (await kit.EventsAsync()).Select(e => e.Type));
        Assert.Equal(
            [AccessRequestStatus.Pending, AccessRequestStatus.Rejected, AccessRequestStatus.Pending, AccessRequestStatus.Expired, AccessRequestStatus.Pending, AccessRequestStatus.Cancelled],
            commands.Notifier.AccessStatuses);
    }

    [Fact]
    [Trait("Req", "D-08")]
    public async Task RequestAccess_ServerOffline_RejectedNoEvent()
    {
        var (kit, commands) = await StartAsync(Ready, online: false);
        await using var _ = kit;
        await using var __ = commands;
        var ct = TestContext.Current.CancellationToken;

        var result = await commands.Actions.RequestAccessAsync(ct);

        Assert.Equal(ShellRequestOutcome.Rejected, result.Outcome);
        Assert.Equal("server-offline", result.ErrorCode);
        Assert.Empty(await kit.EventsAsync());
        Assert.Equal(StationState.Ready, (await kit.State.GetAsync(ct)).State);
    }

    [Fact]
    [Trait("Req", "CV-03")]
    public async Task CancelAccessRequest_NotRequested_RejectedNotAllowed()
    {
        var (kit, commands) = await StartAsync(Ready);
        await using var _ = kit;
        await using var __ = commands;

        var result = await commands.Actions.CancelAccessRequestAsync(TestContext.Current.CancellationToken);

        Assert.Equal("not-allowed-in-state", result.ErrorCode);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "AG-02")]
    public async Task EndSession_Offline_CloseRequestedQueuedAndClosing()
    {
        var sessionId = Guid.NewGuid();
        var (kit, commands) = await StartAsync(LocalStationState.Initial(T0) with { State = StationState.InGame, OpenSessionId = sessionId, TimeStartedAt = T0 }, online: false);
        await using var _ = kit;
        await using var __ = commands;
        var ct = TestContext.Current.CancellationToken;

        var result = await commands.Actions.EndSessionAsync(ct);
        await commands.Background.WhenIdleAsync();

        Assert.Equal(ShellRequestOutcome.Accepted, result.Outcome);
        Assert.Equal(StationState.Closing, (await kit.State.GetAsync(ct)).State);
        var queued = Assert.Single(await kit.EventsAsync());
        Assert.Equal(AgentEventType.CloseRequested, queued.Type);
        Assert.Equal(sessionId, Assert.IsType<SessionRefPayload>(queued.Payload).SessionId);
        Assert.Equal(1, commands.AppCloser.Calls);
    }

    [Fact]
    [Trait("Req", "PN-05")]
    public async Task CallStaff_TwiceInTenSeconds_OneAlertSecondRateLimited()
    {
        var (kit, commands) = await StartAsync(Ready);
        await using var _ = kit;
        await using var __ = commands;
        var ct = TestContext.Current.CancellationToken;

        var first = await commands.Actions.CallStaffAsync(ct);
        kit.Time.Advance(TimeSpan.FromSeconds(10));
        var second = await commands.Actions.CallStaffAsync(ct);

        Assert.Equal(ShellRequestOutcome.Accepted, first.Outcome);
        Assert.Equal("rate-limited", second.ErrorCode);
        Assert.Equal(1, kit.Alerts.Count);
        Assert.Equal(AgentAlertType.StaffCall, kit.Alerts.Peek()!.Type);

        kit.Time.Advance(TimeSpan.FromSeconds(21));
        Assert.Equal(ShellRequestOutcome.Accepted, (await commands.Actions.CallStaffAsync(ct)).Outcome);
        Assert.Equal(2, kit.Alerts.Count);
    }
}
