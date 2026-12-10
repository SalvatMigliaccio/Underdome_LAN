using System.Net.Http.Headers;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Hosting;

// Req: SC-13, regola 5 di CLAUDE.md - l'intestazione Authorization non finisce mai nei log (piano 007, criterio 10).
public sealed class LogSecretsTests
{
    [Fact]
    [Trait("Req", "SC-13")]
    public async Task GetHealth_WithAuthorizationHeader_NoLogContainsTheSecret()
    {
        await using var factory = new UnderdomeServerFactory()
            .WithSettings(new Dictionary<string, string?> { ["Logging:LogLevel:Default"] = "Trace" });
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "segreto-di-prova");

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative), TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();

        var records = factory.Logs.GetSnapshot();
        Assert.NotEmpty(records); // con Trace l'host registra comunque qualcosa: il controllo non e' vuoto
        Assert.DoesNotContain(records, r =>
            r.Message.Contains("segreto-di-prova", StringComparison.Ordinal)
            || (r.Exception?.ToString().Contains("segreto-di-prova", StringComparison.Ordinal) ?? false)
            || (r.StructuredState?.Any(kv => kv.Value?.Contains("segreto-di-prova", StringComparison.Ordinal) ?? false) ?? false));
    }
}
