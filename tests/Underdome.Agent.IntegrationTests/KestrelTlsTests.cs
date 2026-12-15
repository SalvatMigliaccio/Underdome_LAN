using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Underdome.Agent.Hosting;
using Underdome.Agent.IntegrationTests.Support;
using Underdome.Agent.Security;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Tests.Support;
using Underdome.Server.Tls;

namespace Underdome.Agent.IntegrationTests;

// Req: SC-13 - piano 037, criterio 8 (e piano 036, criterio 7): Kestrel HTTPS reale con la CA generata dal server.
public sealed class KestrelTlsTests : IAsyncLifetime
{
    private readonly UnderdomeServerFactory _factory = new UnderdomeServerFactory(Environments.Production)
        .WithSettings(new Dictionary<string, string?> { ["Kestrel:Endpoints:Https:Url"] = "https://127.0.0.1:0" });

    private Uri _address = null!;
    private string _rootCertificate = null!;
    private string _rootSha = null!;

    public ValueTask InitializeAsync()
    {
        _factory.UseKestrel();
        _factory.StartServer();
        _address = new Uri(Assert.Single(_factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses));
        var certs = Path.Combine(_factory.DataDirectory, "certs");
        _rootCertificate = Path.Combine(certs, ServerCertificateProvider.RootCertificateFileName);
        _rootSha = File.ReadAllText(Path.Combine(certs, ServerCertificateProvider.RootThumbprintFileName)).Trim();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task RealHttps_PinnedCa_EnrollsAndConnects()
    {
        await using var agent = AgentHarness.ForRealServer(_address, _rootCertificate, _rootSha);
        var code = await CreateCodeAsync(7);

        // Registrazione vera su HTTPS con la CA fissata (piano 036, Q71).
        Assert.Equal(AgentExitCodes.Success, await agent.EnrollAsync(code, _address.GetLeftPart(UriPartial.Authority), _rootCertificate, _rootSha));

        await agent.StartAsync();
        await TimerTimeProvider.WaitUntilAsync(() => agent.Link.IsOnline, "collegamento HTTPS reale");

        Assert.Equal(7, agent.Link.LastHello!.Config.StationNumber);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task RealHttps_OtherCa_NeverConnectsAndLogsError()
    {
        using var temp = new TempFolder();
        using var otherCa = CreateCa();
        var otherFile = Path.Combine(temp.Path, "other-root.cer");
        await File.WriteAllBytesAsync(otherFile, otherCa.RawData, TestContext.Current.CancellationToken);
        var otherSha = Convert.ToHexString(SHA256.HashData(otherCa.RawData));

        await using var agent = AgentHarness.ForRealServer(_address, otherFile, otherSha);

        // Il token c'e' (registrazione fatta altrove): il collegamento deve fermarsi al TLS.
        agent.Services.GetRequiredService<Underdome.Agent.Storage.DataDirectories>().Prepare();
        await agent.Journal.InitializeAsync(TestContext.Current.CancellationToken);
        var protector = agent.Services.GetRequiredService<TokenStore>();
        await agent.Journal.ResetForEnrollmentAsync(Guid.NewGuid(), 8, protector.Protect("token-di-prova"), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);

        await agent.StartAsync();
        await TimerTimeProvider.WaitUntilAsync(() => agent.LogRecords.Any(r => r.Id.Id == 1207), "certificato rifiutato");

        Assert.False(agent.Link.IsOnline);
        Assert.Contains(agent.LogRecords, r => r.Id.Id == 1207 && r.Level == Microsoft.Extensions.Logging.LogLevel.Error);
        Assert.Equal(ConnectivityState.Offline, _factory.Services.GetRequiredService<StationPresenceTracker>().Snapshot()
            .Select(p => p.Value.Connectivity).DefaultIfEmpty(ConnectivityState.Offline).Max());
    }

    private async Task<string> CreateCodeAsync(int station)
    {
        using var scope = _factory.Services.CreateScope();
        var admin = scope.ServiceProvider.GetRequiredService<AgentAdminService>();
        return (await admin.CreateEnrollmentCodeAsync(station, Actor.System, "test", TestContext.Current.CancellationToken))!.Code;
    }

    private static X509Certificate2 CreateCa()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Other CA", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    private sealed class TempFolder : IDisposable
    {
        public TempFolder()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "underdome-tests", "agent-it-ca-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
