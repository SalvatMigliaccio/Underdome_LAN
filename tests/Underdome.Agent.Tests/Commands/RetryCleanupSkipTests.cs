using Underdome.Agent.Cleanup;
using Underdome.Agent.Configuration;
using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Commands;

// Req: D-22, SC-10, AG-03, CV-02 - piano 078, par. 5.2, criterio 4: "Riprova senza controllo cartelle" (RetryCleanup con
// SkipRedirectionCheck = true) salta InspectProfileRedirections per una sola pulizia, da Bloccata e nel riallineamento da Pronta;
// senza salto il controllo resta. Hive finto con TEMP fuori dal profilo, cartelle solo in %TEMP%.
public sealed class RetryCleanupSkipTests
{
    private static readonly DateTimeOffset T0 = AgentUnit.T0;

    private sealed class Harness : IAsyncDisposable
    {
        private Harness(CleanupStepKit steps, AgentUnit.Kit kit, CommandKit commands)
        {
            Steps = steps;
            Kit = kit;
            Commands = commands;
        }

        public CleanupStepKit Steps { get; }

        public AgentUnit.Kit Kit { get; }

        public CommandKit Commands { get; }

        public static async Task<Harness> StartAsync(LocalStationState state)
        {
            var steps = new CleanupStepKit();
            var profile = steps.Temp.Combine(@"Users\Cliente");
            Directory.CreateDirectory(profile);
            steps.Locator.Profile = () => CleanupStepKit.Profile(profile, T0);
            steps.Hive.Values = [new UserHiveValue(InspectProfileRedirectionsStep.EnvironmentKey, "TEMP", @"D:\tmp")];

            // Il passo vero condivide lo stato della pulizia con il percorso del kit (creato dopo: riferimento differito).
            InspectProfileRedirectionsStep? inspect = null;
            var step = new FakeCleanupStep(CleanupStepNames.InspectProfileRedirections, ct => inspect!.RunAsync(ct));
            var kit = new AgentUnit.Kit(
                T0,
                o =>
                {
                    o.SessionMode = AgentSessionMode.Wts;
                    o.Cleanup.PartialCleanupAcknowledged = true;
                    o.Cleanup.Steps.Add(CleanupStepNames.InspectProfileRedirections);
                },
                [step]);
            inspect = steps.Inspect(kit.RunState);
            await kit.Journal.InitializeAsync(TestContext.Current.CancellationToken);
            await kit.Journal.SaveStateAsync(state, TestContext.Current.CancellationToken);
            return new Harness(steps, kit, new CommandKit(kit));
        }

        public async Task<StationState> StateAsync() => (await Kit.State.GetAsync(TestContext.Current.CancellationToken)).State;

        public async ValueTask DisposeAsync()
        {
            await Commands.DisposeAsync();
            await Kit.DisposeAsync();
            Steps.Dispose();
        }
    }

    private static string? FailureCode(IReadOnlyList<AgentEvent> events) =>
        events.Where(e => e.Type == AgentEventType.CleanupFailed).Select(e => ((CleanupFailedPayload)e.Payload!).ErrorCode).LastOrDefault();

    [Fact]
    [Trait("Req", "D-22")]
    public async Task FromBlocked_WithoutSkip_ProfileRedirectedStaysBlocked()
    {
        await using var h = await Harness.StartAsync(LocalStationState.Initial(T0) with { State = StationState.Blocked });

        var result = await h.Commands.RunAsync(CommandKit.Command(CommandType.RetryCleanup));

        Assert.Equal(CommandOutcome.Succeeded, result.Outcome);
        Assert.Equal(StationState.Blocked, await h.StateAsync());
        Assert.Equal("profile-redirected", FailureCode(await h.Kit.EventsAsync()));
        Assert.Equal(1, h.Steps.Hive.Calls);
    }

