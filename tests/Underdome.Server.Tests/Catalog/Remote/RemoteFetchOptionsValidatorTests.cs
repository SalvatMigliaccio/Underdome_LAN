using Underdome.Server.Catalog.Remote;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Catalog.Remote;

// Req: NF-09, D-35 - piano 048, criterio 11: parametri da Catalog:RemoteFetch, valori errati bloccano l'avvio.
public sealed class RemoteFetchOptionsValidatorTests
{
    [Fact]
    [Trait("Req", "NF-09")]
    public void Validate_PlanValues_Succeed()
    {
        Assert.True(new RemoteFetchOptionsValidator().Validate(null, RemoteMediaTestHost.ValidOptions()).Succeeded);
    }

    public static TheoryData<string> InvalidCases => new()
    {
        "ports-empty", "port-zero", "redirects-20", "total-lt-connect", "connect-0", "url-short", "headers-4",
        "cidr", "ua-newline", "ua-empty", "ua-nonascii", "suffix-dot", "suffix-upper", "concurrency-0", "rate-0", "missing",
    };

    [Theory]
    [MemberData(nameof(InvalidCases))]
    [Trait("Req", "NF-09")]
    public void Validate_InvalidValue_Fails(string scenario)
    {
        var o = scenario == "missing" ? new RemoteFetchOptions() : RemoteMediaTestHost.ValidOptions();
        switch (scenario)
        {
            case "ports-empty": o.AllowedPorts = []; break;
            case "port-zero": o.AllowedPorts = [0]; break;
            case "redirects-20": o.MaxRedirects = 20; break;
            case "total-lt-connect": o.ConnectTimeoutSeconds = 10; o.TotalTimeoutSeconds = 5; break;
            case "connect-0": o.ConnectTimeoutSeconds = 0; break;
            case "url-short": o.MaxUrlLength = 10; break;
            case "headers-4": o.MaxResponseHeadersKb = 4; break;
            case "cidr": o.BlockedNetworks = ["not-a-cidr"]; break;
            case "ua-newline": o.UserAgent = "Mozilla/5.0\nX-Evil: 1"; break;
            case "ua-empty": o.UserAgent = ""; break;
            case "ua-nonascii": o.UserAgent = "Mozilla/5.0 é"; break;
            case "suffix-dot": o.BlockedHostSuffixes = [".lan"]; break;
            case "suffix-upper": o.AllowedHostSuffixes = ["Steamstatic.com"]; break;
            case "concurrency-0": o.MaxConcurrentFetches = 0; break;
            case "rate-0": o.RateLimit = new RemoteFetchRateLimitOptions { PermitLimit = 0, WindowSeconds = 60 }; break;
        }

        Assert.True(new RemoteFetchOptionsValidator().Validate(null, o).Failed, scenario);
    }

    [Theory]
    [InlineData("Catalog:RemoteFetch:MaxRedirects", "20")]
    [InlineData("Catalog:RemoteFetch:AllowedPorts:0", "0")]
    [InlineData("Catalog:RemoteFetch:BlockedNetworks:0", "not-a-cidr")]
    [Trait("Req", "NF-09")]
    public async Task Startup_InvalidRemoteFetchConfiguration_IsRefusedWithExitCode3(string key, string value)
    {
        await using var factory = new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?> { [key] = value });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.Services);

        // 1002 = InvalidConfiguration: HostRunner esce con codice 3 (piano 007).
        var record = Assert.Single(ex.Records);
        Assert.Equal(1002, record.Id.Id);
        Assert.Contains("Catalog:RemoteFetch", record.Message, StringComparison.Ordinal);
    }
}
