using Microsoft.Extensions.Logging.Abstractions;
using Underdome.Agent.Launching;
using Underdome.Agent.Processes;
using Underdome.Agent.Session;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Launching;

// Req: AG-07, SC-03, TR-03 - piano 044, criteri 1, 2 e 7.
public sealed class LaunchServiceTests
{
    private const string SteamExe = @"C:\Program Files (x86)\Steam\steam.exe";

    private sealed class Kit : IAsyncDisposable
    {
        public Kit()
        {
            Files.Files.Add(SteamExe);
            Files.Files.Add(ProcessSamples.RocketLeague.LaunchCommand);
            Registry.Machine["steam"] = "\"" + SteamExe + "\" -- \"%1\"";
            Tracker = new LaunchTracker(Processes.Notifier, Processes.View, Processes.Unit.Time, Processes.Unit.OptionsValue);
            Service = new LaunchService(
                Processes.Unit.State,
                Processes.Catalog.Store,
                new LaunchCommandResolver(Registry, Files, Processes.Unit.OptionsValue),
                Launcher,
                Processes.Sessions,
                Tracker,
                Launched,
                Processes.Unit.Alerts,
                Processes.Unit.Time,
                Processes.Unit.OptionsValue,
                NullLogger<LaunchService>.Instance);
        }

        public ProcessKit Processes { get; } = new();

        public FakeHandlerRegistry Registry { get; } = new();

        public FakeFileProbe Files { get; } = new();

        public RecordingUserLauncher Launcher { get; } = new();

        public LaunchTracker Tracker { get; }

        public LaunchedProcessRegistry Launched { get; } = new();

        public LaunchService Service { get; }

        public Task<ClientActionResult> LaunchAsync(Guid id) => Service.LaunchAsync(id, TestContext.Current.CancellationToken);

        public List<LaunchStep> Steps(Guid id) =>
            [.. Processes.Notifier.Sent.OfType<LaunchProgress>().Where(p => p.CatalogItemId == id).Select(p => p.Step)];

        public async ValueTask DisposeAsync()
        {
            Tracker.Dispose();
            await Processes.DisposeAsync();
        }
    }

    public static TheoryData<string, string> RejectionCases => new()
    {
        { "ready", ShellProtocol.ErrorCodes.NotAllowedInState },
        { "unknown", ShellProtocol.ErrorCodes.UnknownItem },
        { "not-installed", ShellProtocol.ErrorCodes.NotInstalled },
        { "twice", ShellProtocol.ErrorCodes.Busy },
    };

