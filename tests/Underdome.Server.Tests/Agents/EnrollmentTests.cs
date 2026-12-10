using System.Buffers.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Agents;
using Underdome.Server.Agents;
using Underdome.Server.Persistence;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Agents;

// Req: SC-13 - POST /agent/enroll con codice monouso (piano 010, par. 5.3; criteri 1, 2, 3).
public sealed class EnrollmentTests
{
    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "WL-01")]
    public async Task Enroll_ValidCode_Returns256BitTokenStoresOnlyHashAndConsumesCode()
    {
        await using var factory = new UnderdomeServerFactory();
        var code = await FakeAgent.CreateCodeAsync(factory, 4);

        var (status, body, cacheControl) = await FakeAgent.PostEnrollAsync(factory, new EnrollRequest(code.ToLowerInvariant(), "aa:bb:cc:dd:ee:04", "1.2.3"));

        Assert.Equal(StatusCodes.Status200OK, status);
        Assert.Equal("no-store", cacheControl);
        var response = JsonSerializer.Deserialize<EnrollResponse>(body, JsonDefaults.Options)!;
        Assert.Equal(4, response.StationNumber);
        Assert.Equal(43, response.Token.Length);
        Assert.Equal(32, Base64Url.DecodeFromChars(response.Token).Length);

        var station = await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Number == 4));
        Assert.Equal(response.StationId, station.Id);
        Assert.Equal(AgentCredentials.HashToken(response.Token), station.AgentTokenHash);
        Assert.NotNull(station.TokenIssuedAt);
        Assert.Null(station.EnrollmentCodeHash);
        Assert.Null(station.EnrollmentCodeExpiresAt);
        Assert.Equal("AA-BB-CC-DD-EE-04", station.MacAddress);
        Assert.Equal("1.2.3", station.AgentVersion);
        Assert.Equal(0, station.LastAgentSequence);

        // Monouso: lo stesso codice non vale una seconda volta.
        var (second, secondBody, _) = await FakeAgent.PostEnrollAsync(factory, new EnrollRequest(code, "aa:bb:cc:dd:ee:04", "1.2.3"));
        Assert.Equal(StatusCodes.Status401Unauthorized, second);
        Assert.Empty(secondBody);

        var enrolled = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.Action == AuditActions.AgentEnrolled).ToListAsync());
        Assert.Single(enrolled);
        Assert.Equal(station.Id.ToString(), enrolled[0].TargetId);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Enroll_WrongAndExpiredCode_SameEmpty401AndAuditedWithIp()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var expired = await FakeAgent.CreateCodeAsync(factory, 2);
        time.Advance(TimeSpan.FromMinutes(11));

        var wrong = await FakeAgent.PostEnrollAsync(factory, new EnrollRequest("ZZZZ-ZZZZ", "AA-BB-CC-DD-EE-02", "1.0"), "192.168.1.31");
        var late = await FakeAgent.PostEnrollAsync(factory, new EnrollRequest(expired, "AA-BB-CC-DD-EE-02", "1.0"), "192.168.1.31");

        Assert.Equal(StatusCodes.Status401Unauthorized, wrong.Status);
        Assert.Equal(wrong.Status, late.Status);
        Assert.Equal(wrong.Body, late.Body);
        Assert.Empty(wrong.Body);
        Assert.Equal("no-store", late.CacheControl);

        var failures = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.Action == AuditActions.AgentEnrollFailed).ToListAsync());
        Assert.Equal(2, failures.Count);
        Assert.All(failures, f => Assert.Contains("192.168.1.31", f.DetailsJson, StringComparison.Ordinal));
        Assert.Null(await factory.WithDbAsync(db => db.Stations.AsNoTracking().Where(s => s.Number == 2).Select(s => s.AgentTokenHash).SingleAsync()));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Enroll_SixAttemptsInOneMinuteFromSameIp_SixthIs429()
    {
        await using var factory = new UnderdomeServerFactory();
        var request = new EnrollRequest("ZZZZ-ZZZZ", "AA-BB-CC-DD-EE-02", "1.0");

        var statuses = new List<int>();
        for (var i = 0; i < 6; i++)
        {
            statuses.Add((await FakeAgent.PostEnrollAsync(factory, request, "192.168.1.40")).Status);
        }

        Assert.Equal(Enumerable.Repeat(StatusCodes.Status401Unauthorized, 5), statuses.Take(5));
        Assert.Equal(StatusCodes.Status429TooManyRequests, statuses[5]);

        // Il limite e' per IP: un'altra postazione non e' bloccata.
        Assert.Equal(StatusCodes.Status401Unauthorized, (await FakeAgent.PostEnrollAsync(factory, request, "192.168.1.41")).Status);
    }

    [Theory]
    [Trait("Req", "SC-13")]
    [InlineData("{\"code\":\"ABCD-EFGH\",\"macAddress\":\"01-00-5E-00-00-01\",\"agentVersion\":\"1.0\"}")]
    [InlineData("{\"code\":\"ABCD-EFG\",\"macAddress\":\"AA-BB-CC-DD-EE-01\",\"agentVersion\":\"1.0\"}")]
    [InlineData("{\"code\":\"ABCD-EFGH\",\"macAddress\":\"AA-BB-CC-DD-EE-01\",\"agentVersion\":\"123456789012345678901234567890123\"}")]
    [InlineData("{\"code\":\"ABCD-EFGH\",\"macAddress\":\"AA-BB-CC-DD-EE-01\",\"agentVersion\":\"1.0\\r\\nFAKE LOG\"}")]
    [InlineData("{\"code\":\"ABCD-EFGH\",\"macAddress\":\"AA-BB-CC-DD-EE-01\",\"agentVersion\":\"\\u001b[31m1.0\"}")]
    [InlineData("{\"code\":\"ABCD-EFGH\",\"macAddress\":\"AA-BB-CC-DD-EE-01\"}")]
    [InlineData("non json")]
    [InlineData("null")]
    public async Task Enroll_MalformedRequest_Returns400(string json)
    {
        await using var factory = new UnderdomeServerFactory();

        var (status, _, cacheControl) = await FakeAgent.PostEnrollAsync(factory, json);

        Assert.Equal(StatusCodes.Status400BadRequest, status);
        Assert.Equal("no-store", cacheControl);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Reenroll_InvalidatesPreviousTokenAndClosesItsConnection()
    {
        await using var factory = new UnderdomeServerFactory();
        var first = await FakeAgent.EnrollAsync(factory, 5);
        await using var agentA = await FakeAgent.ConnectAsync(factory, first.Token);
        await agentA.HelloAsync();

        var second = await FakeAgent.EnrollAsync(factory, 5);

        Assert.True(await agentA.WaitClosedAsync(), "la connessione con il token precedente deve chiudersi");
        await using var retryA = FakeAgent.Create(factory, first.Token);
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => retryA.Connection.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains("401", refused.Message, StringComparison.Ordinal);

        await using var agentB = await FakeAgent.ConnectAsync(factory, second.Token);
        var hello = await agentB.HelloAsync();
        Assert.Equal(5, hello.Config.StationNumber);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-04")]
    public async Task Enroll_MultiIpBeyondGlobalPermitLimit_Returns429()
    {
        await using var factory = new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?>
        {
            ["Agents:EnrollRateLimit:PermitLimit"] = "3",
            ["Agents:EnrollRateLimit:GlobalPermitLimit"] = "7",
        });
        var request = new EnrollRequest("ZZZZ-ZZZZ", "AA-BB-CC-DD-EE-02", "1.0");

        // Un singolo IP rumoroso si ferma a 3 e non consuma il budget globale con i tentativi rifiutati.
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(StatusCodes.Status401Unauthorized, (await FakeAgent.PostEnrollAsync(factory, request, "192.168.1.200")).Status);
        }

        Assert.Equal(StatusCodes.Status429TooManyRequests, (await FakeAgent.PostEnrollAsync(factory, request, "192.168.1.200")).Status);
        Assert.Equal(StatusCodes.Status429TooManyRequests, (await FakeAgent.PostEnrollAsync(factory, request, "192.168.1.200")).Status);

        // Altri IP consumano i 4 permessi globali rimasti (totale 7).
        for (var i = 1; i <= 4; i++)
        {
            Assert.Equal(StatusCodes.Status401Unauthorized, (await FakeAgent.PostEnrollAsync(factory, request, $"192.168.1.{200 + i}")).Status);
        }

        // L'ottavo tentativo da un nuovo IP supera il limite globale -> 429.
        Assert.Equal(StatusCodes.Status429TooManyRequests, (await FakeAgent.PostEnrollAsync(factory, request, "192.168.1.250")).Status);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Enroll_DisabledStation_Returns401AndLeavesStationUnchanged()
    {
        await using var factory = new UnderdomeServerFactory();
        var code = await FakeAgent.CreateCodeAsync(factory, 9);
        var originalHash = await factory.WithDbAsync(db => db.Stations.AsNoTracking()
            .Where(s => s.Number == 9)
            .Select(s => s.EnrollmentCodeHash)
            .SingleAsync());
        await factory.WithDbAsync(db => db.Stations
            .Where(s => s.Number == 9)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.IsEnabled, false)));

        var (status, body, _) = await FakeAgent.PostEnrollAsync(factory, new EnrollRequest(code, "AA-BB-CC-DD-EE-09", "1.0"), "192.168.1.99");

        Assert.Equal(StatusCodes.Status401Unauthorized, status);
        Assert.Empty(body);
        var station = await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Number == 9));
        Assert.Null(station.AgentTokenHash);
        Assert.Equal(originalHash, station.EnrollmentCodeHash);
    }
}
