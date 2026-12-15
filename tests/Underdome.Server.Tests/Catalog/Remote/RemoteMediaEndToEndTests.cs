using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Underdome.Contracts.Agents;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Panel;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Catalog.Remote;

// Req: D-35, FE-11, PN-10, PN-14, SC-14 - piano 048, criteri 1 e 2: immagine importata usata nel catalogo e servita
// all'agente come le altre; solo Admin con CSRF.
public sealed class RemoteMediaEndToEndTests
{
    private static readonly string[] Cs2Matchers = ["cs2.exe"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FE-11")]
    [Trait("Req", "D-35")]
    public async Task ImportedCover_UsedInCatalog_IsServedToAssignedAgent()
    {
        var jpeg = TestImageFactory.CreateJpeg(1280, 720);
        var handler = new FakeRemoteHandler(_ => FakeRemoteHandler.Image(jpeg, "image/jpeg"));
        await using var factory = RemoteMediaTestHost.Create(handler);
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;
        var pc1 = await FakeAgent.EnrollAsync(factory, 1);

        var import = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://shared.example-cdn.com/header.jpg", Ct);
        Assert.Equal(HttpStatusCode.Created, import.Status);
        var coverId = import.Json.GetProperty("id").GetGuid();
        var sha = import.Json.GetProperty("sha256").GetString()!;

        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/catalog")
        {
            Content = JsonContent.Create(new
            {
                name = "Counter-Strike 2",
                kind = "Game",
                launcher = "Steam",
                launchCommand = "steam://rungameid/730",
                executableMatchers = Cs2Matchers,
                coverMediaId = coverId,
                stationIds = new[] { pc1.StationId },
            }),
        })
        {
            req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            using var res = await http.SendAsync(req, Ct);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        }

        using var agentHttp = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);
        agentHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pc1.Token);
        using var media = await agentHttp.GetAsync($"{AgentProtocol.MediaPathPrefix}/{sha}", Ct);
        Assert.Equal(HttpStatusCode.OK, media.StatusCode);
        Assert.Equal("image/jpeg", media.Content.Headers.ContentType?.MediaType);
        Assert.Equal(jpeg, await media.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    [Trait("Req", "PN-14")]
    [Trait("Req", "SC-14")]
    public async Task FromUrl_RequiresAdminCsrfAndSession()
    {
        var handler = new FakeRemoteHandler(_ => FakeRemoteHandler.Image(TestImageFactory.CreatePng(10, 10), "image/png"));
        await using var factory = RemoteMediaTestHost.Create(handler);
        var (adminHttp, _, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _admin = adminHttp;
        var staff = await PanelAuthTestHost.SeedOperatorAsync(factory, "Staff", "654321", OperatorRole.Operator);
        var (staffHttp, staffCsrf, _) = await FakePanelClient.LoginAsync(factory, staff.Id, "654321");
        using var _staff = staffHttp;
        using var anon = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);

        var asOperator = await RemoteMediaTestHost.PostFromUrlAsync(staffHttp, staffCsrf, "https://img.example.com/x.png", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, asOperator.Status);

        var noCsrf = await RemoteMediaTestHost.PostFromUrlAsync(adminHttp, null, "https://img.example.com/x.png", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, noCsrf.Status);

        var anonymous = await RemoteMediaTestHost.PostFromUrlAsync(anon, null, "https://img.example.com/x.png", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.Status);

        Assert.Empty(handler.Requests);
        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.DoesNotContain(audits, a => a.Action is "MediaFetchedFromUrl" or "MediaFetchFailed");
    }

    [Fact]
    [Trait("Req", "D-35")]
    [Trait("Req", "NF-10")]
    public async Task FromUrl_MissingOrMalformedBody_Returns400InvalidUrl()
    {
        var handler = new FakeRemoteHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        await using var factory = RemoteMediaTestHost.Create(handler);
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        var missing = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, null, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, missing.Status);
        Assert.Equal("invalid-url", missing.Code);

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/media/from-url")
        {
            Content = new StringContent("{ non json", System.Text.Encoding.UTF8, "application/json"),
        };
        req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
        using var res = await http.SendAsync(req, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(Ct));
        Assert.Equal("invalid-url", doc.RootElement.GetProperty("code").GetString());
        Assert.Empty(handler.Requests);
    }
}
