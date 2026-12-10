using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Hosting;

// Req: SC-13, D-24 - l'host vero (Program) rifiuta di partire senza HTTPS o con HTTP, in ogni ambiente
// (piano 007, criteri 1-3). HostRunner traduce l'OptionsValidationException in log Critical 1002 e codice 3;
// UnderdomeServerFactory la rende un'eccezione di avvio.
public sealed class TransportSecurityStartupTests
{
    public static TheoryData<string, string, string?, string> Cases
    {
        get
        {
            var data = new TheoryData<string, string, string?, string>();
            foreach (var environment in new[] { Environments.Development, Environments.Production })
            {
                // Endpoint HTTP in piu' di quello HTTPS dei file.
                data.Add(environment, "Kestrel:Endpoints:Http:Url", "http://localhost:5000", "SC-13: endpoint HTTP non ammesso: Http");
                // L'unico endpoint dei file diventa HTTP.
                data.Add(environment, "Kestrel:Endpoints:Https:Url", "http://localhost:5443", "SC-13: endpoint HTTP non ammesso: Https");
                // Nessun endpoint.
                data.Add(environment, "Kestrel:Endpoints:Https:Url", string.Empty, "SC-13: nessun endpoint HTTPS configurato");
                // Endpoint fuori da Kestrel:Endpoints, anche se https.
                data.Add(environment, "urls", "https://*:5443", "chiave urls");
                data.Add(environment, "http_ports", "80", "chiave http_ports");
                data.Add(environment, "https_ports", "443", "chiave https_ports");
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    [Trait("Req", "SC-13")]
    [Trait("Req", "D-24")]
    public async Task CreateClient_InsecureConfiguration_HostDoesNotStart(string environment, string key, string? value, string expected)
    {
        await using var factory = new UnderdomeServerFactory(environment)
            .WithSettings(new Dictionary<string, string?> { [key] = value });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.CreateClient());

        var record = Assert.Single(ex.Records);
        Assert.Equal(LogLevel.Critical, record.Level);
        Assert.Equal(1002, record.Id.Id);
        Assert.Contains("SC-13", record.Message, StringComparison.Ordinal);
        Assert.Contains(expected, record.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    [Trait("Req", "SC-13")]
    public async Task CreateClient_InsecureConfiguration_DoesNotLogCertificateSection(string environment)
    {
        await using var factory = new UnderdomeServerFactory(environment)
            .WithSettings(new Dictionary<string, string?>
            {
                ["Logging:LogLevel:Default"] = "Trace",
                ["Kestrel:Endpoints:Https:Url"] = "http://localhost:5443",
                ["Kestrel:Endpoints:Https:Certificate:Path"] = "segreto-percorso.pfx",
                ["Kestrel:Endpoints:Https:Certificate:Password"] = "segreto-password",
            });

        Assert.Throws<HostStartupFailedException>(() => factory.CreateClient());

        Assert.DoesNotContain(factory.Logs.GetSnapshot(), r =>
            r.Message.Contains("segreto-", StringComparison.Ordinal)
            || (r.Exception?.ToString().Contains("segreto-", StringComparison.Ordinal) ?? false));
    }
}
