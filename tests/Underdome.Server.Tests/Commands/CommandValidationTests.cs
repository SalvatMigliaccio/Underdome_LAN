using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Commands;
using Underdome.Server.Persistence;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Commands;

// Req: AG-03, NF-09, D-28 - validazione payload/stati/comandi di sessione, scadenze da configurazione e
// validazione all'avvio della sezione Commands (piano 011, criteri 6 e 8).
public sealed class CommandValidationTests
{
    public static TheoryData<StationState, CommandType, CommandPayload?, IssueOutcome> InvalidIssueCases => new()
    {
        // ShowMessage: payload mancante, tipo errato, vuoto, 501 caratteri, caratteri di controllo.
        { StationState.Ready, CommandType.ShowMessage, null, IssueOutcome.Invalid },
        { StationState.Ready, CommandType.ShowMessage, new CloseAppPayload(Guid.NewGuid()), IssueOutcome.Invalid },
        { StationState.Ready, CommandType.ShowMessage, new ShowMessagePayload(string.Empty), IssueOutcome.Invalid },
        { StationState.Ready, CommandType.ShowMessage, new ShowMessagePayload("   "), IssueOutcome.Invalid },
        { StationState.Ready, CommandType.ShowMessage, new ShowMessagePayload(new string('a', 501)), IssueOutcome.Invalid },
        { StationState.Ready, CommandType.ShowMessage, new ShowMessagePayload("Ciao\u0007"), IssueOutcome.Invalid },
        { StationState.Ready, CommandType.ShowMessage, new ShowMessagePayload("Riga1\nRiga2"), IssueOutcome.Invalid },
        { StationState.Off, CommandType.ShowMessage, new ShowMessagePayload("Ciao"), IssueOutcome.TransitionNotAllowed },

        // CloseApp: payload mancante o vuoto; stati non ammessi.
        { StationState.InGame, CommandType.CloseApp, null, IssueOutcome.Invalid },
        { StationState.InGame, CommandType.CloseApp, new CloseAppPayload(Guid.Empty), IssueOutcome.Invalid },
        { StationState.Ready, CommandType.CloseApp, new CloseAppPayload(Guid.NewGuid()), IssueOutcome.TransitionNotAllowed },
        { StationState.Off, CommandType.CloseApp, new CloseAppPayload(Guid.NewGuid()), IssueOutcome.TransitionNotAllowed },
        { StationState.Blocked, CommandType.CloseApp, new CloseAppPayload(Guid.NewGuid()), IssueOutcome.TransitionNotAllowed },

        // Shutdown / Restart: payload non ammesso, stati non ammessi.
        { StationState.Ready, CommandType.Shutdown, new ShowMessagePayload("no"), IssueOutcome.Invalid },
        { StationState.InGame, CommandType.Shutdown, null, IssueOutcome.TransitionNotAllowed },
        { StationState.SessionOpen, CommandType.Shutdown, null, IssueOutcome.TransitionNotAllowed },
        { StationState.Off, CommandType.Shutdown, null, IssueOutcome.TransitionNotAllowed },
        { StationState.InGame, CommandType.Restart, null, IssueOutcome.TransitionNotAllowed },

        // EnterMaintenance / ExitMaintenance / RetryCleanup / Lock (Q26, D-28).
        { StationState.SessionOpen, CommandType.EnterMaintenance, null, IssueOutcome.TransitionNotAllowed },
        { StationState.Maintenance, CommandType.EnterMaintenance, null, IssueOutcome.TransitionNotAllowed },
        { StationState.Ready, CommandType.RetryCleanup, null, IssueOutcome.TransitionNotAllowed },
        { StationState.Ready, CommandType.ExitMaintenance, null, IssueOutcome.TransitionNotAllowed },
        { StationState.SessionOpen, CommandType.Lock, null, IssueOutcome.TransitionNotAllowed },
        { StationState.InGame, CommandType.Lock, null, IssueOutcome.TransitionNotAllowed },
        { StationState.Off, CommandType.Lock, null, IssueOutcome.TransitionNotAllowed },

        // Comandi di sessione emessi fuori dal servizio di sessione -> rifiutati.
        { StationState.SessionOpen, CommandType.EndSession, new SessionPayload(Guid.NewGuid()), IssueOutcome.Invalid },
        { StationState.Ready, CommandType.OpenSession, new SessionPayload(Guid.NewGuid()), IssueOutcome.Invalid },
        { StationState.AccessRequested, CommandType.GrantAccess, new GrantAccessPayload(Guid.NewGuid(), Guid.NewGuid()), IssueOutcome.Invalid },
        { StationState.AccessRequested, CommandType.DenyAccess, new DenyAccessPayload(Guid.NewGuid(), AccessDenialReason.Rejected), IssueOutcome.Invalid },
        { StationState.SessionOpen, CommandType.PauseSession, new SessionPayload(Guid.NewGuid()), IssueOutcome.Invalid },
        { StationState.SessionOpen, CommandType.ResumeSession, new SessionPayload(Guid.NewGuid()), IssueOutcome.Invalid },
        { StationState.Closing, CommandType.BeginCleanup, new SessionPayload(Guid.NewGuid()), IssueOutcome.Invalid },
    };

