using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Tests.Panel;

namespace Underdome.Server.Tests.Catalog.Remote;

// Req: NF-06, PN-14, D-35 - piano 050, criteri 1 e 2: il 429 rate-limited si registra una volta per operatore per
// finestra, senza indirizzo, host, query o corpo; un errore del registro non cambia la risposta.
public sealed class RemoteMediaRateLimitAuditEndToEndTests
{
    private const string Secret = "SEGRETO";
    private const string Host = "img.example.com";
    private const string TargetRateLimited = "(rate-limited)";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Dictionary<string, string?> PermitTwo() => new()
    {
        ["Catalog:RemoteFetch:RateLimit:PermitLimit"] = "2",
        ["Catalog:RemoteFetch:RateLimit:WindowSeconds"] = "60",
    };

    [Fact]
    [Trait("Req", "NF-06")]
    [Trait("Req", "PN-14")]
    [Trait("Req", "D-35")]
    public async Task FiveRequests_PermitTwo_ThreeRejected_OneAuditEntryWithOperator_NoUrlParts()
    {
        var png = TestImageFactory.CreatePng(64, 64);
        var handler = new FakeRemoteHandler(_ => FakeRemoteHandler.Image(png, "image/png"));
        await using var factory = RemoteMediaTestHost.Create(handler, settings: PermitTwo());
        var (http, csrf, adminId) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        var responses = new List<ImportResponse>();
        for (var i = 0; i < 5; i++)
        {
            responses.Add(await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, $"https://{Host}/c/{i}.png?token={Secret}", Ct));
        }

        Assert.Equal(2, responses.Count(r => r.Status == HttpStatusCode.Created));
        var limited = responses.Where(r => r.Status == HttpStatusCode.TooManyRequests).ToList();
        Assert.Equal(3, limited.Count);
        Assert.All(limited, r =>
        {
            Assert.Equal("rate-limited", r.Code);
            Assert.False(string.IsNullOrEmpty(r.Error));
            Assert.False(string.IsNullOrEmpty(r.RetryAfter));
        });
        Assert.Equal(2, handler.Requests.Count);

        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        var rateLimited = Assert.Single(audits, a => a.Action == AuditActions.MediaFetchFailed);
        Assert.Equal(ActorType.Operator, rateLimited.ActorType);
        Assert.Equal(adminId, rateLimited.ActorId);
        Assert.Equal("RemoteMedia", rateLimited.TargetType);
        Assert.Equal(TargetRateLimited, rateLimited.TargetId);
        using (var doc = JsonDocument.Parse(rateLimited.DetailsJson!))
        {
            var root = doc.RootElement;
            Assert.Equal("rate-limited", root.GetProperty("code").GetString());
            Assert.Equal(2, root.GetProperty("permitLimit").GetInt32());
            Assert.Equal(60, root.GetProperty("windowSeconds").GetInt32());
            Assert.True(root.GetProperty("retryAfterSeconds").GetInt32() >= 1);
        }

        // Criterio 2: nessun indirizzo, host, percorso, query o corpo nella voce del 429.
        Assert.DoesNotContain(Host, rateLimited.DetailsJson!, StringComparison.Ordinal);
        Assert.DoesNotContain("/c/", rateLimited.DetailsJson!, StringComparison.Ordinal);
        Assert.All(audits, a =>
        {
            Assert.DoesNotContain(Secret, a.DetailsJson ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain(Secret, a.TargetId ?? string.Empty, StringComparison.Ordinal);
        });

        foreach (var record in factory.Logs.GetSnapshot())
        {
            Assert.DoesNotContain(Secret, record.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(Secret, record.Exception?.ToString() ?? string.Empty, StringComparison.Ordinal);
            if (record.Id.Id is >= 1510 and <= 1512)
            {
                Assert.DoesNotContain(Host, record.Message, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    [Trait("Req", "NF-06")]
    [Trait("Req", "D-35")]
    public async Task AuditWriterThrows_ResponseStill429WithBodyAndRetryAfter_AndWarningLogged()
    {
        var png = TestImageFactory.CreatePng(64, 64);
        var handler = new FakeRemoteHandler(_ => FakeRemoteHandler.Image(png, "image/png"));
        await using var factory = RemoteMediaTestHost.Create(handler, settings: PermitTwo());
        factory.WithServices(services =>
        {
            services.RemoveAll<IAuditWriter>();
            services.AddScoped<IAuditWriter, ThrowingOnRateLimitAuditWriter>();
        });
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        for (var i = 0; i < 2; i++)
        {
            var ok = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, $"https://{Host}/c/{i}.png?token={Secret}", Ct);
            Assert.Equal(HttpStatusCode.Created, ok.Status);
        }

        var limited = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, $"https://{Host}/c/9.png?token={Secret}", Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.Status);
        Assert.Equal("rate-limited", limited.Code);
        Assert.Equal("Troppi scaricamenti in poco tempo. Riprova tra qualche secondo.", limited.Error);
        Assert.False(string.IsNullOrEmpty(limited.RetryAfter));

        var logs = factory.Logs.GetSnapshot();
        var failed = Assert.Single(logs, r => r.Id.Id == 1511);
        Assert.Equal("RemoteFetchRateLimitAuditFailed", failed.Id.Name);
        Assert.DoesNotContain(Host, failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, failed.Exception?.ToString() ?? string.Empty, StringComparison.Ordinal);

        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.DoesNotContain(audits, a => a.Action == AuditActions.MediaFetchFailed);
    }

    /// <summary>Registro reale, tranne per la voce del 429, che fallisce.</summary>
    private sealed class ThrowingOnRateLimitAuditWriter : IAuditWriter
    {
        private readonly AuditWriter _inner;

        public ThrowingOnRateLimitAuditWriter(UnderdomeDbContext db, TimeProvider time)
        {
            _inner = new AuditWriter(db, time);
        }

        public Task<Guid> WriteAsync(
            Actor actor,
            string action,
            string? targetType = null,
            string? targetId = null,
            object? details = null,
            CancellationToken cancellationToken = default)
        {
            if (string.Equals(targetId, TargetRateLimited, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Registro non disponibile (test).");
            }

            return _inner.WriteAsync(actor, action, targetType, targetId, details, cancellationToken);
        }
    }
}