    [Theory]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    [InlineData(StationState.Blocked)]
    [InlineData(StationState.Ready)]
    public async Task WithSkip_CheckSkippedOnceThenActiveAgain(StationState initial)
    {
        await using var h = await Harness.StartAsync(LocalStationState.Initial(T0) with { State = initial });
        var command = CommandKit.Command(CommandType.RetryCleanup, new RetryCleanupPayload(true));

        var result = await h.Commands.RunAsync(command);

        Assert.Equal(CommandOutcome.Succeeded, result.Outcome);
        Assert.Equal(StationState.Ready, await h.StateAsync());
        Assert.Equal(0, h.Steps.Hive.Calls);
        var warning = Assert.Single(h.Steps.Logs.GetSnapshot(), r => r.Id.Id == 1635);
        Assert.Contains(command.CommandId.ToString(), warning.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(h.Kit.RunState.RedirectionCheckSkipCommandId);

        // Nuova pulizia senza un nuovo comando di salto (es. "Riprova pulizia" normale): il controllo si fa di nuovo.
        var again = await h.Commands.RunAsync(CommandKit.Command(CommandType.RetryCleanup));

        Assert.Equal(CommandOutcome.Succeeded, again.Outcome);
        Assert.Equal(StationState.Blocked, await h.StateAsync());
        Assert.Equal("profile-redirected", FailureCode(await h.Kit.EventsAsync()));
        Assert.Equal(1, h.Steps.Hive.Calls);
    }

    // Verifica qa (piano 078 criterio 4, "una sola pulizia"): lo stesso comando con salto riconsegnato dal server (stesso
    // CommandId, es. al Hello dopo una disconnessione) non riattiva il salto: esito dal journal, nessuna pulizia, nessun 1635.
    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    [Trait("Req", "AG-03")]
    public async Task WithSkip_SameCommandRedelivered_IdempotentNoSecondSkip()
    {
        await using var h = await Harness.StartAsync(LocalStationState.Initial(T0) with { State = StationState.Blocked });
        var command = CommandKit.Command(CommandType.RetryCleanup, new RetryCleanupPayload(true));

        Assert.Equal(CommandOutcome.Succeeded, (await h.Commands.RunAsync(command)).Outcome);
        Assert.Equal(StationState.Ready, await h.StateAsync());

        // La postazione torna Bloccata per profile-redirected con una pulizia successiva (riallineamento da Pronta, controllo attivo).
        Assert.Equal(CommandOutcome.Succeeded, (await h.Commands.RunAsync(CommandKit.Command(CommandType.RetryCleanup))).Outcome);
        Assert.Equal(StationState.Blocked, await h.StateAsync());
        Assert.Equal(1, h.Steps.Hive.Calls);

        var redelivered = await h.Commands.RunAsync(command);

        Assert.Equal(CommandOutcome.Succeeded, redelivered.Outcome);
        Assert.Equal(StationState.Blocked, await h.StateAsync());
        Assert.Null(h.Kit.RunState.RedirectionCheckSkipCommandId);
        Assert.Single(h.Steps.Logs.GetSnapshot(), r => r.Id.Id == 1635);
        Assert.Equal(1, h.Steps.Hive.Calls);
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "AG-03")]
    public async Task WithSkip_NotAllowedInState_SkipNeverRequested()
    {
        await using var h = await Harness.StartAsync(LocalStationState.Initial(T0) with { State = StationState.Maintenance });

        var result = await h.Commands.RunAsync(CommandKit.Command(CommandType.RetryCleanup, new RetryCleanupPayload(true)));

        Assert.Equal(CommandOutcome.Rejected, result.Outcome);
        Assert.Equal("not-allowed-in-state", result.ErrorCode);
        Assert.Null(h.Kit.RunState.RedirectionCheckSkipCommandId);

        // La pulizia che parte dopo (fine manutenzione) controlla comunque.
        Assert.Equal(CommandOutcome.Succeeded, (await h.Commands.RunAsync(CommandKit.Command(CommandType.ExitMaintenance))).Outcome);
        Assert.Equal(StationState.Blocked, await h.StateAsync());
        Assert.Equal("profile-redirected", FailureCode(await h.Kit.EventsAsync()));
        Assert.Equal(1, h.Steps.Hive.Calls);
    }
}
