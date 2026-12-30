using Underdome.Agent.Cleanup;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Cleanup;

// Req: AG-05, SC-07 - piano 071, criterio 2: logout di tutte le sessioni del cliente (anche disconnesse), mai di altri utenti.
public sealed class LogoffClientSessionStepTests
{
    [Fact]
    [Trait("Req", "AG-05")]
    public async Task Run_ActiveAndDisconnectedClientPlusAdmin_LogsOffOnlyClient()
    {
        using var kit = new CleanupStepKit();
        kit.Wts.Add(0, "SYSTEM", WtsSessionState.Disconnected);
        kit.Wts.Add(1, "Cliente", WtsSessionState.Active);
        kit.Wts.Add(2, "Admin", WtsSessionState.Active);
        kit.Wts.Add(3, "cliente", WtsSessionState.Disconnected);

        var result = await kit.DriveAsync(kit.Logoff().RunAsync(TestContext.Current.CancellationToken), TimeSpan.FromMilliseconds(500));

        Assert.True(result.Succeeded);
        Assert.Equal([1, 3], kit.Wts.Logoffs.Order());
        Assert.Equal([0, 2], kit.Wts.Ids);
    }

    [Fact]
    [Trait("Req", "AG-05")]
    public async Task Run_SessionDisappearsLater_WaitsThenSucceeds()
    {
        using var kit = new CleanupStepKit();
        kit.Wts.Add(1, "Cliente", WtsSessionState.Active);
        kit.Wts.Stuck.Add(1);

        var run = kit.Logoff().RunAsync(TestContext.Current.CancellationToken);
        kit.Time.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.False(run.IsCompleted);
        kit.Wts.Remove(1);

        var result = await kit.DriveAsync(run, TimeSpan.FromMilliseconds(500));
        Assert.True(result.Succeeded);
    }

    [Fact]
    [Trait("Req", "AG-05")]
    public async Task Run_SessionNeverDisappears_LogoffFailed()
    {
        using var kit = new CleanupStepKit();
        kit.Wts.Add(4, "Cliente", WtsSessionState.Disconnected);
        kit.Wts.Stuck.Add(4);

        var result = await kit.DriveAsync(kit.Logoff().RunAsync(TestContext.Current.CancellationToken), TimeSpan.FromMilliseconds(500));

        Assert.Equal(CleanupStepResult.Failure("logoff-failed"), result);
        // Entro il tempo del passo (60 s): risponde con il proprio codice prima dello step-timeout del percorso.
        Assert.True(kit.Time.GetUtcNow() - AgentUnit.T0 < TimeSpan.FromSeconds(60));
    }

    [Fact]
    [Trait("Req", "AG-05")]
    public async Task Run_NoClientSession_SucceedsWithoutLogoff()
    {
        using var kit = new CleanupStepKit();
        kit.Wts.Add(2, "Admin", WtsSessionState.Active);

        var result = await kit.Logoff().RunAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Empty(kit.Wts.Logoffs);
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public async Task Run_ClientSidNotAllowed_ProfileDeleteFailedNoLogoff()
    {
        using var kit = new CleanupStepKit();
        kit.UseAccounts(new System.Security.Principal.SecurityIdentifier("S-1-5-21-1-2-3-500"));
        kit.Wts.Add(1, "Cliente", WtsSessionState.Active);

        var result = await kit.Logoff().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CleanupStepResult.Failure("profile-delete-failed"), result);
        Assert.Empty(kit.Wts.Logoffs);
    }

    // Req: SC-07 - piano 077, criterio 4 (Q130 = A): account rifiutato = nessun logout, client-account-rejected.
    [Theory]
    [Trait("Req", "SC-07")]
    [InlineData(Underdome.Agent.Identity.ClientGroupCheck.Administrator)]
    [InlineData(Underdome.Agent.Identity.ClientGroupCheck.NotInRequiredGroup)]
    public async Task Run_ClientAccountRejected_NoLogoff(Underdome.Agent.Identity.ClientGroupCheck check)
    {
        using var kit = new CleanupStepKit();
        kit.Wts.Add(1, "Cliente", WtsSessionState.Active);
        kit.Groups.Result = (_, _) => check;

        var result = await kit.Logoff().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CleanupStepResult.Failure("client-account-rejected"), result);
        Assert.Empty(kit.Wts.Logoffs);
        Assert.Equal([1], kit.Wts.Ids);
    }
}
