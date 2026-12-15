using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Server.Catalog.Remote;
using Underdome.Server.Persistence;
using Underdome.Server.Tests.Panel;

namespace Underdome.Server.Tests.Catalog.Remote;

// Req: NF-06, PN-14, D-35 - piano 048, criterio 10: audit di ogni esito con l'operatore; mai query, frammento o corpo.
public sealed class RemoteMediaAuditTests
{
    private const string Secret = "SEGRETO";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "NF-06")]
    [Trait("Req", "PN-14")]
    public async Task Audit_SuccessDedupAndFailure_NeverContainQueryOrFragment()
    {
        var png = TestImageFactory.CreatePng(300, 200);
        var handler = new FakeRemoteHandler(_ => FakeRemoteHandler.Image(png, "image/png"));
        await using var factory = RemoteMediaTestHost.Create(handler);
        var (http, csrf, adminId) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        var first = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, $"https://cdn.example.com/a/cover.png?token={Secret}#frag", Ct);
        Assert.Equal(HttpStatusCode.Created, first.Status);
        var second = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, $"https://cdn.example.com/a/cover.png?sig={Secret}", Ct);
        Assert.Equal(HttpStatusCode.Created, second.Status);
        var blocked = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, $"https://192.168.1.11/x.png?k={Secret}", Ct);
        Assert.Equal("address-not-allowed", blocked.Code);

        // La query arriva comunque al sito (serve agli indirizzi firmati dei CDN), il frammento no.
        Assert.Contains(handler.Requests, r => r.Uri.Query == $"?token={Secret}" && r.Uri.Fragment.Length == 0);

        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        var fetched = audits.Where(a => a.Action == AuditActions.MediaFetchedFromUrl).ToList();
        Assert.Equal(2, fetched.Count);
        Assert.All(fetched, a => Assert.Equal(adminId, a.ActorId));
        var dedupFlags = fetched.Select(a =>
        {
            using var doc = JsonDocument.Parse(a.DetailsJson!);
            var root = doc.RootElement;
            Assert.Equal("cdn.example.com", root.GetProperty("sourceHost").GetString());
            Assert.Equal("/a/cover.png", root.GetProperty("sourcePath").GetString());
            Assert.Equal(0, root.GetProperty("redirectCount").GetInt32());
            return root.GetProperty("deduplicated").GetBoolean();
        }).ToList();
        Assert.Contains(false, dedupFlags);
        Assert.Contains(true, dedupFlags);

        var failed = Assert.Single(audits, a => a.Action == AuditActions.MediaFetchFailed);
        Assert.Equal(adminId, failed.ActorId);
        Assert.Equal("RemoteMedia", failed.TargetType);
        Assert.Equal("192.168.1.11", failed.TargetId);
        using (var doc = JsonDocument.Parse(failed.DetailsJson!))
        {
            Assert.Equal("address-not-allowed", doc.RootElement.GetProperty("code").GetString());
        }

        Assert.All(audits, a =>
        {
            Assert.DoesNotContain(Secret, a.DetailsJson ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain("frag", a.DetailsJson ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain(Secret, a.TargetId ?? string.Empty, StringComparison.Ordinal);
        });

        foreach (var record in factory.Logs.GetSnapshot())
        {
            Assert.DoesNotContain(Secret, record.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(Secret, record.Exception?.ToString() ?? string.Empty, StringComparison.Ordinal);
        }

        Assert.Contains(factory.Logs.GetSnapshot(), r => r.Id.Id == 1505);
        Assert.Contains(factory.Logs.GetSnapshot(), r => r.Id.Id == 1507);
    }

    [Fact]
    [Trait("Req", "NF-06")]
    public async Task Audit_InvalidUrl_UsesInvalidTarget()
    {
        await using var factory = RemoteMediaTestHost.Create(new FakeRemoteHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        var response = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "non un indirizzo", Ct);
        Assert.Equal("invalid-url", response.Code);

        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        var failed = Assert.Single(audits, a => a.Action == AuditActions.MediaFetchFailed);
        Assert.Equal("(invalid)", failed.TargetId);
    }

    [Fact]
    [Trait("Req", "NF-06")]
    public async Task Audit_RequestCancelledByClient_WritesNoFailure()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new FakeRemoteHandler(async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        await using var factory = RemoteMediaTestHost.Create(handler);
        var (_, _, adminId) = await RemoteMediaTestHost.LoginAdminAsync(factory);

        using var cts = new CancellationTokenSource();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var importer = scope.ServiceProvider.GetRequiredService<IRemoteMediaImporter>();
            var task = importer.ImportAsync("https://img.example.com/x.png", adminId, cts.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            await cts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        }

        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.DoesNotContain(audits, a => a.Action is AuditActions.MediaFetchFailed or AuditActions.MediaFetchedFromUrl);
    }

    [Fact]
    [Trait("Req", "NF-06")]
    [Trait("Req", "PN-10")]
    public async Task FileUpload_StillWritesMediaUploaded()
    {
        await using var factory = RemoteMediaTestHost.Create(new FakeRemoteHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));
        var (http, csrf, adminId) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        using var res = await MediaApiTests.UploadAsync(http, csrf, TestImageFactory.CreatePng(50, 50), "c.png", "image/png", Ct);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Contains(audits, a => a.Action == AuditActions.MediaUploaded && a.ActorId == adminId);
        Assert.DoesNotContain(audits, a => a.Action == AuditActions.MediaFetchedFromUrl);
    }
}
