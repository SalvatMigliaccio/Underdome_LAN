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

// Req: D-24 - avviso CertificateExpiring quando il certificato del server scade entro RenewBeforeDays (piano 008, par. 5.2).
public sealed class CertificateExpiryMonitorTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 10, 9, 30, 0, TimeSpan.Zero);
    private readonly TempDirectory _directory = new("expiry");
    private readonly ManualTimeProvider _time = new(Start);
    private readonly FakeLogCollector _logs = new();
    private readonly RecordingAlertWriter _alerts = new();
    private readonly TlsOptions _options = new() { SubjectAlternativeNames = ["127.0.0.1"] };
    private readonly ServerCertificateProvider _provider;
    private readonly ServiceProvider _services;
    private readonly CertificateExpiryMonitor _monitor;

    public CertificateExpiryMonitorTests()
    {
        _provider = new ServerCertificateProvider(_options, _directory.Path, new DpapiSecretProtector(), _time, new FakeLogger<ServerCertificateProvider>());
        _services = new ServiceCollection().AddScoped<IAlertWriter>(_ => _alerts).BuildServiceProvider();
        _monitor = new CertificateExpiryMonitor(
            MsOptions.Create(_options),
            _provider,
            _services.GetRequiredService<IServiceScopeFactory>(),
            _time,
            new FakeLogger<CertificateExpiryMonitor>(_logs));
    }

    private DateTimeOffset NotAfter => new(_provider.GetServerCertificate().NotAfter.ToUniversalTime(), TimeSpan.Zero);

    [Fact]
    [Trait("Req", "D-24")]
    public async Task Check_FreshCertificate_NoWarningNoAlert()
    {
        _ = NotAfter;

        Assert.False(await _monitor.CheckAsync(TestContext.Current.CancellationToken));
        Assert.Empty(_alerts.Raised);
        Assert.DoesNotContain(_logs.GetSnapshot(), r => r.Level >= LogLevel.Warning);
    }

    [Fact]
    [Trait("Req", "D-24")]
    public async Task Check_CertificateExpiringWithinRenewBeforeDays_LogsWarningAndRaisesAlert()
    {
        _time.SetUtcNow(NotAfter - TimeSpan.FromDays(30));

        Assert.True(await _monitor.CheckAsync(TestContext.Current.CancellationToken));

        Assert.Equal([AlertType.CertificateExpiring], _alerts.Raised);
        var warning = Assert.Single(_logs.GetSnapshot(), r => r.Id.Name == "TlsServerCertificateExpiring");
        Assert.Equal(LogLevel.Warning, warning.Level);
    }

    public void Dispose()
    {
        _monitor.Dispose();
        _services.Dispose();
        _provider.Dispose();
        _directory.Dispose();
    }

    private sealed class RecordingAlertWriter : IAlertWriter
    {
        public List<AlertType> Raised { get; } = [];

        public Task<Guid> RaiseAsync(AlertType type, Guid? stationId = null, Guid? sessionId = null, object? details = null, CancellationToken cancellationToken = default)
        {
            Raised.Add(type);
            return Task.FromResult(Guid.NewGuid());
        }
    }
}
