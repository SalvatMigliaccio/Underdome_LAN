using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Server.Hosting;
using Underdome.Server.Persistence;
using Underdome.Server.Tests.Support;
using Underdome.Server.Tls;

namespace Underdome.Server.Tests.Tls;

// Req: SC-13, D-24, NF-09 - l'host vero (Program) e i certificati all'avvio (piano 008, criteri 1, 6, 9).
public sealed class TlsStartupTests
{
    public static TheoryData<string, string, string> RejectedConfigurations => new()
    {
        { "Tls:Mode", "DevelopmentCertificate", "DevelopmentCertificate e' ammesso solo nell'ambiente Development" },
        { "Kestrel:Certificates:Default:Path", "segreto-percorso.pfx", "la sezione Kestrel:Certificates non e' ammessa" },
        { "Kestrel:Endpoints:Https:Certificate:Path", "segreto-percorso.pfx", "il certificato dell'endpoint Https non e' ammesso" },
        { "Tls:SubjectAlternativeNames:0", "non valido!", "voce non valida" },

        // Correzione 3 della revisione del piano 008: le versioni di TLS non si cambiano dalla configurazione.
        { "Kestrel:EndpointDefaults:SslProtocols:0", "Tls11", "Kestrel:EndpointDefaults:SslProtocols non e' ammesso" },
        { "Kestrel:Endpoints:Https:SslProtocols:0", "Tls11", "SslProtocols dell'endpoint Https non e' ammesso" },

        // D-31, D-32: configurazione vera e propria, quindi 1002.
        { "Storage:RestrictAcl", "false", "Storage:RestrictAcl=false e' ammesso solo nell'ambiente Development" },
        { "Tls:SubjectAlternativeNames:0", "192.168.50.1", "fuori dai vincoli della CA" },
    };

    [Theory]
    [MemberData(nameof(RejectedConfigurations))]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-09")]
    public async Task Production_RejectedTlsConfiguration_HostDoesNotStartAndNoCertificateIsGenerated(string key, string value, string expected)
    {
        await using var factory = new UnderdomeServerFactory(Environments.Production)
            .WithSettings(new Dictionary<string, string?> { [key] = value });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.CreateClient());

