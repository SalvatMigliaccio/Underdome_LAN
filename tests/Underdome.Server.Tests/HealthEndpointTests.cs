using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Underdome.Server.Tests;

// Req: D-03 - l'host del server parte ed espone solo GET /health (Q09).
// Non copre SV-01 (esecuzione come servizio di Windows), che si verifica sul tablet in M2.
public sealed class HealthEndpointTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public HealthEndpointTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    [Fact]
    [Trait("Req", "D-03")]
    public async Task GetHealth_WhenHostStarts_Returns200Ok()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative), TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", body);
    }
}
