using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-10, FE-11, SC-13 - upload media (magic byte, deduplica SHA-256, limiti) e sicurezza serving (piano 019, criteri 3 e 4).
public sealed class MediaApiTests
{
    [Fact]
    [Trait("Req", "PN-10")]
    [Trait("Req", "FE-11")]
    public async Task UploadMedia_ValidPngJpegWebp_DeduplicatesAndRejectsInvalidOrOversize()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _http = http;
        var ct = TestContext.Current.CancellationToken;

        // 1. PNG valido
        var pngBytes = TestImageFactory.CreatePng(600, 900);
        Guid firstPngId;
        string firstPngSha;
        using (var res = await UploadAsync(http, csrf, pngBytes, "cover.png", "image/png", ct))
        {
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            firstPngId = doc.RootElement.GetProperty("id").GetGuid();
            firstPngSha = doc.RootElement.GetProperty("sha256").GetString()!;
            Assert.Equal("image/png", doc.RootElement.GetProperty("contentType").GetString());
            Assert.Equal(600, doc.RootElement.GetProperty("width").GetInt32());
            Assert.Equal(900, doc.RootElement.GetProperty("height").GetInt32());
            Assert.Equal($"/api/media/{firstPngSha}", doc.RootElement.GetProperty("url").GetString());
        }

        // 2. Upload duplicato stesso PNG -> stesso Id/Sha256, 1 solo file su disco
        using (var res = await UploadAsync(http, csrf, pngBytes, "copia.png", "image/png", ct))
        {
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal(firstPngId, doc.RootElement.GetProperty("id").GetGuid());
            Assert.Equal(firstPngSha, doc.RootElement.GetProperty("sha256").GetString());
        }

        var mediaDir = Path.Combine(factory.DataDirectory, "media");
        Assert.Single(Directory.GetFiles(mediaDir));

        // 3. JPEG e WebP validi
        using (var res = await UploadAsync(http, csrf, TestImageFactory.CreateJpeg(1280, 720), "banner.jpg", "image/jpeg", ct))
        {
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal("image/jpeg", doc.RootElement.GetProperty("contentType").GetString());
            Assert.Equal(1280, doc.RootElement.GetProperty("width").GetInt32());
            Assert.Equal(720, doc.RootElement.GetProperty("height").GetInt32());
        }

        using (var res = await UploadAsync(http, csrf, TestImageFactory.CreateWebpVp8L(512, 256), "logo.webp", "image/webp", ct))
        {
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal("image/webp", doc.RootElement.GetProperty("contentType").GetString());
            Assert.Equal(512, doc.RootElement.GetProperty("width").GetInt32());
            Assert.Equal(256, doc.RootElement.GetProperty("height").GetInt32());
        }

        // 4. SVG rinominato .png -> 400
        var svgBytes = Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>");
        using (var res = await UploadAsync(http, csrf, svgBytes, "evil.png", "image/png", ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // 5. EXE con Content-Type: image/png -> 400
        var exeBytes = new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00 };
        using (var res = await UploadAsync(http, csrf, exeBytes, "malware.png", "image/png", ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // 6. File > 5 MB (6 MB) -> 413 Payload Too Large
        var sixMb = new byte[6 * 1024 * 1024];
        pngBytes.CopyTo(sixMb, 0);
        using (var res = await UploadAsync(http, csrf, sixMb, "huge.png", "image/png", ct))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, res.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "FE-11")]
    public async Task GetMedia_RejectsTraversalAndMalformedHash_AndSetsSecurityHeaders()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(time);
        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _http = http;
        var ct = TestContext.Current.CancellationToken;

        var pngBytes = TestImageFactory.CreatePng(300, 400);
        string sha;
        using (var up = await UploadAsync(http, csrf, pngBytes, "cover.png", "image/png", ct))
        {
            Assert.Equal(HttpStatusCode.Created, up.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await up.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            sha = doc.RootElement.GetProperty("sha256").GetString()!;
        }

        // Richiesta valida: 200 + nosniff + CSP default-src 'none' + Cache-Control immutable + ETag
        using (var res = await http.GetAsync($"/api/media/{sha}", ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("image/png", res.Content.Headers.ContentType?.MediaType);
            Assert.Equal("nosniff", Assert.Single(res.Headers.GetValues("X-Content-Type-Options")));
            Assert.Equal("default-src 'none'", Assert.Single(res.Headers.GetValues("Content-Security-Policy")));
            Assert.Contains("immutable", res.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.Ordinal);
            Assert.Equal($"\"{sha}\"", res.Headers.ETag?.Tag);
            var body = await res.Content.ReadAsByteArrayAsync(ct);
            Assert.Equal(pngBytes, body);
        }

        // ETag conditional request -> 304 Not Modified
        using (var req = new HttpRequestMessage(HttpMethod.Get, $"/api/media/{sha}"))
        {
            req.Headers.IfNoneMatch.Add(new EntityTagHeaderValue($"\"{sha}\""));
            using var res = await http.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.NotModified, res.StatusCode);
            Assert.Equal("nosniff", Assert.Single(res.Headers.GetValues("X-Content-Type-Options")));
        }

        // Path traversal e SHA-256 malformati -> 400 o 404
        foreach (var badPath in new[]
        {
            "/api/media/../../db/underdome.db",
            "/api/media/%2e%2e%2fdb%2funderdome.db",
            "/api/media/not-a-sha",
            "/api/media/" + sha.ToUpperInvariant(),
        })
        {
            using var res = await http.GetAsync(badPath, ct);
            Assert.True(
                res.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound,
                $"Atteso 400 o 404 per '{badPath}', ricevuto {res.StatusCode}");
        }
    }

    internal static async Task<HttpResponseMessage> UploadAsync(
        HttpClient http,
        string csrf,
        byte[] content,
        string fileName,
        string mediaType,
        CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(content);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        form.Add(fileContent, "file", fileName);

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/media") { Content = form };
        req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
        return await http.SendAsync(req, ct);
    }
}
