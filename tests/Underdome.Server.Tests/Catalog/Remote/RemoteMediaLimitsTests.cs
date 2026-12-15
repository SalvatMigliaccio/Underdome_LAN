using System.Net;
using System.Net.Http.Headers;
using Underdome.Server.Tests.Panel;

namespace Underdome.Server.Tests.Catalog.Remote;

// Req: D-35, NF-09 - piano 048, criterio 7: dimensione, timeout totale, concorrenza e rate limit per operatore.
public sealed class RemoteMediaLimitsTests
{
    private const long MaxMediaBytes = 5_242_880;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task DeclaredContentLengthOverLimit_Returns413_WithoutReadingBody()
    {
        var body = new TrackingStream(6_000_000);
        var handler = new FakeRemoteHandler(_ =>
        {
            var content = new StreamContent(body);
            content.Headers.ContentLength = 6_000_000;
            content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        await using var factory = RemoteMediaTestHost.Create(handler);
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        var response = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://img.example.com/big.png", Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.Status);
        Assert.Equal("too-large", response.Code);
        Assert.Equal("L'immagine supera la dimensione massima consentita di 5 MB.", response.Error);
        Assert.Equal(0, body.BytesRead);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task BodyWithoutLength_OverLimit_Returns413_AfterReadingAtMostLimitPlusOne()
    {
        var body = new TrackingStream(6L * 1024 * 1024, TestImageFactory.CreatePng(100, 100), maxChunk: 16 * 1024);
        var handler = new FakeRemoteHandler(_ =>
        {
            var content = new StreamContent(body);
            content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        await using var factory = RemoteMediaTestHost.Create(handler);
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        var response = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://img.example.com/stream.png", Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.Status);
        Assert.Equal("too-large", response.Code);
        Assert.InRange(body.BytesRead, MaxMediaBytes, MaxMediaBytes + 1);
        Assert.False(Directory.Exists(Path.Combine(factory.DataDirectory, "media"))
            && Directory.GetFiles(Path.Combine(factory.DataDirectory, "media")).Length > 0);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task SlowBody_ExceedingTotalTimeout_Returns504Timeout()
    {
        var body = new TrackingStream(1000, TestImageFactory.CreatePng(10, 10), delayPerRead: TimeSpan.FromSeconds(1), maxChunk: 1);
        var handler = new FakeRemoteHandler(_ =>
        {
            var content = new StreamContent(body);
            content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        await using var factory = RemoteMediaTestHost.Create(handler, settings: new Dictionary<string, string?>
        {
            ["Catalog:RemoteFetch:ConnectTimeoutSeconds"] = "1",
            ["Catalog:RemoteFetch:TotalTimeoutSeconds"] = "2",
        });
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        var started = DateTime.UtcNow;
        var response = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://slow.example.com/x.png", Ct);

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.Status);
        Assert.Equal("timeout", response.Code);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(15));
        Assert.True(body.BytesRead < 1000);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task ThirdConcurrentImport_WithMaxTwo_Returns429Busy()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        var png = TestImageFactory.CreatePng(32, 32);
        var handler = new FakeRemoteHandler(async (_, ct) =>
        {
            Interlocked.Increment(ref entered);
            await release.Task.WaitAsync(ct);
            return FakeRemoteHandler.Image(png, "image/png");
        });
        await using var factory = RemoteMediaTestHost.Create(handler);
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        var first = RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://img.example.com/1.png", Ct);
        var second = RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://img.example.com/2.png", Ct);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (Volatile.Read(ref entered) < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, Ct);
        }

        Assert.Equal(2, Volatile.Read(ref entered));
        var third = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://img.example.com/3.png", Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.Status);
        Assert.Equal("busy", third.Code);

        release.SetResult();
        // Stessa immagine in parallelo: anche il salvataggio concorrente dello stesso SHA-256 deve riuscire.
        Assert.Equal(HttpStatusCode.Created, (await first).Status);
        Assert.Equal(HttpStatusCode.Created, (await second).Status);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains(factory.Logs.GetSnapshot(), r => r.Id.Id == 1509);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task EleventhRequestInWindow_SameOperator_Returns429RateLimitedWithRetryAfter()
    {
        var handler = new FakeRemoteHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        // Valore di appsettings.json (10 al minuto), non quello alzato dall'host di test.
        await using var factory = RemoteMediaTestHost.Create(handler, settings: new Dictionary<string, string?>
        {
            ["Catalog:RemoteFetch:RateLimit:PermitLimit"] = "10",
        });
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        for (var i = 0; i < 10; i++)
        {
            var ok = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "http://not-https.example.com/x.png", Ct);
            Assert.Equal("https-required", ok.Code);
        }

        var limited = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "http://not-https.example.com/x.png", Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.Status);
        Assert.Equal("rate-limited", limited.Code);
        Assert.Equal("Troppi scaricamenti in poco tempo. Riprova tra qualche secondo.", limited.Error);
        Assert.False(string.IsNullOrEmpty(limited.RetryAfter));
    }
}
