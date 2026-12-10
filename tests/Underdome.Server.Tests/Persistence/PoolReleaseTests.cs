using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Server.Hosting;
using Underdome.Server.Persistence;

namespace Underdome.Server.Tests.Persistence;

// Req: SV-02, SV-05, D-30 - avvio fallito dopo l'inizializzazione del database (porta occupata): il pool di
// SQLite si svuota quando HostRunner libera l'host, nessun file del database resta aperto (problema del piano 009).
public sealed class PoolReleaseTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "underdome-tests", "pool-" + Guid.NewGuid().ToString("N"));
    private readonly X509Certificate2 _certificate = CreateCertificate();

    [Fact]
    [Trait("Req", "SV-02")]
    [Trait("Req", "SV-05")]
    public async Task PortInUseAfterDatabaseInitialized_ReleasesDatabaseFilesAndFolderIsDeletable()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var logs = new FakeLogCollector();
        var app = BuildApp($"https://127.0.0.1:{port}", logs);

        var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

        Assert.Equal(HostExitCodes.PortInUse, exitCode);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Name == "DatabaseReady");

        // Il database era aperto (WAL): ora il file si apre in modo esclusivo e la cartella si cancella.
        var databaseFile = Path.Combine(_root, "db", "underdome.db");
        Assert.True(File.Exists(databaseFile));
        using (File.Open(databaseFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
        }

        Directory.Delete(_root, recursive: true);
        Assert.False(Directory.Exists(_root));
    }

    private WebApplication BuildApp(string url, FakeLogCollector logs)
    {
        // D-31: la cartella dei dati di Production nasce con l'ACL ristretta (la crea il server).
        Directory.CreateDirectory(Path.GetDirectoryName(_root)!);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Production,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Service:Name"] = "UnderdomeServerTest",
            ["Kestrel:Endpoints:Https:Url"] = url,
            ["Storage:DataDirectory"] = _root,
            ["Storage:RestrictAcl"] = "true",
            ["Storage:DatabaseFile"] = "db\\underdome.db",
            ["Storage:SeedFile"] = "seed.json",
            ["Backup:LocalDirectory"] = "backups",
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new FakeLoggerProvider(logs));
        builder.WebHost.ConfigureKestrel(k => k.ConfigureHttpsDefaults(h => h.ServerCertificate = _certificate));
        builder.Services.AddUnderdomeHosting(builder.Configuration);
        builder.Services.AddUnderdomePersistence(builder.Configuration);
        return builder.Build();
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
    }

    public void Dispose()
    {
        _certificate.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
