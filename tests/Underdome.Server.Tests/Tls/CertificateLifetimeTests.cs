using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Security;
using Underdome.Server.Tests.Support;
using Underdome.Server.Tls;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Underdome.Server.Tests.Tls;

// Req: D-24, SC-13 - correzioni 4 e 5 della revisione del piano 008: avviso sulla scadenza della CA, nessun
// rinnovo del server solo perche' la CA e' vicina alla scadenza, chiave privata della CA non tenuta in memoria.
public sealed class CertificateLifetimeTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 10, 9, 30, 0, TimeSpan.Zero);
    private readonly TempDirectory _directory = new("lifetime");
    private readonly ManualTimeProvider _time = new(Start);
    private readonly FakeLogCollector _logs = new();
    private readonly List<object?> _alertDetails = [];
    private readonly List<AlertType> _alerts = [];
    private readonly ServiceProvider _services;

    public CertificateLifetimeTests()
    {
        _services = new ServiceCollection()
            .AddScoped<IAlertWriter>(_ => new RecordingAlertWriter(_alerts, _alertDetails))
            .BuildServiceProvider();
    }

    private static TlsOptions Options(int rootValidityDays) => new()
    {
        SubjectAlternativeNames = ["127.0.0.1"],
        PermittedSubnets = ["127.0.0.0/8"],
        PermittedDnsNames = ["localhost"],
        RootValidityDays = rootValidityDays,
        ServerValidityDays = 825,
        RenewBeforeDays = 60,
        RootExpiryWarningDays = 365,
    };

    private ServerCertificateProvider Provider(TlsOptions options)
        => new(options, _directory.Path, new DpapiSecretProtector(), _time, new FakeLogger<ServerCertificateProvider>(_logs));

    [Fact]
    [Trait("Req", "SC-13")]
    public void AfterLoad_RootCertificateInMemoryHasNoPrivateKey()
    {
        using (var first = Provider(Options(3650)))
        {
            Assert.False(first.GetRootCertificate().HasPrivateKey, "dopo la generazione");
            Assert.True(first.GetServerCertificate().HasPrivateKey);
        }

        using var second = Provider(Options(3650));
        Assert.False(second.GetRootCertificate().HasPrivateKey, "dopo il caricamento dal file");
        Assert.True(second.GetServerCertificate().HasPrivateKey);
    }

    [Fact]
    [Trait("Req", "D-24")]
    public void Restart_ServerAlreadyClippedToRootExpiry_IsNotRenewedAgain()
    {
        var options = Options(850);
        using (var first = Provider(options))
        {
            first.GetServerCertificate();
        }

        // A 25 giorni dalla scadenza del server: rinnovo, ma il nuovo certificato si ferma alla scadenza della CA.
        _time.SetUtcNow(Start.AddDays(800));
        string clipped;
        DateTime rootNotAfter;
        using (var renewed = Provider(options))
        {
            clipped = CertificateFactory.Sha256Thumbprint(renewed.GetServerCertificate());
            rootNotAfter = renewed.GetRootCertificate().NotAfter;
            Assert.Equal(rootNotAfter, renewed.GetServerCertificate().NotAfter);
        }

        Assert.Single(_logs.GetSnapshot(), r => r.Id.Name == "TlsServerCertificateRenewed");

        // Riavvii successivi: nessun nuovo rinnovo (il certificato scadrebbe comunque con la CA).
        _time.SetUtcNow(Start.AddDays(820));
        using var again = Provider(options);

        Assert.Equal(clipped, CertificateFactory.Sha256Thumbprint(again.GetServerCertificate()));
        Assert.Single(_logs.GetSnapshot(), r => r.Id.Name == "TlsServerCertificateRenewed");
    }

    [Fact]
    [Trait("Req", "D-24")]
    public async Task Check_RootExpiringWithinWarningDays_LogsWarning1040AndRaisesAlert()
    {
        var options = Options(1000);
        using var provider = Provider(options);
        using var monitor = Monitor(provider, options);
        provider.GetServerCertificate();

        Assert.False(await monitor.CheckAsync(TestContext.Current.CancellationToken));

        _time.SetUtcNow(Start.AddDays(700));
        Assert.True(await monitor.CheckAsync(TestContext.Current.CancellationToken));

        Assert.Equal([AlertType.CertificateExpiring], _alerts);
        var warning = Assert.Single(_logs.GetSnapshot(), r => r.Id.Id == 1040);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Equal("TlsRootExpiring", warning.Id.Name);
        Assert.DoesNotContain(_logs.GetSnapshot(), r => r.Id.Id == 1035);
        Assert.Contains("root", _alertDetails.Single()!.ToString()!, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "D-24")]
    public async Task Check_ServerClippedToRoot_OnlyRootWarningNoServerWarning()
    {
        var options = Options(850);
        using (var first = Provider(options))
        {
            first.GetServerCertificate();
        }

        _time.SetUtcNow(Start.AddDays(800));
        using var provider = Provider(options);
        using var monitor = Monitor(provider, options);
        provider.GetServerCertificate();

        Assert.True(await monitor.CheckAsync(TestContext.Current.CancellationToken));

        Assert.Single(_logs.GetSnapshot(), r => r.Id.Id == 1040);
        Assert.DoesNotContain(_logs.GetSnapshot(), r => r.Id.Id == 1035);
        Assert.Single(_alerts);
    }

    private CertificateExpiryMonitor Monitor(ServerCertificateProvider provider, TlsOptions options)
        => new(
            MsOptions.Create(options),
            provider,
            _services.GetRequiredService<IServiceScopeFactory>(),
            _time,
            new FakeLogger<CertificateExpiryMonitor>(_logs));

    public void Dispose()
    {
        _services.Dispose();
        _directory.Dispose();
    }

    private sealed class RecordingAlertWriter(List<AlertType> raised, List<object?> sink) : IAlertWriter
    {
        public Task<Guid> RaiseAsync(AlertType type, Guid? stationId = null, Guid? sessionId = null, object? details = null, CancellationToken cancellationToken = default)
        {
            raised.Add(type);
            sink.Add(details);
            return Task.FromResult(Guid.NewGuid());
        }
    }
}
