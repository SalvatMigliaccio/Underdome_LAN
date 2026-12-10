using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Server.Hosting;
using Underdome.Server.Persistence;
using Underdome.Server.Security;
using Underdome.Server.Tests.Support;
using Underdome.Server.Tls;

namespace Underdome.Server.Tests.Tls;

// Test aggiunti da qa-engineer (giro di correzioni piani 007, 008, 009): verifica D-30 (codici di uscita ed
// EventId 1004/1012/1037/1039 senza 1002), D-31 (ACL obbligatoria e RestrictAcl=false rifiutato anche in Staging),
// D-32 (CA senza/con vincoli diversi via HostRunner), e liberazione pool SQLite su StartupAborted dopo init DB.
[SupportedOSPlatform("windows")]
public sealed class QaCorrectionsTests : IDisposable
{
    private readonly List<string> _cleanup = [];

    [Fact]
    [Trait("Req", "D-30")]
    [Trait("Req", "D-32")]
    public async Task HostRunner_ExistingRootWithoutConstraints_ReturnsExitCode3With1039And1004No1002()
    {
        using var data = new TempDirectory("qa-1039-none");
        var certs = data.Combine("certs");
        using (var initial = new ServerCertificateProvider(
            new TlsOptions { SubjectAlternativeNames = ["127.0.0.1", "localhost"] },
            certs,
            new DpapiSecretProtector(),
            TimeProvider.System,
            new FakeLogger<ServerCertificateProvider>()))
        {
            initial.GetServerCertificate();
        }

        var before = FileHashes(certs);
        var logs = new FakeLogCollector();
        var app = BuildApp(data.Path, Environments.Production, logs);

        var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

        Assert.Equal(HostExitCodes.InvalidConfiguration, exitCode);
        Assert.Equal(3, exitCode);
        var critical = Assert.Single(logs.GetSnapshot(), r => r.Level == LogLevel.Critical);
        Assert.Equal(1039, critical.Id.Id);
        Assert.Equal("TlsRootConstraintsMismatch", critical.Id.Name);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1004 && r.Level == LogLevel.Error);
        Assert.DoesNotContain(logs.GetSnapshot(), r => r.Id.Id is 1002 or 1000);
        Assert.Equal(before, FileHashes(certs));
    }

    [Fact]
    [Trait("Req", "D-30")]
    [Trait("Req", "D-32")]
    public async Task HostRunner_ExistingRootWithDifferentConstraints_ReturnsExitCode3With1039And1004No1002()
    {
        using var data = new TempDirectory("qa-1039-diff");
        var certs = data.Combine("certs");
        using (var initial = new ServerCertificateProvider(
            new TlsOptions
            {
                SubjectAlternativeNames = ["127.0.0.1", "localhost"],
                PermittedSubnets = ["127.0.0.0/24"],
                PermittedDnsNames = ["localhost"],
            },
            certs,
            new DpapiSecretProtector(),
            TimeProvider.System,
            new FakeLogger<ServerCertificateProvider>()))
        {
            initial.GetServerCertificate();
        }

        var before = FileHashes(certs);
        var logs = new FakeLogCollector();
        var app = BuildApp(data.Path, Environments.Production, logs); // chiede 127.0.0.0/8

        var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

        Assert.Equal(HostExitCodes.InvalidConfiguration, exitCode);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1039 && r.Level == LogLevel.Critical);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1004 && r.Level == LogLevel.Error);
        Assert.DoesNotContain(logs.GetSnapshot(), r => r.Id.Id is 1002 or 1000);
        Assert.Equal(before, FileHashes(certs));
    }

    [Fact]
    [Trait("Req", "D-30")]
    [Trait("Req", "D-31")]
    public async Task HostRunner_DataDirectoryWithBroadReadAcl_ReturnsExitCode3With1012And1004No1002()
    {
        var openData = CreateBroadReadableDirectory("qa-1012");
        var logs = new FakeLogCollector();
        var app = BuildApp(openData, Environments.Production, logs);

        var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

        Assert.Equal(HostExitCodes.InvalidConfiguration, exitCode);
        var critical = Assert.Single(logs.GetSnapshot(), r => r.Level == LogLevel.Critical);
        Assert.Equal(1012, critical.Id.Id);
        Assert.Equal("DataDirectoryAclRejected", critical.Id.Name);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1004 && r.Level == LogLevel.Error);
        Assert.DoesNotContain(logs.GetSnapshot(), r => r.Id.Id is 1002 or 1000);
        Assert.False(Directory.Exists(Path.Combine(openData, "certs")));
    }

    [Fact]
    [Trait("Req", "D-30")]
    [Trait("Req", "D-31")]
    public async Task HostRunner_AbsoluteCertsDirectoryWithBroadReadAcl_ReturnsExitCode3With1037And1004No1002()
    {
        using var restrictedData = new TempDirectory("qa-1037-data");
        var openCerts = CreateBroadReadableDirectory("qa-1037-certs");
        var logs = new FakeLogCollector();
        var app = BuildApp(restrictedData.Path, Environments.Production, logs, new Dictionary<string, string?>
        {
            ["Tls:CertificateDirectory"] = openCerts,
        });

        var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

        Assert.Equal(HostExitCodes.InvalidConfiguration, exitCode);
        var critical = Assert.Single(logs.GetSnapshot(), r => r.Level == LogLevel.Critical);
        Assert.Equal(1037, critical.Id.Id);
        Assert.Equal("TlsCertificateAclRejected", critical.Id.Name);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1004 && r.Level == LogLevel.Error);
        Assert.DoesNotContain(logs.GetSnapshot(), r => r.Id.Id is 1002 or 1000);
        Assert.Empty(Directory.GetFiles(openCerts));
    }

    [Theory]
    [Trait("Req", "D-31")]
    [Trait("Req", "SC-13")]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task HostRunner_RestrictAclFalseOutsideDevelopment_ReturnsExitCode3With1002(string environment)
    {
        using var data = new TempDirectory("qa-acl-false");
        var logs = new FakeLogCollector();
        var app = BuildApp(data.Path, environment, logs, new Dictionary<string, string?>
        {
            ["Storage:RestrictAcl"] = "false",
        });

        var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

        Assert.Equal(HostExitCodes.InvalidConfiguration, exitCode);
        var critical = Assert.Single(logs.GetSnapshot(), r => r.Id.Id == 1002 && r.Level == LogLevel.Critical);
        Assert.Contains("Storage:RestrictAcl=false", critical.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(logs.GetSnapshot(), r => r.Id.Id == 1004);
    }

    [Fact]
    [Trait("Req", "SV-02")]
    [Trait("Req", "D-30")]
    public async Task HostRunner_StartupAbortedAfterDatabaseInit_ReleasesDatabasePoolAndReturnsCode3()
    {
        var root = Path.Combine(Path.GetTempPath(), "underdome-tests", "qa-pool-abort-" + Guid.NewGuid().ToString("N"));
        _cleanup.Add(root);
        DataDirectoryAcl.CreateRestricted(root);
        var logs = new FakeLogCollector();
        var app = BuildApp(
            root,
            Environments.Production,
            logs,
            configure: b => b.Services.AddHostedService<AbortAfterDatabaseService>());

        var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

        Assert.Equal(HostExitCodes.InvalidConfiguration, exitCode);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Name == "DatabaseReady");
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1004 && r.Level == LogLevel.Error);
        Assert.DoesNotContain(logs.GetSnapshot(), r => r.Id.Id == 1002);

        var dbFile = Path.Combine(root, "db", "underdome.db");
        Assert.True(File.Exists(dbFile));
        using (File.Open(dbFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
        }

        Directory.Delete(root, recursive: true);
        Assert.False(Directory.Exists(root));
    }

    private string CreateBroadReadableDirectory(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), "underdome-tests", prefix + "-" + Guid.NewGuid().ToString("N"));
        _cleanup.Add(path);
        Directory.CreateDirectory(path);
        if (!DataDirectoryAcl.GrantsReadToBroadGroups(path))
        {
            AclHelpers.GrantUsersRead(path);
        }

        Assert.True(DataDirectoryAcl.GrantsReadToBroadGroups(path), "la cartella di test deve concedere lettura a gruppi ampi");
        return path;
    }

    private static WebApplication BuildApp(
        string dataDirectory,
        string environment,
        FakeLogCollector logs,
        IDictionary<string, string?>? extra = null,
        Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environment,
            ContentRootPath = AppContext.BaseDirectory,
        });
        var settings = new Dictionary<string, string?>
        {
            ["Service:Name"] = "UnderdomeServerTest",
            ["Kestrel:Endpoints:Https:Url"] = "https://127.0.0.1:0",
            ["Storage:DataDirectory"] = dataDirectory,
            ["Storage:RestrictAcl"] = "true",
            ["Tls:SubjectAlternativeNames:0"] = "127.0.0.1",
            ["Tls:SubjectAlternativeNames:1"] = "localhost",
            ["Tls:PermittedSubnets:0"] = "127.0.0.0/8",
            ["Tls:PermittedDnsNames:0"] = "localhost",
            ["Storage:DatabaseFile"] = "db\\underdome.db",
            ["Storage:SeedFile"] = "seed.json",
            ["Backup:LocalDirectory"] = "backups",
        };
        if (extra is not null)
        {
            foreach (var (key, value) in extra)
            {
                settings[key] = value;
            }
        }

        builder.Configuration.AddInMemoryCollection(settings);
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new FakeLoggerProvider(logs));
        builder.Services.AddUnderdomeHosting(builder.Configuration);
        builder.Services.AddUnderdomeTls(builder.Configuration);
        builder.Services.AddUnderdomePersistence(builder.Configuration);
        configure?.Invoke(builder);
        return builder.Build();
    }

    private static Dictionary<string, string> FileHashes(string directory)
        => Directory.GetFiles(directory).ToDictionary(
            f => Path.GetFileName(f),
            f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

    public void Dispose()
    {
        foreach (var path in _cleanup)
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
    }

    private sealed class AbortAfterDatabaseService(HostExitState exitState) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            exitState.Fail(HostExitCodes.InvalidConfiguration);
            throw new StartupAbortedException("interruzione simulata dopo inizializzazione DB");
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