    [Theory]
    [MemberData(nameof(InvalidIssueCases))]
    [Trait("Req", "AG-03")]
    public async Task Issue_InvalidPayloadStateOrSessionCommand_RejectedWithoutCreatingCommand(
        StationState state,
        CommandType type,
        CommandPayload? payload,
        IssueOutcome expected)
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var opId = Guid.CreateVersion7(TestData.T0);
        var ct = TestContext.Current.CancellationToken;

        var stationId = await CreateStationInStateAsync(testDb, 1, state, time, ct);

        await using var db = testDb.CreateContext();
        var commands = CreateCommandService(db, time);

        var result = await commands.IssueAsync(stationId, type, payload, Actor.Operator(opId), ct);

        Assert.False(result.IsIssued);
        Assert.Equal(expected, result.Outcome);
        Assert.Null(result.CommandId);
        if (expected == IssueOutcome.TransitionNotAllowed)
        {
            Assert.Equal(state, result.CurrentState);
        }

        Assert.Empty(await db.Commands.AsNoTracking().ToListAsync(ct));
        Assert.Empty(await db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.CommandIssued)
            .ToListAsync(ct));
    }

    [Fact]
    [Trait("Req", "AG-03")]
    public async Task Issue_UnknownStation_ReturnsStationNotFound()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        await using var db = testDb.CreateContext();
        var commands = CreateCommandService(db, time);

        var res = await commands.IssueAsync(
            Guid.CreateVersion7(),
            CommandType.ShowMessage,
            new ShowMessagePayload("Ciao"),
            Actor.Operator(Guid.CreateVersion7()),
            TestContext.Current.CancellationToken);

        Assert.Equal(IssueOutcome.StationNotFound, res.Outcome);
        Assert.Empty(await db.Commands.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "NF-09")]
    [Trait("Req", "AG-03")]
    public async Task Issue_UsesConfiguredDefaultAndOverrideExpiries()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(TestData.T0);
        var stationId = await CreateStationInStateAsync(testDb, 1, StationState.Ready, time, ct);

        var options = new CommandOptions
        {
            DefaultExpirySeconds = 45,
            SweepIntervalSeconds = 5,
            ExpiryOverridesSeconds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Shutdown"] = 600,
                ["EnterMaintenance"] = 600,
                ["Restart"] = 600,
                ["BeginCleanup"] = 600,
            },
        };

        await using var db = testDb.CreateContext();
        var commands = CreateCommandService(db, time, options);

        var interactive = await commands.IssueAsync(stationId, CommandType.ShowMessage, new ShowMessagePayload("Ciao"), Actor.Operator(opId), ct);
        var shutdown = await commands.IssueAsync(stationId, CommandType.Shutdown, null, Actor.Operator(opId), ct);
        Assert.True(interactive.IsIssued);
        Assert.True(shutdown.IsIssued);

        var interactiveRow = await db.Commands.AsNoTracking().SingleAsync(c => c.Id == interactive.CommandId, ct);
        var shutdownRow = await db.Commands.AsNoTracking().SingleAsync(c => c.Id == shutdown.CommandId, ct);

        Assert.Equal(TimeSpan.FromSeconds(45), interactiveRow.ExpiresAt - interactiveRow.IssuedAt);
        Assert.Equal(TimeSpan.FromSeconds(600), shutdownRow.ExpiresAt - shutdownRow.IssuedAt);
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [InlineData("Commands:DefaultExpirySeconds", "0")]
    [InlineData("Commands:SweepIntervalSeconds", "0")]
    [InlineData("Commands:ExpiryOverridesSeconds:Shutdown", "0")]
    [InlineData("Commands:ExpiryOverridesSeconds:NotACommand", "60")]
    [InlineData("Commands:ExpiryOverridesSeconds:999", "60")]
    public async Task Startup_InvalidCommandOptions_RefusedWithExitCode3(string key, string value)
    {
        await using var factory = new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?>
        {
            [key] = value,
        });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.Services);

        var record = Assert.Single(ex.Records);
        Assert.Equal(1002, record.Id.Id);
    }

    internal static async Task<Guid> CreateStationInStateAsync(
        TestDatabase testDb,
        int number,
        StationState targetState,
        TimeProvider time,
        CancellationToken ct)
    {
        Guid stationId;
        await using (var db = testDb.CreateContext())
        {
            stationId = await TestData.AddStationAsync(db, number);
            await TransitionToAsync(new StationStateService(db, time, new FakeLogger<StationStateService>()), stationId, targetState, ct);
        }

        return stationId;
    }

    internal static async Task TransitionToAsync(
        IStationStateService stateService,
        Guid stationId,
        StationState target,
        CancellationToken ct)
    {
        var agent = Actor.Agent(stationId);
        var client = Actor.Client(stationId);
        var op = Actor.Operator(Guid.CreateVersion7());

        switch (target)
        {
            case StationState.Off:
                return;
            case StationState.Booting:
                Assert.True((await stateService.ApplyAsync(stationId, StationTrigger.AgentStarted, agent, null, ct)).IsSuccess);
                return;
            case StationState.Cleaning:
                Assert.True((await stateService.ApplyAsync(stationId, StationTrigger.AgentStarted, agent, null, ct)).IsSuccess);
                Assert.True((await stateService.ApplyAsync(stationId, StationTrigger.BootCompletedNoSession, agent, null, ct)).IsSuccess);
                return;
            case StationState.Blocked:
                await TransitionToAsync(stateService, stationId, StationState.Cleaning, ct);
                Assert.True((await stateService.ApplyAsync(stationId, StationTrigger.CleanupFailed, agent, null, ct)).IsSuccess);
                return;
            case StationState.Ready:
                await TransitionToAsync(stateService, stationId, StationState.Cleaning, ct);
                Assert.True((await stateService.ApplyAsync(stationId, StationTrigger.CleanupSucceeded, agent, null, ct)).IsSuccess);
                return;
            case StationState.AccessRequested:
                await TransitionToAsync(stateService, stationId, StationState.Ready, ct);
                Assert.True((await stateService.ApplyAsync(stationId, StationTrigger.AccessRequested, client, null, ct)).IsSuccess);
                return;
            case StationState.Maintenance:
                await TransitionToAsync(stateService, stationId, StationState.Ready, ct);
                Assert.True((await stateService.ApplyAsync(stationId, StationTrigger.EnterMaintenance, op, null, ct)).IsSuccess);
                return;
            case StationState.SessionOpen:
                await TransitionToAsync(stateService, stationId, StationState.Ready, ct);
                Assert.True((await stateService.ApplyAsync(stationId, StationTrigger.SessionOpened, op, null, ct)).IsSuccess);
                return;
            case StationState.InGame:
                await TransitionToAsync(stateService, stationId, StationState.SessionOpen, ct);
                Assert.True((await stateService.ApplyAsync(stationId, StationTrigger.FirstGameStarted, agent, null, ct)).IsSuccess);
                return;
            case StationState.Closing:
                await TransitionToAsync(stateService, stationId, StationState.SessionOpen, ct);
                Assert.True((await stateService.ApplyAsync(stationId, StationTrigger.SessionEnded, op, null, ct)).IsSuccess);
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(target), target, null);
        }
    }

    internal static CommandService CreateCommandService(UnderdomeDbContext db, TimeProvider time, CommandOptions? options = null)
    {
        var opts = options ?? new CommandOptions
        {
            DefaultExpirySeconds = 30,
            SweepIntervalSeconds = 5,
            ExpiryOverridesSeconds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Shutdown"] = 600,
                ["EnterMaintenance"] = 600,
                ["Restart"] = 600,
                ["BeginCleanup"] = 600,
            },
            ForeignResultAuditLimit = new ForeignResultAuditLimitOptions { PermitLimit = 5, WindowSeconds = 60 },
        };
        var stateService = new StationStateService(db, time, new FakeLogger<StationStateService>());
        return new CommandService(
            db,
            stateService,
            new StationPresenceTracker(),
            new NoopDispatcher(),
            Options.Create(opts),
            time,
            new FakeLogger<CommandService>(),
            new ForeignCommandResultLimiter());
    }

    private sealed class NoopDispatcher : ICommandDispatcher
    {
        public Task<bool> TrySendAsync(Guid stationId, CommandEnvelope envelope, CancellationToken cancellationToken = default)
            => Task.FromResult(false);
    }
}
