using Underdome.Agent.Processes;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Processes;

// Req: AG-04, FE-04 - piano 044, criterio 8.
public sealed class ForegroundTrackerTests
{
    [Fact]
    [Trait("Req", "AG-04")]
    [Trait("Req", "FE-04")]
    public async Task GameThenShellThenOtherSession_HeartbeatNames_ForegroundChangedTwice()
    {
        await using var kit = new ProcessKit();
        await kit.InitializeAsync(StationState.SessionOpen, ProcessSamples.Fortnite);
        using var tracker = new ForegroundTracker(kit.View, kit.Shell, kit.Notifier);
        var game = kit.Processes.Add("FortniteClient-Win64-Shipping.exe");
        var shell = kit.Processes.Add("Underdome.Shell.exe");
        var otherSession = kit.Processes.Add("winlogon.exe", sessionId: 0);
        kit.Shell.Set(shell);
        await kit.ScanAsync();

        tracker.OnForegroundReport(game);
        Assert.Equal("Fortnite", tracker.ForegroundApp);
        Assert.Equal(ProcessSamples.Fortnite.Id, tracker.RunningCatalogItemId);

        tracker.OnForegroundReport(shell);
        Assert.Equal(ForegroundTracker.ShellAppName, tracker.ForegroundApp);
        Assert.Equal(ProcessSamples.Fortnite.Id, tracker.RunningCatalogItemId);

        tracker.OnForegroundReport(otherSession);
        Assert.Null(tracker.ForegroundApp);

        // Stesso stato ripetuto: nessuna nuova notifica.
        tracker.OnForegroundReport(shell);
        await kit.ScanAsync();

        var changes = kit.Notifier.Sent.OfType<ForegroundChanged>().ToList();
        Assert.Equal(
            [new ForegroundChanged(false, true, ProcessSamples.Fortnite.Id), new ForegroundChanged(true, false, null)],
            changes);
    }

    [Fact]
    [Trait("Req", "AG-04")]
    public async Task UnknownProcess_ImageNameTruncatedTo64_NewGameRecognizedAfterNextScan()
    {
        await using var kit = new ProcessKit();
        await kit.InitializeAsync(StationState.SessionOpen, ProcessSamples.Fortnite);
        using var tracker = new ForegroundTracker(kit.View, kit.Shell, kit.Notifier);
        var longName = new string('a', 80) + ".exe";
        var other = kit.Processes.Add(longName);
        await kit.ScanAsync();
        tracker.OnForegroundReport(other);
        Assert.Equal(longName[..64], tracker.ForegroundApp);
        Assert.Null(tracker.RunningCatalogItemId);

        var game = kit.Processes.Add("FortniteClient-Win64-Shipping.exe");
        tracker.OnForegroundReport(game);
        Assert.Null(tracker.ForegroundApp);
        await kit.ScanAsync();
        Assert.Equal("Fortnite", tracker.ForegroundApp);
    }
}