        var record = Assert.Single(ex.Records);
        Assert.Equal(1002, record.Id.Id);
        Assert.Contains(expected, record.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("segreto-", record.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(factory.DataDirectory, "certs")));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "MN-03")]
    public async Task Production_FirstStart_GeneratesCertificatesInDataDirectory()
    {
        await using var factory = new UnderdomeServerFactory(Environments.Production);
        using var client = factory.CreateClient();

        var certs = Path.Combine(factory.DataDirectory, "certs");
        Assert.True(File.Exists(Path.Combine(certs, ServerCertificateProvider.RootProtectedFileName)));
        Assert.True(File.Exists(Path.Combine(certs, ServerCertificateProvider.ServerProtectedFileName)));
        Assert.True(File.Exists(Path.Combine(certs, ServerCertificateProvider.RootCertificateFileName)));
        Assert.True(File.Exists(Path.Combine(certs, ServerCertificateProvider.RootThumbprintFileName)));
        Assert.Contains(factory.Logs.GetSnapshot(), r => r.Id.Name == "TlsRootGenerated" && r.Level == LogLevel.Warning);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Development_DevelopmentCertificateMode_GeneratesNothing()
    {
        await using var factory = new UnderdomeServerFactory(Environments.Development);
        using var client = factory.CreateClient();

        Assert.False(Directory.Exists(Path.Combine(factory.DataDirectory, "certs")));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Production_CorruptedRootFile_HostDoesNotStartAndFileIsUntouched()
    {
        await using var factory = new UnderdomeServerFactory(Environments.Production);
        var certs = Path.Combine(factory.DataDirectory, "certs");
        DataDirectoryAcl.CreateRestricted(factory.DataDirectory); // D-31: come la crea il server
        Directory.CreateDirectory(certs);
        var rootFile = Path.Combine(certs, ServerCertificateProvider.RootProtectedFileName);
        var garbage = RandomNumberGenerator.GetBytes(512);
        await File.WriteAllBytesAsync(rootFile, garbage, TestContext.Current.CancellationToken);

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.CreateClient());

        // Req: D-30 - EventId proprio (1034) e 1004 di HostRunner con il codice; niente 1002.
        var record = Assert.Single(ex.Records, r => r.Level == LogLevel.Critical);
        Assert.Equal(1034, record.Id.Id);
        Assert.Equal("TlsCertificatesUnusable", record.Id.Name);
        Assert.Contains(ex.Records, r => r.Id.Id == 1004);
        Assert.DoesNotContain(ex.Records, r => r.Id.Id == 1002);
        Assert.Equal(garbage, await File.ReadAllBytesAsync(rootFile, TestContext.Current.CancellationToken));
        Assert.Equal([rootFile], Directory.GetFiles(certs));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task HostRunner_CorruptedServerFile_ReturnsExitCode3()
    {
        using var data = new TempDirectory("tls-exit");
        var logs = new FakeLogCollector();
        var ct = TestContext.Current.CancellationToken;

        // Primo avvio a vuoto: genera i certificati, poi un byte cambia nel file del server.
        using (var provider = new ServerCertificateProvider(
            new TlsOptions { SubjectAlternativeNames = ["127.0.0.1"], PermittedSubnets = ["127.0.0.0/8"], PermittedDnsNames = ["localhost"] },
            data.Combine("certs"),
            new Underdome.Server.Security.DpapiSecretProtector(),
            TimeProvider.System,
            new FakeLogger<ServerCertificateProvider>()))
        {
            provider.GetServerCertificate();
        }

        var serverFile = data.Combine(Path.Combine("certs", ServerCertificateProvider.ServerProtectedFileName));
        var bytes = await File.ReadAllBytesAsync(serverFile, ct);
        bytes[bytes.Length / 2] ^= 0x01;
        await File.WriteAllBytesAsync(serverFile, bytes, ct);

        var app = BuildApp(data.Path, logs, new Dictionary<string, string?> { ["Tls:SubjectAlternativeNames:0"] = "127.0.0.1" });

        var exitCode = await HostRunner.RunAsync(app, ct);

        Assert.Equal(HostExitCodes.InvalidConfiguration, exitCode);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1034 && r.Level == LogLevel.Critical);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1004 && r.Level == LogLevel.Error);
        Assert.DoesNotContain(logs.GetSnapshot(), r => r.Id.Id == 1002 || r.Id.Id == 1000);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(serverFile, ct));
    }

    public static TheoryData<string, string?, string> RejectedWithRealKestrel => new()
    {
        { "Tls:SubjectAlternativeNames:0", null, "Tls:SubjectAlternativeNames vuoto" },
        { "Tls:Mode", "DevelopmentCertificate", "ammesso solo nell'ambiente Development" },
    };

    /// <summary>Con Kestrel vero (non TestServer) <c>WebApplication.Build()</c> crea gia' le opzioni di Kestrel:
    /// una configurazione TLS non valida deve arrivare a <c>HostRunner</c> (codice 3), non far fallire <c>Build()</c>.</summary>
    [Theory]
    [MemberData(nameof(RejectedWithRealKestrel))]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-09")]
    public async Task HostRunner_RealKestrelRejectedTlsConfiguration_ReturnsExitCode3(string key, string? value, string expected)
    {
        using var data = new TempDirectory("tls-exit");
        var logs = new FakeLogCollector();
        var settings = new Dictionary<string, string?>();
        if (value is not null)
        {
            settings["Tls:SubjectAlternativeNames:0"] = "127.0.0.1";
            settings[key] = value;
        }

        var app = BuildApp(data.Path, logs, settings);
        var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

        Assert.Equal(HostExitCodes.InvalidConfiguration, exitCode);
        var record = Assert.Single(logs.GetSnapshot(), r => r.Id.Id == 1002);
        Assert.Contains(expected, record.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(data.Path, "certs")));
    }

    private static WebApplication BuildApp(string dataDirectory, FakeLogCollector logs, IDictionary<string, string?> extra)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Production,
            ContentRootPath = dataDirectory,
        });
        var settings = new Dictionary<string, string?>
        {
            ["Service:Name"] = "UnderdomeServerTest",
            ["Kestrel:Endpoints:Https:Url"] = "https://127.0.0.1:0",
            ["Storage:DataDirectory"] = dataDirectory,
            ["Storage:RestrictAcl"] = "true",
            ["Tls:PermittedSubnets:0"] = "127.0.0.0/8",
            ["Tls:PermittedDnsNames:0"] = "localhost",
            ["Storage:DatabaseFile"] = "db\\underdome.db",
            ["Storage:SeedFile"] = "seed.json",
            ["Backup:LocalDirectory"] = "backups",
        };
        foreach (var (key, value) in extra)
        {
            settings[key] = value;
        }

        builder.Configuration.AddInMemoryCollection(settings);
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new FakeLoggerProvider(logs));
        builder.Services.AddUnderdomeHosting(builder.Configuration);
        builder.Services.AddUnderdomeTls(builder.Configuration);
        builder.Services.AddUnderdomePersistence(builder.Configuration);
        return builder.Build();
    }
}
