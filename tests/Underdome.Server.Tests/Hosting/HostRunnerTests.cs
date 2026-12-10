using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Server.Hosting;

namespace Underdome.Server.Tests.Hosting;

// Req: SV-05, SC-13 - codici di uscita dell'host con Kestrel vero su 127.0.0.1 (piano 007, par. 5.5, criterio 8).
// Le porte sono scelte dal sistema (porta 0): nessuna porta fissa nei test.
public sealed class HostRunnerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "underdome-tests", "runner-" + Guid.NewGuid().ToString("N"));
    private readonly FakeLogCollector _logs = new();
    private readonly X509Certificate2 _certificate = CreateCertificate();

    public void Dispose()
    {
        _certificate.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    [Trait("Req", "SV-05")]
    public async Task RunAsync_PortInUse_Returns2AndLogsCritical1001()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var app = BuildApp($"https://127.0.0.1:{port}");

        var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

        Assert.Equal(HostExitCodes.PortInUse, exitCode);
        var record = Assert.Single(_logs.GetSnapshot(), r => r.Id.Id == 1001);
        Assert.Equal(LogLevel.Critical, record.Level);
        Assert.Equal("PortInUse", record.Id.Name);
        Assert.Contains($"https://127.0.0.1:{port}", record.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task RunAsync_HttpEndpoint_Returns3AndLogsCritical1002()
    {
        var app = BuildApp("http://127.0.0.1:0");

        var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

        Assert.Equal(HostExitCodes.InvalidConfiguration, exitCode);
        var record = Assert.Single(_logs.GetSnapshot(), r => r.Id.Id == 1002);
        Assert.Equal(LogLevel.Critical, record.Level);
        Assert.Contains("SC-13: endpoint HTTP non ammesso: Https", record.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task RunAsync_HttpListenAddedInCode_StopsWithCode3AndLogsCritical1003()
    {
        // Seconda linea di difesa: un endpoint HTTP aperto dal codice sfugge alle regole sulla configurazione.
        var app = BuildApp("https://127.0.0.1:0", configure: b => b.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0)));

        var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

        Assert.Equal(HostExitCodes.InvalidConfiguration, exitCode);
        var record = Assert.Single(_logs.GetSnapshot(), r => r.Id.Id == 1003);
        Assert.Equal(LogLevel.Critical, record.Level);
        Assert.Contains("http://127.0.0.1:", record.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SV-01")]
    public async Task RunAsync_NormalShutdown_Returns0()
    {
        var app = BuildApp("https://127.0.0.1:0");
        app.Lifetime.ApplicationStarted.Register(app.Lifetime.StopApplication);

        var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

        Assert.Equal(HostExitCodes.Success, exitCode);
        Assert.DoesNotContain(_logs.GetSnapshot(), r => r.Level == LogLevel.Critical);
    }

    [Fact]
    [Trait("Req", "SV-01")]
    public async Task RunAsync_UnhandledStartupError_Returns1AndLogsCritical1000()
    {
        var app = BuildApp("https://127.0.0.1:0", configure: b => b.Services.AddHostedService<ThrowingService>());

        var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

        Assert.Equal(HostExitCodes.Crashed, exitCode);
        var record = Assert.Single(_logs.GetSnapshot(), r => r.Id.Id == 1000);
        Assert.Equal(LogLevel.Critical, record.Level);
    }

    [Fact]
    [Trait("Req", "D-30")]
    [Trait("Req", "SV-01")]
    public async Task RunAsync_ComponentSetsExitCodeAndThrows_ReturnsThatCodeWithout1002Or1000()
    {
        // D-30: chi rileva l'errore imposta il codice e scrive il proprio evento; HostRunner lo rispetta.
        var app = BuildApp("https://127.0.0.1:0", configure: b => b.Services.AddHostedService<AbortingService>());

        var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

        Assert.Equal(HostExitCodes.InvalidConfiguration, exitCode);
        var record = Assert.Single(_logs.GetSnapshot(), r => r.Id.Id == 1004);
        Assert.Equal(LogLevel.Error, record.Level);
        Assert.Equal("StartupAborted", record.Id.Name);
        Assert.DoesNotContain(_logs.GetSnapshot(), r => r.Id.Id is 1000 or 1002);
    }

    private WebApplication BuildApp(string url, Action<WebApplicationBuilder>? configure = null)
    {
        Directory.CreateDirectory(_root);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Production,
            ContentRootPath = _root,
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Service:Name"] = "UnderdomeServerTest",
            ["Kestrel:Endpoints:Https:Url"] = url,
            ["Storage:DataDirectory"] = Path.Combine(_root, "data"),
            ["Storage:RestrictAcl"] = "true",
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new FakeLoggerProvider(_logs));
        builder.WebHost.ConfigureKestrel(k => k.ConfigureHttpsDefaults(h => h.ServerCertificate = _certificate));
        builder.Services.AddUnderdomeHosting(builder.Configuration);
        configure?.Invoke(builder);

        var app = builder.Build();
        app.MapUnderdomeHealth();
        return app;
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
    }

    private sealed class AbortingService(HostExitState exitState) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            exitState.Fail(HostExitCodes.InvalidConfiguration);
            throw new StartupAbortedException("errore di prova rilevato dal componente");
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class ThrowingService : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("errore di prova");

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
