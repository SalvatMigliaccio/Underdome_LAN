using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Underdome.Contracts.Agents;
using Underdome.Server.Catalog;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: AG-07, AG-09, TR-03, PN-10 - validazione LaunchCommand ed ExecutableMatchers (piano 019, criterio 6).
public sealed class CatalogValidationTests
{
    private static readonly string[] Cs2Matchers = ["cs2.exe"];
    [Theory]
    [InlineData("powershell.exe -c whoami")]
    [InlineData("powershell.exe")]
    [InlineData("C:\\Windows\\System32\\cmd.exe")]
    [InlineData("cmd /c dir")]
    [InlineData("mshta.exe")]
    [InlineData("wscript.exe")]
    [InlineData("cscript.exe")]
    [InlineData("https://evil.example/payload")]
    [InlineData("http://127.0.0.1/test")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("C:\\Games\\..\\Windows\\System32\\calc.exe")]
    [InlineData("C:\\Games\\game.exe | whoami")]
    [InlineData("C:\\Games\\script.bat")]
    [InlineData("C:\\Windows\\System32\\powershell.exe -File evil.exe")]
    [InlineData("C:\\Windows\\System32\\cmd.exe /c evil.exe")]
    [InlineData("\\\\attacker\\share\\payload.exe")]
    [InlineData("evil.exe")]
    [InlineData("C:\\Windows\\System32\\msiexec.exe")]
    [InlineData("C:\\Windows\\System32\\cmd.exe:foo.exe")]
    [InlineData("steam://rungameid/730\"&calc.exe")]
    [InlineData("steam://rungameid/730;calc.exe")]
    [Trait("Req", "AG-07")]
    [Trait("Req", "SC-03")]
    public void IsValidLaunchCommand_RejectsDangerousCommands(string command)
    {
        Assert.False(CatalogService.IsValidLaunchCommand(command, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("steam://rungameid/730")]
    [InlineData("com.epicgames.launcher://apps/Fortnite?action=launch")]
    [InlineData("battlenet://Pro")]
    [InlineData("riotclient://launch")]
    [InlineData("C:\\Games\\Valorant\\VALORANT.exe")]
    [Trait("Req", "AG-07")]
    public void IsValidLaunchCommand_AcceptsWhitelistedProtocolsAndExePaths(string command)
    {
        Assert.True(CatalogService.IsValidLaunchCommand(command, out var error));
        Assert.Null(error);
    }

    [Fact]
    [Trait("Req", "AG-07")]
    [Trait("Req", "TR-03")]
    [Trait("Req", "PN-10")]
    public async Task CreateCatalogItem_RejectsDangerousLaunchCommandAndGameWithoutMatcher()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _http = http;
        var ct = TestContext.Current.CancellationToken;

        // 1. powershell.exe -> 400
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/catalog")
        {
            Content = JsonContent.Create(new
            {
                name = "Bad PowerShell",
                kind = "App",
                launcher = "None",
                launchCommand = "powershell.exe -c Get-Process",
                executableMatchers = Array.Empty<string>(),
            }),
        })
        {
            req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var res = await http.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // 2. https://evil -> 400
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/catalog")
        {
            Content = JsonContent.Create(new
            {
                name = "Bad Url",
                kind = "App",
                launcher = "None",
                launchCommand = "https://evil.example/run",
                executableMatchers = Array.Empty<string>(),
            }),
        })
        {
            req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var res = await http.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // 3. Kind = Game senza executableMatchers -> 400 (TR-03, AG-09)
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/catalog")
        {
            Content = JsonContent.Create(new
            {
                name = "Counter-Strike 2",
                kind = "Game",
                launcher = "Steam",
                launchCommand = "steam://rungameid/730",
                executableMatchers = Array.Empty<string>(),
            }),
        })
        {
            req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var res = await http.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // 3b. URI protocollo whitelisted con launchArguments non vuoto -> 400 (SC-03)
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/catalog")
        {
            Content = JsonContent.Create(new
            {
                name = "CS2 With Uri Args",
                kind = "Game",
                launcher = "Steam",
                launchCommand = "steam://rungameid/730",
                launchArguments = "-console",
                executableMatchers = Cs2Matchers,
            }),
        })
        {
            req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var res = await http.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // 4. Kind = App senza matcher con .exe lecito -> 201 Created
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/catalog")
        {
            Content = JsonContent.Create(new
            {
                name = "Discord",
                kind = "App",
                launcher = "None",
                launchCommand = "C:\\Program Files\\Discord\\Discord.exe",
                executableMatchers = Array.Empty<string>(),
            }),
        })
        {
            req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var res = await http.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        }
    }

