using System.Net;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Panel;

namespace Underdome.Server.Tests.Catalog.Remote;

// Req: NF-06, PN-14, D-35 - piano 050, criterio 1 (verifica QA indipendente, da capo a fondo): ogni operatore ha la sua
// finestra di soppressione; il primo 429 di ciascuno scrive la propria voce MediaFetchFailed, i successivi no.
public sealed class QaRemoteMediaRateLimitPerOperatorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "NF-06")]
    [Trait("Req", "PN-14")]
    public async Task TwoOperators_EachRateLimited_OneAuditEntryPerOperator()
    {
        var png = TestImageFactory.CreatePng(64, 64);
        var handler = new FakeRemoteHandler(_ => FakeRemoteHandler.Image(png, "image/png"));
        await using var factory = RemoteMediaTestHost.Create(handler, settings: new Dictionary<string, string?>
        {
            ["Catalog:RemoteFetch:RateLimit:PermitLimit"] = "1",
            ["Catalog:RemoteFetch:RateLimit:WindowSeconds"] = "60",
        });

        var (maxHttp, maxCsrf, maxId) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _max = maxHttp;
        var second = await PanelAuthTestHost.SeedOperatorAsync(factory, "Secondo", "654321", OperatorRole.Admin);
        var (secondHttp, secondCsrf, _) = await FakePanelClient.LoginAsync(factory, second.Id, "654321");
        using var _second = secondHttp;

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            statuses.Add((await RemoteMediaTestHost.PostFromUrlAsync(maxHttp, maxCsrf, $"https://img.example.com/m/{i}.png", Ct)).Status);
            statuses.Add((await RemoteMediaTestHost.PostFromUrlAsync(secondHttp, secondCsrf, $"https://img.example.com/s/{i}.png", Ct)).Status);
        }

        Assert.Equal(2, statuses.Count(s => s == HttpStatusCode.Created));
        Assert.Equal(4, statuses.Count(s => s == HttpStatusCode.TooManyRequests));

        var entries = (await PanelAuthTestHost.GetAllAuditAsync(factory))
            .Where(a => a.Action == AuditActions.MediaFetchFailed)
            .ToList();
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e => Assert.Equal(ActorType.Operator, e.ActorType));
        Assert.Equal(
            new[] { maxId, second.Id }.Order(),
            entries.Select(e => e.ActorId!.Value).Order());
    }
}
