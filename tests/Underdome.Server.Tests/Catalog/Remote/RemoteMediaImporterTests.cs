using System.Net;
using System.Text.Json;
using Underdome.Server.Persistence;
using Underdome.Server.Tests.Panel;

namespace Underdome.Server.Tests.Catalog.Remote;

// Req: D-35, PN-10, FE-11, SC-13 - piano 048, criteri 1 e 5: importazione riuscita, deduplica e redirect ri-validati.
public sealed class RemoteMediaImporterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "D-35")]
    [Trait("Req", "PN-10")]
    public async Task Import_ValidPng_Returns201WithUploadBody_AndDeduplicatesSecondImport()
    {
        var png = TestImageFactory.CreatePng(1280, 720);
        var handler = new FakeRemoteHandler(_ => FakeRemoteHandler.Image(png, "image/png"));
        await using var factory = RemoteMediaTestHost.Create(handler);
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        var first = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://img.example.com/cover.png", Ct);
        Assert.Equal(HttpStatusCode.Created, first.Status);
        var json = first.Json;
        var sha = json.GetProperty("sha256").GetString()!;
        var id = json.GetProperty("id").GetGuid();
        Assert.Equal(1280, json.GetProperty("width").GetInt32());
        Assert.Equal(720, json.GetProperty("height").GetInt32());
        Assert.Equal("image/png", json.GetProperty("contentType").GetString());
        Assert.Equal($"/api/media/{sha}", json.GetProperty("url").GetString());
        Assert.Equal($"/api/media/{sha}", first.Location);
        Assert.Equal(
            ["id", "sha256", "contentType", "width", "height", "url"],
            json.EnumerateObject().Select(p => p.Name).ToArray());

        var mediaDir = Path.Combine(factory.DataDirectory, "media");
        Assert.True(File.Exists(Path.Combine(mediaDir, sha + ".png")));

        var second = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://other.example.org/copy.png", Ct);
        Assert.Equal(HttpStatusCode.Created, second.Status);
        Assert.Equal(id, second.Json.GetProperty("id").GetGuid());
        Assert.Single(Directory.GetFiles(mediaDir));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "D-35")]
    public async Task Import_RedirectChains_AreRevalidatedAtEveryHop()
    {
        var png = TestImageFactory.CreatePng(400, 300);
        var handler = new FakeRemoteHandler(request =>
        {
            var uri = request.RequestUri!;
            return (uri.Host, uri.AbsolutePath) switch
            {
                ("a.example.com", "/start") => FakeRemoteHandler.Redirect(302, "https://cdn.example.com/x.png"),
                ("cdn.example.com", "/x.png") => FakeRemoteHandler.Image(png, "image/png"),
                ("b.example.com", _) => FakeRemoteHandler.Redirect(301, "http://cdn.example.com/x.png"),
                ("c.example.com", _) => FakeRemoteHandler.Redirect(302, "https://10.0.0.1/x.png"),
                ("d.example.com", _) => FakeRemoteHandler.Redirect(302, "https://pc01.lan/"),
                ("e.example.com", var path) => FakeRemoteHandler.Redirect(307, path + "/next"),
                ("f.example.com", _) => FakeRemoteHandler.Redirect(302, null),
                ("g.example.com", "/start") => FakeRemoteHandler.Redirect(308, "/img/x.png"),
                ("g.example.com", "/img/x.png") => FakeRemoteHandler.Image(png, "image/png"),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        });
        await using var factory = RemoteMediaTestHost.Create(handler);
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        var a = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://a.example.com/start", Ct);
        Assert.Equal(HttpStatusCode.Created, a.Status);

        Assert.Equal("https-required", (await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://b.example.com/start", Ct)).Code);
        Assert.Equal("address-not-allowed", (await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://c.example.com/start", Ct)).Code);
        Assert.Equal("host-not-allowed", (await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://d.example.com/start", Ct)).Code);

        var e = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://e.example.com/start", Ct);
        Assert.Equal(HttpStatusCode.BadGateway, e.Status);
        Assert.Equal("too-many-redirects", e.Code);
        // MaxRedirects = 3: l'indirizzo iniziale piu' 3 salti, il quarto redirect non si segue.
        Assert.Equal(4, handler.Requests.Count(r => r.Uri.Host == "e.example.com"));

        var f = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://f.example.com/start", Ct);
        Assert.Equal(HttpStatusCode.BadGateway, f.Status);
        Assert.Equal("http-error", f.Code);

        var g = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://g.example.com/start", Ct);
        Assert.Equal(HttpStatusCode.Created, g.Status);
        Assert.Contains(handler.Requests, r => r.Uri.AbsoluteUri == "https://g.example.com/img/x.png");

        // Nessuna richiesta e' mai partita verso le destinazioni vietate.
        Assert.DoesNotContain(handler.Requests, r => r.Uri.Scheme != "https" || r.Uri.Host is "10.0.0.1" or "pc01.lan");

        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        var fetched = audits.Where(x => x.Action == AuditActions.MediaFetchedFromUrl).ToList();
        Assert.Contains(fetched, x =>
        {
            using var doc = JsonDocument.Parse(x.DetailsJson!);
            return doc.RootElement.GetProperty("sourceHost").GetString() == "a.example.com"
                && doc.RootElement.GetProperty("finalHost").GetString() == "cdn.example.com"
                && doc.RootElement.GetProperty("redirectCount").GetInt32() == 1;
        });
    }

    [Fact]
    [Trait("Req", "D-35")]
    public async Task Import_UpstreamNon200_ReturnsHttpErrorWithStatusInMessage()
    {
        var handler = new FakeRemoteHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        await using var factory = RemoteMediaTestHost.Create(handler);
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        var response = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://upload.wikimedia.org/x.png", Ct);

        Assert.Equal(HttpStatusCode.BadGateway, response.Status);
        Assert.Equal("http-error", response.Code);
        Assert.Equal("Il sito ha risposto con un errore (403). Controlla l'indirizzo o scegli un'altra immagine.", response.Error);
    }
}
