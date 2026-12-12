using System.Net;
using System.Net.Http.Json;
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
}
