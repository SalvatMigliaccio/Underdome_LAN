using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Tests.Panel;

// Req: SC-14 - protezione CSRF con X-CSRF-TOKEN su tutte le mutazioni /api/* e same-origin su login (criterio 6, Q40).
public sealed class CsrfTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task MutatingApiRequest_MissingOrInvalidCsrfToken_IsRejected_AndValidTokenFromCsrfEndpointSucceeds()
    {
        await using var factory = PanelAuthTestHost.Create();
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);

        using var client = PanelAuthTestHost.CreateHttpsClient(factory);
        await PanelAuthTestHost.LoginAndGetCsrfAsync(client, admin.Id, "123456");

        // 1. Senza header X-CSRF-TOKEN -> 403.
        using (var noHeader = await client.PostAsJsonAsync("/api/operators", new { name = "Anna", pin = "654321", role = "Operator" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, noHeader.StatusCode);
        }

        // 2. Con header X-CSRF-TOKEN errato -> 403.
        using (var badReq = new HttpRequestMessage(HttpMethod.Post, "/api/operators")
        {
            Content = JsonContent.Create(new { name = "Anna", pin = "654321", role = "Operator" }),
        })
        {
            badReq.Headers.Add(PanelAuthentication.CsrfHeaderName, "token-fasullo");
            using var badResp = await client.SendAsync(badReq, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, badResp.StatusCode);
        }

        // 3. Token fresco da GET /api/auth/csrf -> 201 Created.
        string csrfToken;
        using (var csrfResp = await client.GetAsync("/api/auth/csrf", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, csrfResp.StatusCode);
            Assert.True(csrfResp.Headers.CacheControl?.NoStore);
            using var doc = await JsonDocument.ParseAsync(await csrfResp.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
            csrfToken = doc.RootElement.GetProperty("token").GetString()!;
        }

        using (var okReq = new HttpRequestMessage(HttpMethod.Post, "/api/operators")
        {
            Content = JsonContent.Create(new { name = "Anna", pin = "654321", role = "Operator" }),
        })
        {
            okReq.Headers.Add(PanelAuthentication.CsrfHeaderName, csrfToken);
            using var okResp = await client.SendAsync(okReq, Ct);
            Assert.Equal(HttpStatusCode.Created, okResp.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task Logout_WithoutCsrfToken_IsRejected()
    {
        await using var factory = PanelAuthTestHost.Create();
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory);
        await PanelAuthTestHost.LoginAndGetCsrfAsync(client, admin.Id, "123456");

        using var resp = await client.PostAsync("/api/auth/logout", content: null, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
    }

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task Login_CrossSiteOriginOrSecFetchSite_IsRejected()
    {
        await using var factory = PanelAuthTestHost.Create(environment: Environments.Production);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory);

        using (var crossSiteReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { operatorId = admin.Id, pin = "123456" }),
        })
        {
            crossSiteReq.Headers.Add("Sec-Fetch-Site", "cross-site");
            using var resp = await client.SendAsync(crossSiteReq, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        }

        using (var evilOriginReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { operatorId = admin.Id, pin = "123456" }),
        })
        {
            evilOriginReq.Headers.Add("Origin", "https://evil.example");
            using var resp = await client.SendAsync(evilOriginReq, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        }

        using (var emptyOriginReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { operatorId = admin.Id, pin = "123456" }),
        })
        {
            emptyOriginReq.Headers.TryAddWithoutValidation("Origin", "   ");
            using var resp = await client.SendAsync(emptyOriginReq, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task Login_NonJsonContentType_IsRejectedWith415()
    {
        await using var factory = PanelAuthTestHost.Create();
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        using var client = PanelAuthTestHost.CreateHttpsClient(factory);

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = new StringContent(
                $"{{\"operatorId\":\"{admin.Id:D}\",\"pin\":\"123456\"}}",
                Encoding.UTF8,
                "text/plain"),
        };
        using var resp = await client.SendAsync(req, Ct);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, resp.StatusCode);
        Assert.True(resp.Headers.CacheControl?.NoStore);
    }
}
