using System.Security.Principal;
using Microsoft.Extensions.Logging;
using Underdome.Agent.Cleanup;
using Underdome.Agent.Identity;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Cleanup;

// Req: SC-07 - piano 071, par. 5.2 (guardie del SID) e criterio 3: solo account locali della macchina con RID >= 1000, non 500.
public sealed class ClientSidGuardTests
{
    [Theory]
    [Trait("Req", "SC-07")]
    [InlineData("S-1-5-18", false)]
    [InlineData("S-1-5-19", false)]
    [InlineData("S-1-5-20", false)]
    [InlineData("S-1-5-21-1-2-3-500", false)]
    [InlineData("S-1-5-21-1-2-3-999", false)]
    [InlineData("S-1-5-21-9-8-7-1001", false)]
    [InlineData("S-1-5-32-545", false)]
    [InlineData("S-1-5-21-1-2-3-1001", true)]
    public void Check_Sid_AllowedOnlyLocalUserAccount(string sid, bool allowed)
    {
        using var kit = new CleanupStepKit();

        var reason = kit.Guard.Check(new SecurityIdentifier(sid));

        Assert.Equal(allowed, reason is null);
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void ResolveAllowedClientSid_RejectedOrMissing_NullWithError()
    {
        using var kit = new CleanupStepKit();
        kit.UseAccounts(new SecurityIdentifier("S-1-5-21-1-2-3-500"));
        Assert.Equal(ClientSidDecision.Rejected("profile-delete-failed"), kit.Guard.ResolveAllowedClientSid("DeleteClientProfile"));

        kit.UseAccounts(null);
        Assert.Equal(ClientSidDecision.Rejected("profile-delete-failed"), kit.Guard.ResolveAllowedClientSid("DeleteClientProfile"));

        // Piano 077: i rifiuti di forma non arrivano al controllo dei gruppi.
        Assert.Empty(kit.Groups.Calls);

        var errors = kit.GuardLogger.Collector.GetSnapshot().Where(r => r.Id.Id == 1612).ToList();
        Assert.Equal(2, errors.Count);
        Assert.All(errors, r => Assert.Equal(LogLevel.Error, r.Level));
    }

    // Req: SC-07, SC-01 - piano 077, par. 5.2, criterio 4: gruppi dell'account; ogni esito diverso da Allowed = client-account-rejected.
    [Theory]
    [Trait("Req", "SC-07")]
    [Trait("Req", "SC-01")]
    [InlineData(ClientGroupCheck.Administrator, "administrator")]
    [InlineData(ClientGroupCheck.ForbiddenGroup, "forbidden-group")]
    [InlineData(ClientGroupCheck.NotInRequiredGroup, "not-in-required-group")]
    [InlineData(ClientGroupCheck.Unknown, "unverifiable")]
    [InlineData(ClientGroupCheck.Allowed, null)]
    public void ResolveAllowedClientSid_GroupCheck_RejectedWithClientAccountRejected(ClientGroupCheck check, string? reason)
    {
        using var kit = new CleanupStepKit();
        kit.Groups.Result = (_, _) => check;

        var decision = kit.Guard.ResolveAllowedClientSid("LogoffClientSession");

        var errors = kit.GuardLogger.Collector.GetSnapshot().Where(r => r.Id.Id == 1634).ToList();
        if (reason is null)
        {
            Assert.Equal(ClientSidDecision.Allowed(CleanupStepKit.ClientSid), decision);
            Assert.Empty(errors);
            return;
        }

        Assert.Equal(ClientSidDecision.Rejected("client-account-rejected"), decision);
        var error = Assert.Single(errors);
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
        Assert.Contains(CleanupStepKit.ClientSid.Value, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void ResolveAllowedClientSid_WithClientSession_ChecksEverySessionToken_WorstWins()
    {
        using var kit = new CleanupStepKit();
        kit.Wts.Add(1, "Cliente", WtsSessionState.Active);
        kit.Wts.Add(2, "Admin", WtsSessionState.Active);
        kit.Wts.Add(3, "Cliente", WtsSessionState.Disconnected);
        kit.Groups.Result = (_, session) => session == 3 ? ClientGroupCheck.Administrator : ClientGroupCheck.Allowed;

        var withSession = kit.Guard.ResolveAllowedClientSid("InspectProfileRedirections", useClientSession: true);

        Assert.Equal(ClientSidDecision.Rejected("client-account-rejected"), withSession);
        Assert.Equal([1, 3], kit.Groups.Calls.Select(c => c.SessionId).Order());
        Assert.All(kit.Groups.Calls, c => Assert.Equal(CleanupStepKit.ClientSid, c.Sid));

        // Senza sessione richiesta (passi 3 e 4): solo i gruppi locali dell'account.
        kit.Groups.Calls.Clear();
        Assert.Equal(ClientSidDecision.Allowed(CleanupStepKit.ClientSid), kit.Guard.ResolveAllowedClientSid("DeleteClientProfile"));
        Assert.Equal([(CleanupStepKit.ClientSid, (int?)null)], kit.Groups.Calls);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void ResolveAllowedClientSid_WithClientSessionRequestedButNone_ChecksWithoutSession()
    {
        using var kit = new CleanupStepKit();

        Assert.Equal(ClientSidDecision.Allowed(CleanupStepKit.ClientSid), kit.Guard.ResolveAllowedClientSid("AwaitFreshClientSession", useClientSession: true));
        Assert.Equal([(CleanupStepKit.ClientSid, (int?)null)], kit.Groups.Calls);
    }
}
