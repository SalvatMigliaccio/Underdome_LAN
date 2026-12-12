using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Agents;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Panel;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Agents;

// Req: FE-09, FE-11, SC-13 - GET /agent/catalog e GET /agent/media/{sha256} con AgentPolicy (piano 019, criteri 4, 5 e 8).
public sealed class AgentCatalogApiTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly string[] ValorantMatchers = ["VALORANT-Win64-Shipping.exe"];

    [Fact]
    [Trait("Req", "FE-09")]
    [Trait("Req", "FE-11")]
    [Trait("Req", "SC-13")]
    public async Task AgentCatalogAndMedia_EnforceBearerAuthAndStationIsolation()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (panelHttp, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _panelHttp = panelHttp;
        var ct = TestContext.Current.CancellationToken;

        var pc1 = await FakeAgent.EnrollAsync(factory, 1);
        var pc2 = await FakeAgent.EnrollAsync(factory, 2);

        // Carica copertina PNG
        var pngBytes = TestImageFactory.CreatePng(600, 900);
        Guid coverId;
        string coverSha;
        using (var up = await MediaApiTests.UploadAsync(panelHttp, csrf, pngBytes, "cover.png", "image/png", ct))
        {
            Assert.Equal(HttpStatusCode.Created, up.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await up.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            coverId = doc.RootElement.GetProperty("id").GetGuid();
            coverSha = doc.RootElement.GetProperty("sha256").GetString()!;
        }

        // Crea voce assegnata SOLO a PC 1
        Guid itemId;
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/catalog")
        {
            Content = JsonContent.Create(new
            {
                name = "Valorant",
                kind = "Game",
                launcher = "Riot",
                launchCommand = "riotclient://launch",
                executableMatchers = ValorantMatchers,
                description = "FPS Riot",
                coverMediaId = coverId,
                stationIds = new[] { pc1.StationId },
            }),
        })
        {
            req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var res = await panelHttp.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            itemId = doc.RootElement.GetProperty("id").GetGuid();
        }

        // 1. Cookie pannello su /agent/catalog e /agent/media -> 401 Unauthorized (SC-13)
        using (var res = await panelHttp.GetAsync(AgentProtocol.CatalogPath, ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        using (var res = await panelHttp.GetAsync($"{AgentProtocol.MediaPathPrefix}/{coverSha}", ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        // 2. Senza token -> 401 Unauthorized
        using var anonHttp = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);
        using (var res = await anonHttp.GetAsync(AgentProtocol.CatalogPath, ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        // 3. PC 1 (assegnato) vede la voce e scarica la copertina con header sicuri
        using var pc1Http = CreateAgentClient(factory, pc1.Token);
        using (var res = await pc1Http.GetAsync(AgentProtocol.CatalogPath, ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var catalog = await res.Content.ReadFromJsonAsync<AgentCatalogResponse>(WebJson, ct);
            Assert.NotNull(catalog);
            Assert.Equal(1L, catalog.CatalogVersion);
            var item = Assert.Single(catalog.Items);
            Assert.Equal(itemId, item.Id);
            Assert.Equal("Valorant", item.Name);
            Assert.Equal(coverSha, item.CoverSha256);
            Assert.Equal(["VALORANT-Win64-Shipping.exe"], item.ExecutableMatchers);
        }

        using (var res = await pc1Http.GetAsync($"{AgentProtocol.MediaPathPrefix}/{coverSha}", ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("image/png", res.Content.Headers.ContentType?.MediaType);
            Assert.Equal("nosniff", Assert.Single(res.Headers.GetValues("X-Content-Type-Options")));
            Assert.Equal("default-src 'none'", Assert.Single(res.Headers.GetValues("Content-Security-Policy")));
            Assert.Equal(pngBytes, await res.Content.ReadAsByteArrayAsync(ct));
        }

        // SHA-256 malformato su /agent/media -> 400
        using (var res = await pc1Http.GetAsync($"{AgentProtocol.MediaPathPrefix}/not-a-sha", ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // 4. PC 2 (non assegnato) vede lista vuota e riceve 404 sulla copertina di PC 1
        using var pc2Http = CreateAgentClient(factory, pc2.Token);
        using (var res = await pc2Http.GetAsync(AgentProtocol.CatalogPath, ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var catalog = await res.Content.ReadFromJsonAsync<AgentCatalogResponse>(WebJson, ct);
            Assert.NotNull(catalog);
            Assert.Empty(catalog.Items);
        }

        using (var res = await pc2Http.GetAsync($"{AgentProtocol.MediaPathPrefix}/{coverSha}", ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }

        // 5. Soft-delete: sparisce anche da GET /agent/catalog di PC 1 (criterio 8)
        using (var delReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/catalog/{itemId}"))
        {
            delReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var delRes = await panelHttp.SendAsync(delReq, ct);
            Assert.Equal(HttpStatusCode.NoContent, delRes.StatusCode);
        }

        using (var res = await pc1Http.GetAsync(AgentProtocol.CatalogPath, ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var catalog = await res.Content.ReadFromJsonAsync<AgentCatalogResponse>(WebJson, ct);
            Assert.NotNull(catalog);
            Assert.Equal(2L, catalog.CatalogVersion);
            Assert.Empty(catalog.Items);
        }
    }

    private static HttpClient CreateAgentClient(UnderdomeServerFactory factory, string token)
    {
        var client = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}
