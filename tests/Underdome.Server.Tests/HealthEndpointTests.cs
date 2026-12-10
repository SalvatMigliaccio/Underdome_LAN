using System.Net;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests;

// Req: D-03, D-25, SC-13 - con un solo endpoint https:// l'host parte ed espone GET /health (piano 007, criterio 4).
// Non copre SV-01 (esecuzione come servizio di Windows), che si verifica sul tablet.
public sealed class HealthEndpointTests
{
    [Fact]
    [Trait("Req", "D-03")]
    [Trait("Req", "D-25")]
    public async Task GetHealth_WhenHostStarts_Returns200Ok()
    {
        await using var factory = new UnderdomeServerFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative), TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", body);
    }

    [Fact]
    [Trait("Req", "D-25")]
    [Trait("Req", "SC-13")]
    public async Task GetHealth_ProductionWithSingleHttpsEndpoint_Returns200Ok()
    {
        await using var factory = new UnderdomeServerFactory("Production");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative), TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", body);
    }
}
