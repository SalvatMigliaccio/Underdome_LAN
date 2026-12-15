using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Agent.Power;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Power;

// Req: WL-05 - piano 045, criterio 7 e par. 5.3: l'API reale di spegnimento si registra solo con SessionMode = Wts.
public sealed class PowerRegistrationTests
{
    [Theory]
    [Trait("Req", "WL-05")]
    [InlineData("CurrentUser", typeof(SimulatedPowerApi))]
    [InlineData("Wts", typeof(WindowsPowerApi))]
    public void PowerApi_RealOnlyInWts(string mode, Type expected)
    {
        using var temp = new TempDirectory("agent-power-di");
        using var host = AgentTestHost.Build(
            AgentTestHost.BaseSettings(temp.Path, mode),
            mode == "CurrentUser" ? Environments.Development : Environments.Production,
            new FakeLogCollector(),
            runtime: true);

        // Solo la risoluzione: nessuna chiamata all'API.
        Assert.IsType(expected, host.Services.GetRequiredService<IPowerApi>());
    }
}
