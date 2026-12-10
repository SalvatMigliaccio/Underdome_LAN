using Microsoft.Extensions.Configuration;
using Underdome.Server.Hosting;

namespace Underdome.Server.Tests.Hosting;

// Req: SC-13, D-24 - regole "solo HTTPS" sulla configurazione (piano 007, par. 5.2, criteri 1-3).
public sealed class TransportSecurityRulesTests
{
    public static TheoryData<string, string[], string[]> Cases => new()
    {
        { "solo https", ["Kestrel:Endpoints:Https:Url=https://localhost:5443"], [] },
        { "solo http", ["Kestrel:Endpoints:Http:Url=http://localhost:5000"], ["SC-13: endpoint HTTP non ammesso: Http"] },
        {
            "https + http",
            ["Kestrel:Endpoints:Https:Url=https://localhost:5443", "Kestrel:Endpoints:Plain:Url=http://0.0.0.0:5000"],
            ["SC-13: endpoint HTTP non ammesso: Plain"]
        },
        { "nessun endpoint", [], ["SC-13: nessun endpoint HTTPS configurato"] },
        { "Url vuoto", ["Kestrel:Endpoints:Https:Url="], ["SC-13: nessun endpoint HTTPS configurato"] },
        {
            "urls https",
            ["Kestrel:Endpoints:Https:Url=https://localhost:5443", "urls=https://*:5443"],
            ["SC-13: endpoint fuori da Kestrel:Endpoints non ammessi (chiave urls)"]
        },
        {
            "http_ports",
            ["Kestrel:Endpoints:Https:Url=https://localhost:5443", "http_ports=80"],
            ["SC-13: endpoint fuori da Kestrel:Endpoints non ammessi (chiave http_ports)"]
        },
        {
            "https_ports",
            ["Kestrel:Endpoints:Https:Url=https://localhost:5443", "https_ports=443"],
            ["SC-13: endpoint fuori da Kestrel:Endpoints non ammessi (chiave https_ports)"]
        },
        { "HTTP maiuscolo", ["Kestrel:Endpoints:Loud:Url=HTTP://localhost:5000"], ["SC-13: endpoint HTTP non ammesso: Loud"] },
        { "HTTPS maiuscolo", ["Kestrel:Endpoints:Loud:Url=HTTPS://localhost:5443"], [] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    [Trait("Req", "SC-13")]
    public void Validate_Configuration_ReturnsExpectedErrors(string scenario, string[] settings, string[] expected)
    {
        var configuration = Build(settings);

        var errors = TransportSecurityRules.Validate(configuration);

        Assert.True(expected.SequenceEqual(errors), $"{scenario}: atteso [{string.Join("; ", expected)}], ottenuto [{string.Join("; ", errors)}]");
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void Validate_HttpEndpointWithCertificatePassword_DoesNotLeakPassword()
    {
        var configuration = Build(
        [
            "Kestrel:Endpoints:Http:Url=http://localhost:5000",
            "Kestrel:Endpoints:Http:Certificate:Path=c:/x.pfx",
            "Kestrel:Endpoints:Http:Certificate:Password=segreto-cert",
        ]);

        var errors = TransportSecurityRules.Validate(configuration);

        Assert.NotEmpty(errors);
        Assert.DoesNotContain(errors, e => e.Contains("segreto-cert", StringComparison.Ordinal) || e.Contains("x.pfx", StringComparison.Ordinal));
    }

    private static IConfiguration Build(IEnumerable<string> settings)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s =>
            {
                var i = s.IndexOf('=', StringComparison.Ordinal);
                return new KeyValuePair<string, string?>(s[..i], s[(i + 1)..]);
            }))
            .Build();
}