    [Theory]
    [Trait("Req", "AG-07")]
    [MemberData(nameof(RejectionCases))]
    public async Task Rejections_ReturnCode_NothingStartedTwice(string scenario, string expected)
    {
        await using var kit = new Kit();
        var item = ProcessSamples.RocketLeague;
        await kit.Processes.InitializeAsync(scenario == "ready" ? StationState.Ready : StationState.SessionOpen, item);
        var id = item.Id;
        switch (scenario)
        {
            case "unknown":
                id = Guid.NewGuid();
                break;
            case "not-installed":
                await kit.Processes.Catalog.Store.SetInstalledAsync(new Dictionary<Guid, bool> { [item.Id] = false }, AgentUnit.T0, TestContext.Current.CancellationToken);
                break;
            case "twice":
                Assert.Equal(ShellRequestOutcome.Accepted, (await kit.LaunchAsync(id)).Outcome);
                kit.Processes.Unit.Time.Advance(TimeSpan.FromSeconds(9));
                break;
        }

        var result = await kit.LaunchAsync(id);

        Assert.Equal(ShellRequestOutcome.Rejected, result.Outcome);
        Assert.Equal(expected, result.ErrorCode);
        Assert.Equal(scenario == "twice" ? 1 : 0, kit.Launcher.Starts.Count);
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public async Task SameItemAfterDebounce_StartedAgain()
    {
        await using var kit = new Kit();
        await kit.Processes.InitializeAsync(StationState.InGame, ProcessSamples.RocketLeague);
        await kit.LaunchAsync(ProcessSamples.RocketLeague.Id);
        kit.Processes.Unit.Time.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(ShellRequestOutcome.Accepted, (await kit.LaunchAsync(ProcessSamples.RocketLeague.Id)).Outcome);
        Assert.Equal(2, kit.Launcher.Starts.Count);
    }

    [Fact]
    [Trait("Req", "AG-07")]
    [Trait("Req", "TR-03")]
    public async Task Executable_StartedAsClientWithArguments_ProgressRequestedProcessStarted_TimeNotStarted()
    {
        await using var kit = new Kit();
        var item = ProcessSamples.RocketLeague with { LaunchArguments = "-nomovie" };
        await kit.Processes.InitializeAsync(StationState.SessionOpen, item);

        var result = await kit.LaunchAsync(item.Id);

        Assert.Equal(ShellRequestOutcome.Accepted, result.Outcome);
        Assert.Equal((item.LaunchCommand, "-nomovie", 1), Assert.Single(kit.Launcher.Starts));
        Assert.Equal([LaunchStep.Requested, LaunchStep.ProcessStarted], kit.Steps(item.Id));
        var local = await kit.Processes.Unit.State.GetAsync(TestContext.Current.CancellationToken);
        Assert.Equal(StationState.SessionOpen, local.State);
        Assert.Null(local.TimeStartedAt);
        Assert.Empty(await kit.Processes.GameEventsAsync());
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public async Task SteamLink_HklmHandler_StartedWithLinkInPlaceOfPercentOne()
    {
        await using var kit = new Kit();
        var item = ProcessSamples.RocketLeague with { LaunchCommand = "steam://rungameid/252950", LaunchArguments = null };
        await kit.Processes.InitializeAsync(StationState.SessionOpen, item);

        Assert.Equal(ShellRequestOutcome.Accepted, (await kit.LaunchAsync(item.Id)).Outcome);
        Assert.Equal((SteamExe, "-- \"steam://rungameid/252950\"", 1), Assert.Single(kit.Launcher.Starts));

        // Piano 045, par. 5.1: il processo avviato dall'agente entra in "chiudi tutto" (pid e nome dell'immagine).
        Assert.Equal("steam.exe", kit.Launched.Snapshot()[4242]);
    }

    [Fact]
    [Trait("Req", "SC-03")]
    public async Task ForbiddenHandler_FailedLaunchFailed_OneAlertPerScheme_ProgressFailed()
    {
        await using var kit = new Kit();
        var item = ProcessSamples.RocketLeague with { LaunchCommand = "steam://rungameid/252950", LaunchArguments = null };
        await kit.Processes.InitializeAsync(StationState.SessionOpen, item);
        kit.Registry.Machine["steam"] = @"rundll32.exe url.dll,FileProtocolHandler %1";

        var first = await kit.LaunchAsync(item.Id);
        var second = await kit.LaunchAsync(item.Id);

        Assert.Equal(new ClientActionResult(ShellRequestOutcome.Failed, ShellProtocol.ErrorCodes.LaunchFailed), first);
        Assert.Equal(first, second);
        Assert.Empty(kit.Launcher.Starts);
        Assert.Equal([LaunchStep.Requested, LaunchStep.Failed, LaunchStep.Requested, LaunchStep.Failed], kit.Steps(item.Id));
        var alerts = kit.Processes.Catalog.Alerts();
        Assert.Single(alerts, a => a.Code == "launch-handler-invalid");
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public async Task StartFails_FailedLaunchFailed()
    {
        await using var kit = new Kit();
        await kit.Processes.InitializeAsync(StationState.SessionOpen, ProcessSamples.RocketLeague);
        kit.Launcher.Fail = true;

        var result = await kit.LaunchAsync(ProcessSamples.RocketLeague.Id);

        Assert.Equal(ShellRequestOutcome.Failed, result.Outcome);
        Assert.Equal(ShellProtocol.ErrorCodes.LaunchFailed, result.ErrorCode);
        Assert.Equal([LaunchStep.Requested, LaunchStep.Failed], kit.Steps(ProcessSamples.RocketLeague.Id));
    }

    // Req: AG-04, SC-01 - piano 070, par. 5.2, criterio 5: senza profilo la voce non parte; verso la shell launch-failed (il
    // codice preciso solo nel log), nessun avviso dal servizio di avvio (lo da' il supervisore della shell).
    [Fact]
    [Trait("Req", "AG-04")]
    [Trait("Req", "SC-01")]
    public async Task ProfileUnavailable_FailedLaunchFailed_NoStart()
    {
        await using var kit = new Kit();
        await kit.Processes.InitializeAsync(StationState.SessionOpen, ProcessSamples.RocketLeague);
        kit.Launcher.ProfileUnavailable = true;

        var result = await kit.LaunchAsync(ProcessSamples.RocketLeague.Id);

        Assert.Equal(new ClientActionResult(ShellRequestOutcome.Failed, ShellProtocol.ErrorCodes.LaunchFailed), result);
        Assert.Empty(kit.Launcher.Starts);
        Assert.Equal([LaunchStep.Requested, LaunchStep.Failed], kit.Steps(ProcessSamples.RocketLeague.Id));
        Assert.Empty(kit.Processes.Catalog.Alerts());

        // La voce si puo' richiedere subito (nessun debounce dopo un avvio fallito).
        kit.Launcher.ProfileUnavailable = false;
        Assert.Equal(ClientActionResult.Accepted, await kit.LaunchAsync(ProcessSamples.RocketLeague.Id));
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public async Task SteamThenGame_LauncherDetectedThenGameDetected()
    {
        await using var kit = new Kit();
        var item = ProcessSamples.Fortnite with { LaunchCommand = "steam://rungameid/1", Launcher = CatalogLauncher.Steam };
        await kit.Processes.InitializeAsync(StationState.SessionOpen, item);

        await kit.LaunchAsync(item.Id);
        kit.Processes.Processes.Add("steam.exe");
        await kit.Processes.ScanAsync();
        await kit.Processes.ScanAsync();
        kit.Processes.Processes.Add("FortniteClient-Win64-Shipping.exe");
        await kit.Processes.ScanAsync();
        await kit.Processes.ScanAsync();

        Assert.Equal([LaunchStep.Requested, LaunchStep.ProcessStarted, LaunchStep.LauncherDetected, LaunchStep.GameDetected], kit.Steps(item.Id));
        Assert.Equal(0, kit.Tracker.PendingCount);
    }

    [Fact]
    [Trait("Req", "AG-07")]
    [Trait("Req", "TR-03")]
    public async Task NoGameFor901Seconds_TimedOut_GameLaterStillStartsTime()
    {
        await using var kit = new Kit();
        await kit.Processes.InitializeAsync(StationState.SessionOpen, ProcessSamples.RocketLeague);
        await kit.LaunchAsync(ProcessSamples.RocketLeague.Id);
        kit.Processes.Unit.Time.Advance(TimeSpan.FromSeconds(899));
        await kit.Processes.ScanAsync();
        Assert.DoesNotContain(LaunchStep.TimedOut, kit.Steps(ProcessSamples.RocketLeague.Id));

        kit.Processes.Unit.Time.Advance(TimeSpan.FromSeconds(2));
        await kit.Processes.ScanAsync();
        Assert.Equal(LaunchStep.TimedOut, kit.Steps(ProcessSamples.RocketLeague.Id)[^1]);

        kit.Processes.Processes.Add("RocketLeague.exe");
        await kit.Processes.ScanAsync();
        Assert.Equal(AgentEventType.FirstGameStarted, Assert.Single(await kit.Processes.GameEventsAsync()).Type);
        Assert.DoesNotContain(LaunchStep.GameDetected, kit.Steps(ProcessSamples.RocketLeague.Id));
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public async Task NoClientSession_FailedLaunchFailed()
    {
        await using var kit = new Kit();
        await kit.Processes.InitializeAsync(StationState.SessionOpen, ProcessSamples.RocketLeague);
        kit.Processes.Sessions.Set(null);

        var result = await kit.LaunchAsync(ProcessSamples.RocketLeague.Id);

        Assert.Equal(ShellRequestOutcome.Failed, result.Outcome);
        Assert.Empty(kit.Launcher.Starts);
    }
}
