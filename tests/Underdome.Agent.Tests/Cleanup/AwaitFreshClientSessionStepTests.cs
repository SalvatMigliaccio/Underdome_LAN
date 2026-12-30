using Underdome.Agent.Cleanup;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Cleanup;

// Req: CV-02, SC-07 - piano 071, criterio 6 (Q117 = A): Pronta solo dopo un nuovo accesso con profilo nuovo e non temporaneo.
public sealed class AwaitFreshClientSessionStepTests
{
    private static CleanupStepKit Arrange()
    {
        var kit = new CleanupStepKit();
        kit.RunState.BeginCleanup(AgentUnit.T0);
        kit.RunState.MarkProfileDeletionStarted(AgentUnit.T0);
        return kit;
    }

    [Fact]
    [Trait("Req", "CV-02")]
    public async Task Run_SessionWithNewProfile_Succeeds()
    {
        using var kit = Arrange();
        kit.Wts.Add(1, "Cliente", WtsSessionState.Active);
        kit.Locator.Profile = () => CleanupStepKit.Profile(@"C:\Users\Cliente", AgentUnit.T0.AddSeconds(20));

        var result = await kit.AwaitFresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
    }

    [Fact]
    [Trait("Req", "CV-02")]
    public async Task Run_CreatedWithinTolerance_Succeeds()
    {
        using var kit = Arrange();
        kit.Wts.Add(1, "Cliente", WtsSessionState.Active);
        kit.Locator.Profile = () => CleanupStepKit.Profile(@"C:\Users\Cliente", AgentUnit.T0.AddSeconds(-4));

        Assert.True((await kit.AwaitFresh().RunAsync(TestContext.Current.CancellationToken)).Succeeded);
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public async Task Run_TemporaryProfile_TemporaryProfile()
    {
        using var kit = Arrange();
        kit.Wts.Add(1, "Cliente", WtsSessionState.Active);
        kit.Locator.Profile = () => CleanupStepKit.Profile(@"C:\Users\TEMP", AgentUnit.T0.AddSeconds(20), temporary: true);

        var result = await kit.AwaitFresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CleanupStepResult.Failure("temporary-profile"), result);
    }

    [Fact]
    [Trait("Req", "CV-02")]
    public async Task Run_OldProfile_WaitsThenFreshSessionTimeout()
    {
        using var kit = Arrange();
        kit.Wts.Add(1, "Cliente", WtsSessionState.Active);
        kit.Locator.Profile = () => CleanupStepKit.Profile(@"C:\Users\Cliente", AgentUnit.T0.AddDays(-3));

        var run = kit.AwaitFresh().RunAsync(TestContext.Current.CancellationToken);
        kit.Time.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.False(run.IsCompleted);

        var result = await kit.DriveAsync(run, TimeSpan.FromSeconds(1));

        Assert.Equal(CleanupStepResult.Failure("fresh-session-timeout"), result);
        Assert.True(kit.Time.GetUtcNow() - AgentUnit.T0 < TimeSpan.FromSeconds(300));
    }

    [Fact]
    [Trait("Req", "CV-02")]
    public async Task Run_NoSession_FreshSessionTimeout()
    {
        using var kit = Arrange();
        kit.Locator.Profile = () => CleanupStepKit.Profile(@"C:\Users\Cliente", AgentUnit.T0.AddSeconds(20));

        var result = await kit.DriveAsync(kit.AwaitFresh().RunAsync(TestContext.Current.CancellationToken), TimeSpan.FromSeconds(10));

        Assert.Equal(CleanupStepResult.Failure("fresh-session-timeout"), result);
    }

    [Fact]
    [Trait("Req", "CV-02")]
    public async Task Run_SessionArrivesLater_Succeeds()
    {
        using var kit = Arrange();
        kit.Locator.Profile = () => CleanupStepKit.Profile(@"C:\Users\Cliente", AgentUnit.T0.AddSeconds(40));

        var run = kit.AwaitFresh().RunAsync(TestContext.Current.CancellationToken);
        kit.Time.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.False(run.IsCompleted);
        kit.Wts.Add(1, "Cliente", WtsSessionState.Active);

        Assert.True((await kit.DriveAsync(run, TimeSpan.FromSeconds(1))).Succeeded);
    }

    // Verifica qa - piano 077, criterio 4 (passo 6): un cliente amministratore (anche solo nel token della nuova sessione) o
    // fuori da UnderdomeClients fa fallire il passo con client-account-rejected, senza dichiarare pronta la postazione.
    [Theory]
    [Trait("Req", "SC-01")]
    [Trait("Req", "SC-07")]
    [InlineData(1)] // Administrator
    [InlineData(2)] // ForbiddenGroup
    [InlineData(3)] // NotInRequiredGroup
    [InlineData(4)] // Unknown
    public async Task Run_ClientAccountRejected_FailsWithClientAccountRejected(int check)
    {
        using var kit = Arrange();
        kit.Wts.Add(1, "Cliente", WtsSessionState.Active);
        kit.Locator.Profile = () => CleanupStepKit.Profile(@"C:\Users\Cliente", AgentUnit.T0.AddSeconds(20));
        kit.Groups.Result = (_, session) => session == 1 ? (Underdome.Agent.Identity.ClientGroupCheck)check : Underdome.Agent.Identity.ClientGroupCheck.Allowed;

        var result = await kit.AwaitFresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CleanupStepResult.Failure("client-account-rejected"), result);
        Assert.Contains(kit.Groups.Calls, c => c.SessionId == 1);
    }
}