    // Piano 035, criterio 6 (Q65): solo le tre forme di ExecutableMatcher.
    [Theory]
    [InlineData(@"*.exe", HttpStatusCode.BadRequest)]
    [InlineData(@"..\a.exe", HttpStatusCode.BadRequest)]
    [InlineData(@"\\srv\a.exe", HttpStatusCode.BadRequest)]
    [InlineData(@"a.txt", HttpStatusCode.BadRequest)]
    [InlineData(@"D:\Games\", HttpStatusCode.Created)]
    [InlineData(@"D:\Games\Valorant\VALORANT.exe", HttpStatusCode.Created)]
    [InlineData(@"VALORANT-Win64-Shipping.exe", HttpStatusCode.Created)]
    [InlineData(@"D:\", HttpStatusCode.Created)] // qa: D-34, radice di unita' ammessa (cartella dei giochi scelta da Max)
    [InlineData(@"D:", HttpStatusCode.BadRequest)] // qa: senza barra finale non e' una cartella
    [Trait("Req", "AG-09")]
    [Trait("Req", "PN-10")]
    [Trait("Req", "D-34")]
    public async Task CreateCatalogItem_ValidatesMatcherForms(string matcher, HttpStatusCode expected)
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _http = http;
        var ct = TestContext.Current.CancellationToken;

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/catalog")
        {
            Content = JsonContent.Create(new
            {
                name = "Valorant",
                kind = "Game",
                launcher = "Riot",
                launchCommand = "riotclient://launch",
                executableMatchers = new[] { matcher },
            }),
        };
        req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
        using var res = await http.SendAsync(req, ct);

        Assert.Equal(expected, res.StatusCode);
        if (expected == HttpStatusCode.BadRequest)
        {
            var body = await res.Content.ReadAsStringAsync(ct);
            Assert.Contains("executableMatcher non valido", body, StringComparison.Ordinal);
        }
    }

    // Piano 035, criterio 6 (PN-10): le voci già salvate con matcher non validi restano servite all'agente
    // e all'avvio si registra un Warning con il loro numero.
    [Fact]
    [Trait("Req", "PN-10")]
    [Trait("Req", "AG-09")]
    public async Task LegacyInvalidMatcher_IsStillServedToAgent_AndCountedAtStartup()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var pc1 = await FakeAgent.EnrollAsync(factory, 1);

        var legacyId = Guid.CreateVersion7(TestData.T0);
        await CatalogSeed.AddItemAsync(factory, legacyId, CatalogItemKind.Game, [pc1.StationId], matchers: ["*.exe"]);
        await CatalogSeed.AddItemAsync(factory, Guid.CreateVersion7(TestData.T0.AddSeconds(1)), CatalogItemKind.Game, [pc1.StationId], matchers: ["ok.exe"]);
        await CatalogSeed.AddItemAsync(factory, Guid.CreateVersion7(TestData.T0.AddSeconds(2)), CatalogItemKind.Game, [pc1.StationId], isEnabled: false, matchers: ["?.exe"]);

        using (var agentHttp = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false))
        {
            agentHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pc1.Token);
            using var res = await agentHttp.GetAsync(AgentProtocol.CatalogPath, ct);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var catalog = await res.Content.ReadFromJsonAsync<AgentCatalogResponse>(new JsonSerializerOptions(JsonSerializerDefaults.Web), ct);
            Assert.NotNull(catalog);
            var legacy = Assert.Single(catalog.Items, i => i.Id == legacyId);
            Assert.Equal(["*.exe"], legacy.ExecutableMatchers);
        }

        // Il controllo gira all'avvio dell'host (database ancora vuoto): lo si riesegue sul catalogo seminato.
        var check = factory.Services.GetServices<IHostedService>().Single(s => s.GetType().Name == "CatalogMatcherStartupCheck");
        await check.StartAsync(ct);

        var warning = Assert.Single(factory.Logs.GetSnapshot(), r => r.Id.Name == "CatalogInvalidMatchersAtStartup");
        Assert.Contains("1 voci abilitate", warning.Message, StringComparison.Ordinal);
    }
}
