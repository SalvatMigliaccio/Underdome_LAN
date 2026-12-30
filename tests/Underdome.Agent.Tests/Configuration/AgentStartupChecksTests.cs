using System.Security.Principal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Agent.Cleanup;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Identity;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Configuration;

// Req: SC-01 - piano 077, par. 5.2, criterio 5: gruppi dell'utente cliente all'avvio dell'agente (ClientAccountStartupCheck, primo
// passo di AgentStartupChecks). Amministratore o gruppo vietato = codice 3 con Critical; fuori dal gruppo richiesto = Warning.
public sealed class AgentStartupChecksTests
{
    private static readonly SecurityIdentifier Client = new("S-1-5-21-1-2-3-1001");

    private static (ClientAccountStartupCheck Check, FakeClientGroupMembership Groups, FakeWtsSessions Wts, FakeLogger<ClientAccountStartupCheck> Logger) Create(
        AgentSessionMode mode = AgentSessionMode.Wts,
        SecurityIdentifier? sid = null,
        bool resolves = true)
    {
        var groups = new FakeClientGroupMembership();
        var wts = new FakeWtsSessions();
        var logger = new FakeLogger<ClientAccountStartupCheck>();
        var options = AgentUnit.Options(o =>
        {
            o.SessionMode = mode;
            o.ClientUserName = "Cliente";
        });
        var check = new ClientAccountStartupCheck(options, new FakeAccounts(resolves ? sid ?? Client : null), groups, wts, logger);
        return (check, groups, wts, logger);
    }

    [Theory]
    [Trait("Req", "SC-01")]
    [InlineData(1, "administrator")] // Administrator
    [InlineData(2, "forbidden-group")] // ForbiddenGroup
    public void Wts_AdministratorOrForbidden_ExitCode3WithCritical(int result, string reason)
    {
        var (check, groups, _, logger) = Create();
        groups.Result = (_, _) => (ClientGroupCheck)result;

        var ex = Assert.Throws<AgentStartupException>(check.Run);

        Assert.Equal(3, ex.ExitCode);
        var record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Critical, record.Level);
        Assert.Equal(1015, record.Id.Id);
        Assert.Contains(reason, record.Message, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "SC-01")]
    [InlineData(3)] // NotInRequiredGroup (prima del 072, Q130 = A)
    [InlineData(4)] // Unknown
    public void Wts_NotInRequiredOrUnknown_StartsWithWarning(int result)
    {
        var (check, groups, _, logger) = Create();
        groups.Result = (_, _) => (ClientGroupCheck)result;

        check.Run();

        var record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Warning, record.Level);
        Assert.Equal(1016, record.Id.Id);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Wts_Allowed_NoLog()
    {
        var (check, groups, _, logger) = Create();

        check.Run();

        Assert.Equal([(Client, (int?)null)], groups.Calls);
        Assert.Empty(logger.Collector.GetSnapshot());
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Wts_ExistingClientSession_UsesItsToken()
    {
        var (check, groups, wts, _) = Create();
        wts.Add(2, "Cliente", WtsSessionState.Active);
        wts.Add(3, "Admin", WtsSessionState.Active);
        groups.Result = (_, session) => session == 2 ? ClientGroupCheck.Administrator : ClientGroupCheck.Allowed;

        var ex = Assert.Throws<AgentStartupException>(check.Run);

        Assert.Equal(3, ex.ExitCode);
        Assert.Equal([(Client, (int?)2)], groups.Calls);
    }

    [Fact]
    [Trait("Req", "Q70")]
    public void CurrentUser_NoCheck()
    {
        var (check, groups, _, logger) = Create(AgentSessionMode.CurrentUser);
        groups.Result = (_, _) => ClientGroupCheck.Administrator;

        check.Run();

        Assert.Empty(groups.Calls);
        Assert.Empty(logger.Collector.GetSnapshot());
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Wts_ClientUserNotResolved_NoCheck()
    {
        var (check, groups, _, _) = Create(resolves: false);
        groups.Result = (_, _) => ClientGroupCheck.Administrator;

        check.Run();

        Assert.Empty(groups.Calls);
    }
}
