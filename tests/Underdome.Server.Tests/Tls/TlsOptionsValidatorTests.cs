using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Underdome.Server.Tls;

namespace Underdome.Server.Tests.Tls;

// Req: SC-13, D-24, D-32, NF-09 - opzioni Tls validate all'avvio (piano 008, par. 5.2, criterio 9).
public sealed class TlsOptionsValidatorTests
{
    public static TheoryData<string, string, TlsOptions, string?> Cases => new()
    {
        { "valido", Environments.Production, Constrained(["192.168.1.10", "tablet-sala"]), null },
        { "SAN vuoti", Environments.Production, Constrained([]), "Tls:SubjectAlternativeNames vuoto" },
        { "SAN non valido", Environments.Production, Constrained(["tablet sala!"]), "voce non valida" },
        { "IPv6", Environments.Production, Constrained(["fe80::1"], subnets: ["192.168.1.0/24", "fe80::/64"]), null },
        {
            "sviluppo in Production", Environments.Production,
            new TlsOptions { Mode = TlsMode.DevelopmentCertificate }, "DevelopmentCertificate e' ammesso solo nell'ambiente Development"
        },
        {
            "sviluppo in Staging", Environments.Staging,
            new TlsOptions { Mode = TlsMode.DevelopmentCertificate }, "DevelopmentCertificate e' ammesso solo nell'ambiente Development"
        },
        { "sviluppo in Development", Environments.Development, new TlsOptions { Mode = TlsMode.DevelopmentCertificate }, null },
        {
            "rinnovo oltre la validita'", Environments.Production,
            With(Constrained(["tablet-sala"]), o => { o.ServerValidityDays = 30; o.RenewBeforeDays = 30; }), "RenewBeforeDays"
        },
        {
            "server oltre la CA", Environments.Production,
            With(Constrained(["tablet-sala"]), o => { o.RootValidityDays = 100; o.RootExpiryWarningDays = 30; }), "non puo' superare Tls:RootValidityDays"
        },

        // Req: D-32 - vincoli di nome della CA.
        { "vincoli mancanti in Production", Environments.Production, new TlsOptions { SubjectAlternativeNames = ["192.168.1.10"] }, "Tls:PermittedSubnets e Tls:PermittedDnsNames sono obbligatori" },
        { "solo subnet in Production", Environments.Production, Constrained(["192.168.1.10"], dnsNames: []), "sono obbligatori" },
        { "solo nomi in Production", Environments.Production, Constrained(["tablet-sala"], subnets: []), "sono obbligatori" },
        { "vincoli facoltativi in Development", Environments.Development, new TlsOptions { SubjectAlternativeNames = ["192.168.1.10"] }, null },
        { "IP fuori dalla subnet", Environments.Production, Constrained(["192.168.2.10"]), "'192.168.2.10', fuori dai vincoli della CA" },
        { "nome fuori dai vincoli", Environments.Production, Constrained(["altro-pc"]), "'altro-pc', fuori dai vincoli della CA" },
        { "sottodominio ammesso", Environments.Production, Constrained(["tablet.sala.lan"], dnsNames: ["sala.lan"]), null },
        { "falso sottodominio", Environments.Production, Constrained(["tabletsala.lan"], dnsNames: ["sala.lan"]), "fuori dai vincoli della CA" },
        { "fuori vincolo anche in Development", Environments.Development, Constrained(["10.0.0.1"]), "fuori dai vincoli della CA" },
        { "subnet con bit dell'host", Environments.Production, Constrained(["192.168.1.10"], subnets: ["192.168.1.10/24"]), "Tls:PermittedSubnets contiene una voce non valida" },
        { "subnet senza prefisso", Environments.Production, Constrained(["192.168.1.10"], subnets: ["192.168.1.0"]), "Tls:PermittedSubnets contiene una voce non valida" },
        { "nome di vincolo non valido", Environments.Production, Constrained(["192.168.1.10"], dnsNames: ["tablet sala"]), "Tls:PermittedDnsNames contiene una voce non valida" },
        { "avviso CA oltre la validita'", Environments.Production, With(Constrained(["tablet-sala"]), o => o.RootExpiryWarningDays = 3650), "RootExpiryWarningDays" },
    };

    private static TlsOptions Constrained(string[] sans, string[]? subnets = null, string[]? dnsNames = null) => new()
    {
        SubjectAlternativeNames = sans,
        PermittedSubnets = subnets ?? ["192.168.1.0/24"],
        PermittedDnsNames = dnsNames ?? ["tablet-sala"],
    };

    private static TlsOptions With(TlsOptions options, Action<TlsOptions> change)
    {
        change(options);
        return options;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    [Trait("Req", "SC-13")]
    [Trait("Req", "D-24")]
    public void Validate_Options_ReturnsExpectedResult(string scenario, string environment, TlsOptions options, string? expected)
    {
        var validator = new TlsOptionsValidator(new Environment(environment));

        var result = validator.Validate(null, options);

        if (expected is null)
        {
            Assert.True(result.Succeeded, $"{scenario}: {result.FailureMessage}");
        }
        else
        {
            Assert.True(result.Failed, scenario);
            Assert.Contains(expected, result.FailureMessage, StringComparison.Ordinal);
            Assert.StartsWith("SC-13", result.Failures!.First(), StringComparison.Ordinal);
        }
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Underdome.Server";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
