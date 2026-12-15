using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Underdome.Server.Tests.Panel;

namespace Underdome.Server.Tests.Catalog.Remote;

// Req: D-35, FE-11, PN-10 - piano 048, criterio 8: contenuti non validi rifiutati come nei caricamenti, nulla su disco.
public sealed class RemoteMediaContentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FE-11")]
    [Trait("Req", "D-35")]
    public async Task InvalidContents_AreRejected_AndNothingIsWritten_JpegAsOctetStreamIsAccepted()
    {
        var bodies = new Dictionary<string, TrackingStream>();
        var html = Encoding.UTF8.GetBytes("<!doctype html><html><body>pagina</body></html>");
        var json = Encoding.UTF8.GetBytes("{\"a\":1}");
        var svg = Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'/>");
        byte[] gif = [.. "GIF89a"u8, 1, 0, 1, 0];
        byte[] exe = [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00];
        var jpeg = TestImageFactory.CreateJpeg(800, 600);

        var cases = new (string Path, byte[] Body, string ContentType, HttpStatusCode Status, string? Code)[]
        {
            ("/page", html, "text/html; charset=utf-8", HttpStatusCode.UnprocessableEntity, "not-an-image"),
            ("/api", json, "application/json", HttpStatusCode.UnprocessableEntity, "not-an-image"),
            ("/x.svg", svg, "image/svg+xml", HttpStatusCode.UnprocessableEntity, "unsupported-format"),
            ("/x.gif", gif, "image/gif", HttpStatusCode.UnprocessableEntity, "unsupported-format"),
            ("/x.avif", gif, "image/avif", HttpStatusCode.UnprocessableEntity, "unsupported-format"),
            ("/malware.png", exe, "image/png", HttpStatusCode.UnprocessableEntity, "unsupported-format"),
            ("/photo", jpeg, "application/octet-stream", HttpStatusCode.Created, null),
        };

        var handler = new FakeRemoteHandler(request =>
        {
            var c = cases.Single(x => x.Path == request.RequestUri!.AbsolutePath);
            var stream = new TrackingStream(c.Body.Length, c.Body);
            lock (bodies)
            {
                bodies[c.Path] = stream;
            }

            var content = new StreamContent(stream);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(c.ContentType);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        await using var factory = RemoteMediaTestHost.Create(handler);
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;
        var mediaDir = Path.Combine(factory.DataDirectory, "media");

        foreach (var c in cases.Where(x => x.Code is not null))
        {
            var response = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://img.example.com" + c.Path, Ct);
            Assert.Equal(c.Status, response.Status);
            Assert.Equal(c.Code, response.Code);
            Assert.True(!Directory.Exists(mediaDir) || Directory.GetFiles(mediaDir).Length == 0, $"Nessun file atteso dopo {c.Path}");
        }

        // SVG, GIF e AVIF: rifiutati dagli header, senza leggere il corpo.
        Assert.Equal(0, bodies["/x.svg"].BytesRead);
        Assert.Equal(0, bodies["/x.gif"].BytesRead);
        Assert.Equal(0, bodies["/x.avif"].BytesRead);

        var ok = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://img.example.com/photo", Ct);
        Assert.Equal(HttpStatusCode.Created, ok.Status);
        Assert.Equal("image/jpeg", ok.Json.GetProperty("contentType").GetString());
        var sha = ok.Json.GetProperty("sha256").GetString()!;
        Assert.True(File.Exists(Path.Combine(mediaDir, sha + ".jpg")));
        Assert.Single(Directory.GetFiles(mediaDir));
    }
}
