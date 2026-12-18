using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Agent.Enrollment;
using Underdome.Agent.Hosting;
using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Support;
using Underdome.Agent.Tls;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Tests.Enrollment;

// Req: SC-13, WL-01, SC-01 - piano 036, criteri 5 e 6.
public sealed class EnrollCommandTests : IDisposable
{
    private const string Token = "tok_Zq8VhLr2sP9xW4mN7bC1dE6fG3hJ5kQ0aY2uT8iO4pR";
    private const string Code = "ABCD-EFGH";
    private const string Mac = "02-11-22-33-44-55";
    private const string ServerUrl = "https://192.168.1.10:5443";

    private readonly TempDirectory _temp = new("enroll");
    private readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _ca = TestCertificates.CreateCa();
    private readonly string _caFile;

    public EnrollCommandTests()
    {
        _caFile = _temp.Combine("root.cer");
        File.WriteAllBytes(_caFile, _ca.RawData);
    }

    private string DataDirectory => _temp.Combine("data");

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task Enroll_NotElevatedInWts_ExitCode2WithoutContactingServer()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, null);
        var (code, console, _) = await RunAsync(handler, elevated: false, args: Args(Sha()));

        Assert.Equal(AgentExitCodes.Usage, code);
        Assert.Equal(0, handler.Calls);
        Assert.Contains("elevato", console.Output, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Enroll_CaFingerprintMismatch_ExitCode3WithoutContactingServer()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, null);
        var (code, _, _) = await RunAsync(handler, elevated: true, args: Args(new string('B', 64)));

        Assert.Equal(AgentExitCodes.InvalidConfiguration, code);
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "Codice non valido o scaduto.")]
    [InlineData(HttpStatusCode.TooManyRequests, "Troppi tentativi, riprova tra un minuto.")]
    [Trait("Req", "SC-13")]
    public async Task Enroll_ServerRejects_ExitCode1WithMessage(HttpStatusCode status, string message)
    {
        var handler = new FakeHandler(status, null);
        var (code, console, logs) = await RunAsync(handler, elevated: true, args: Args(Sha()));

        Assert.Equal(AgentExitCodes.OperationalError, code);
        Assert.Contains(message, console.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(Code, console.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(logs.GetSnapshot(), r => r.Message.Contains(Code, StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(DataDirectory, DataDirectories.SettingsFileName)));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "WL-01")]
    public async Task Enroll_Success_WritesSettingsResetsSequencesAndNeverPrintsSecrets()
    {
        var stationId = Guid.NewGuid();
        var handler = new FakeHandler(HttpStatusCode.OK, new EnrollResponse(stationId, 7, Token));

        // Codice digitato senza eco (Q71): nessun --code.
        var (code, console, logs) = await RunAsync(handler, elevated: true, args: Args(Sha(), withCode: false), secret: Code.ToLowerInvariant());

        Assert.Equal(AgentExitCodes.Success, code);
        Assert.Contains("Postazione 7 registrata.", console.Output, StringComparison.Ordinal);

        var request = JsonSerializer.Deserialize<EnrollRequest>(handler.LastBody!, AgentJson.Options)!;
        Assert.Equal(Code, request.Code);
        Assert.Equal(Mac, request.MacAddress);
        Assert.Equal(new Uri(ServerUrl + AgentProtocol.EnrollPath), handler.LastUri);

        var settings = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(DataDirectory, DataDirectories.SettingsFileName), TestContext.Current.CancellationToken));
        var server = settings.RootElement.GetProperty("Agent").GetProperty("Server");
        Assert.Equal(ServerUrl, server.GetProperty("Url").GetString());
        Assert.Equal(Sha(), server.GetProperty("CaSha256").GetString());
        Assert.Equal(Path.Combine(DataDirectory, DataDirectories.CaFileName), server.GetProperty("CaCertificateFile").GetString());
        Assert.True(File.ReadAllBytes(Path.Combine(DataDirectory, DataDirectories.CaFileName)).AsSpan().SequenceEqual(_ca.RawData));

        await using (var journal = new AgentJournal(Path.Combine(DataDirectory, DataDirectories.JournalFileName), 500, TimeProvider.System))
        {
            var sequences = await journal.GetSequencesAsync(TestContext.Current.CancellationToken);
            Assert.Equal(1, sequences.NextSequence);
            Assert.Equal(0, sequences.LastAckedSequence);
        }

        AssertNoSecret(console.Output, logs);
        foreach (var file in Directory.GetFiles(DataDirectory))
        {
            var bytes = await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);
            Assert.False(Contains(bytes, Encoding.UTF8.GetBytes(Token)), "Token in chiaro in " + Path.GetFileName(file));
            Assert.False(Contains(bytes, Encoding.UTF8.GetBytes(Convert.ToBase64String(Encoding.UTF8.GetBytes(Token)))), "Token in Base64 in " + Path.GetFileName(file));
            Assert.False(Contains(bytes, Encoding.UTF8.GetBytes(Code)), "Codice in " + Path.GetFileName(file));
        }
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Status_AfterEnroll_ShowsSequencesButNeverToken()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, new EnrollResponse(Guid.NewGuid(), 3, Token));
        var (code, _, _) = await RunAsync(handler, elevated: true, args: Args(Sha()));
        Assert.Equal(AgentExitCodes.Success, code);

        var logs = new FakeLogCollector();
        var console = new FakeConsole();
        var settings = Settings();
        settings["Agent:Server:Url"] = ServerUrl;
        settings["Agent:Server:CaCertificateFile"] = Path.Combine(DataDirectory, DataDirectories.CaFileName);
        settings["Agent:Server:CaSha256"] = Sha();
        using var host = AgentTestHost.Build(settings, Environments.Production, logs, runtime: false, s => s.AddSingleton<IAgentConsole>(console));

        var statusCode = await host.Services.GetRequiredService<StatusCommand>().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(AgentExitCodes.Success, statusCode);
        Assert.Contains("Postazione: 3", console.Output, StringComparison.Ordinal);
        Assert.Contains("prossima 1, ultima confermata 0", console.Output, StringComparison.Ordinal);
        Assert.Contains("presente (cifrato)", console.Output, StringComparison.Ordinal);
        AssertNoSecret(console.Output, logs);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Enroll_TokenStore_ReadsBackProtectedToken()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, new EnrollResponse(Guid.NewGuid(), 2, Token));
        var (code, _, _) = await RunAsync(handler, elevated: true, args: Args(Sha()));
        Assert.Equal(AgentExitCodes.Success, code);

        using var host = AgentTestHost.Build(Settings(), Environments.Production, new FakeLogCollector(), runtime: false);
        var token = await host.Services.GetRequiredService<Underdome.Agent.Security.ITokenStore>().TryLoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Token, token);
    }

    public void Dispose()
    {
        _ca.Dispose();
        _temp.Dispose();
    }

    private Dictionary<string, string?> Settings()
    {
        var settings = AgentTestHost.BaseSettings(_temp.Path, "Wts");
        settings["Agent:DataDirectory"] = DataDirectory;
        return settings;
    }

    private string Sha() => TestCertificates.Sha256(_ca);

    private List<string> Args(string sha, bool withCode = true)
    {
        var args = new List<string> { "--server", ServerUrl, "--ca-file", _caFile, "--ca-sha256", sha };
        if (withCode)
        {
            args.AddRange(["--code", Code]);
        }

        return args;
    }

    private async Task<(int Code, FakeConsole Console, FakeLogCollector Logs)> RunAsync(FakeHandler handler, bool elevated, List<string> args, string? secret = null)
    {
        var logs = new FakeLogCollector();
        var console = new FakeConsole { Secret = secret };
        using var host = AgentTestHost.Build(Settings(), Environments.Production, logs, runtime: false, services =>
        {
            services.AddSingleton<IAclInspector>(new FakeAclInspector());
            services.AddSingleton<IFileSystemSecurity>(new FakeFileSystemSecurity());
            services.AddSingleton<IElevationCheck>(new FakeElevation(elevated));
            services.AddSingleton<IAgentConsole>(console);
            services.AddSingleton<IMacAddressResolver>(new FixedMacResolver(Mac));
            services.AddSingleton<IAgentHttpHandlerFactory>(new FakeHandlerFactory(handler));
        });

        var code = await host.Services.GetRequiredService<EnrollCommand>().RunAsync(args, TestContext.Current.CancellationToken);
        return (code, console, logs);
    }

    private static void AssertNoSecret(string output, FakeLogCollector logs)
    {
        Assert.DoesNotContain(Token, output, StringComparison.Ordinal);
        Assert.DoesNotContain(Code, output, StringComparison.Ordinal);
        foreach (var record in logs.GetSnapshot())
        {
            Assert.DoesNotContain(Token, record.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(Code, record.Message, StringComparison.Ordinal);
        }
    }

    private static bool Contains(byte[] haystack, byte[] needle) => haystack.AsSpan().IndexOf(needle) >= 0;

    private sealed class FakeHandlerFactory(FakeHandler handler) : IAgentHttpHandlerFactory
    {
        public HttpMessageHandler Create(ServerCertificateValidator validator) => handler;
    }

    private sealed class FakeHandler(HttpStatusCode status, EnrollResponse? response) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public string? LastBody { get; private set; }

        public Uri? LastUri { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            LastUri = request.RequestUri;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var message = new HttpResponseMessage(status);
            if (response is not null)
            {
                message.Content = new StringContent(JsonSerializer.Serialize(response, AgentJson.Options), Encoding.UTF8, "application/json");
            }

            return message;
        }
    }
}
