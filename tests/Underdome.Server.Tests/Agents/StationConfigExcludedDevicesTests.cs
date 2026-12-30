using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Agents;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Panel.Endpoints;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Panel;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Agents;

// Req: FE-07, PN-13, NF-09, NF-04, AG-02, TR-01, TR-02 - elenco dei dispositivi di input esclusi in StationConfig
// (Hello e ConfigChanged), JSON non valido tollerato, compatibilita' del campo in coda (piano 057, criteri 1-5).
public sealed class StationConfigExcludedDevicesTests
{
    private static readonly string[] FanatecDevices = ["Fanatec", "ClubSport"];
    private static readonly string[] UpdatedDevices = ["Fanatec Wheel Base", "Fanatec Pedals"];
    private static readonly string[] GenericPadDevices = ["Generic Pad"];
    private static readonly JsonSerializerOptions SignalROptions = new(JsonSerializerDefaults.Web);

    /// <summary>Copia di <see cref="StationConfig"/> com'era in M4, senza il campo in coda (criterio 4).</summary>
    private sealed record StationConfigM4(
        int StationNumber,
        string DisplayName,
        string ProfileName,
        string OverlayCombo,
        long RateCentsPerHour,
        int MinimumMinutes,
        int HeartbeatIntervalSeconds);

    // Criteri 1 e 5.
    [Fact]
    [Trait("Req", "FE-07")]
    [Trait("Req", "PN-13")]
    [Trait("Req", "TR-01")]
    [Trait("Req", "TR-02")]
    public async Task Hello_ReturnsProfileExcludedDevicesInSavedOrder_RateAndMinimumUnchanged()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);

        var enrolled = await FakeAgent.EnrollAsync(factory, 11, "aa:bb:cc:dd:ee:11");
        await SetProfileDevicesJsonAsync(factory, enrolled.StationId, "[]");

        HelloResponse before;
        await using (var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token))
        {
            before = await agent.HelloAsync(mac: "aa:bb:cc:dd:ee:11");
        }

        Assert.NotNull(before.Config.ExcludedInputDevices);
        Assert.Empty(before.Config.ExcludedInputDevices);

        await SetProfileDevicesJsonAsync(factory, enrolled.StationId, JsonSerializer.Serialize(FanatecDevices));

        await using var agent2 = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        var after = await agent2.HelloAsync(mac: "aa:bb:cc:dd:ee:11");

        Assert.Equal(FanatecDevices, after.Config.ExcludedInputDevices);
        Assert.Equal(before.Config.RateCentsPerHour, after.Config.RateCentsPerHour);
        Assert.Equal(before.Config.MinimumMinutes, after.Config.MinimumMinutes);
        Assert.Equal(400, after.Config.RateCentsPerHour);
        Assert.Equal(30, after.Config.MinimumMinutes);
    }

    // Criterio 3.
    [Fact]
    [Trait("Req", "FE-07")]
    [Trait("Req", "NF-04")]
    public async Task Hello_InvalidProfileJson_EmptyListWarningWithoutContent_HelloSucceeds()
    {
        const string invalidJson = "{non json";
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);

        var enrolled = await FakeAgent.EnrollAsync(factory, 11, "aa:bb:cc:dd:ee:11");
        var profileId = await SetProfileDevicesJsonAsync(factory, enrolled.StationId, invalidJson);

        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        var hello = await agent.HelloAsync(mac: "aa:bb:cc:dd:ee:11");

        Assert.NotNull(hello.Config.ExcludedInputDevices);
        Assert.Empty(hello.Config.ExcludedInputDevices);
        Assert.Equal(11, hello.Config.StationNumber);

        var logs = factory.Logs.GetSnapshot();
        var warnings = logs.Where(r => r.Id.Name == "StationProfileExcludedDevicesInvalid").ToList();
        Assert.NotEmpty(warnings);
        Assert.All(warnings, r => Assert.Contains(profileId.ToString(), r.Message, StringComparison.Ordinal));
        Assert.DoesNotContain(logs, r => r.Message.Contains("non json", StringComparison.Ordinal)
            || (r.StructuredState?.ToString() ?? string.Empty).Contains("non json", StringComparison.Ordinal));
    }

    // Criterio 3 (limiti): voci vuote scartate, voci oltre i limiti del pannello scartate con avviso.
    [Fact]
    [Trait("Req", "FE-07")]
    [Trait("Req", "NF-04")]
    public async Task Hello_EntriesBeyondPanelLimits_AreDiscardedWithWarning()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);

        var tooLong = new string('x', ConfigEndpoints.MaxExcludedDeviceLength + 1);
        var entries = new List<string> { "  ", "Fanatec", tooLong };
        entries.AddRange(Enumerable.Range(0, ConfigEndpoints.MaxExcludedDevicesCount + 5).Select(i => $"Dev{i}"));

        var enrolled = await FakeAgent.EnrollAsync(factory, 11, "aa:bb:cc:dd:ee:11");
        await SetProfileDevicesJsonAsync(factory, enrolled.StationId, JsonSerializer.Serialize(entries));

        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        var hello = await agent.HelloAsync(mac: "aa:bb:cc:dd:ee:11");

        var devices = hello.Config.ExcludedInputDevices;
        Assert.NotNull(devices);
        Assert.Equal(ConfigEndpoints.MaxExcludedDevicesCount, devices.Count);
        Assert.Equal("Fanatec", devices[0]);
        Assert.DoesNotContain(tooLong, devices);
        Assert.Contains(factory.Logs.GetSnapshot(), r => r.Id.Name == "StationProfileExcludedDevicesInvalid");
    }

    // Criterio 2: PUT del profilo con 2 postazioni online e 1 offline; poi cambio profilo della postazione 11.
    [Fact]
    [Trait("Req", "FE-07")]
    [Trait("Req", "PN-13")]
    [Trait("Req", "NF-09")]
    public async Task ProfileUpdateAndAssignment_SendConfigChangedWithExcludedDevices()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = Sessions.SessionTestHelpers.CreateHost(time, new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Panel:Auth:Pbkdf2Iterations"] = PanelAuthTestHost.FastTestIterations.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });
        var ct = TestContext.Current.CancellationToken;

        var admin = await PanelAuthTestHost.SeedOperatorAsync(factory, "Max", "123456", OperatorRole.Admin);
        var (simProfileId, normalProfileId) = await factory.WithDbAsync(async db =>
        {
            var profiles = await db.StationProfiles.AsNoTracking().ToListAsync(ct);
            return (profiles.Single(p => p.Name == "Simulatore").Id, profiles.Single(p => p.Name == "Normale").Id);
        });

        // Postazioni 10 e 11 online con il profilo Simulatore, 9 registrata ma offline con lo stesso profilo,
        // 1 online con il profilo Normale.
        var (station10Id, agent10) = await Sessions.SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 10, ct);
        await using var _a10 = agent10;
        var (station11Id, agent11) = await Sessions.SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 11, ct);
        await using var _a11 = agent11;
        var (_, agent1) = await Sessions.SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _a1 = agent1;
        var offline = await FakeAgent.EnrollAsync(factory, 9, "AA-BB-CC-DD-EE-09");
        await factory.WithDbAsync(db => db.Stations
            .Where(s => s.Id == station10Id || s.Id == station11Id || s.Id == offline.StationId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.ProfileId, simProfileId), ct));
        DrainConfigs(agent1, agent10, agent11);

        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, admin.Id, "123456");
        using var _http = http;

        using (var req = Put($"/api/profiles/{simProfileId}", csrf, new
        {
            name = "Simulatore",
            overlayCombo = "LB+RB+Back",
            excludedInputDevices = UpdatedDevices,
        }))
        using (var res = await http.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        var cfg10 = await WaitForConfigAsync(agent10, c => c.ExcludedInputDevices is { Count: > 0 }, ct);
        var cfg11 = await WaitForConfigAsync(agent11, c => c.ExcludedInputDevices is { Count: > 0 }, ct);
        Assert.Equal(UpdatedDevices, cfg10.ExcludedInputDevices);
        Assert.Equal(UpdatedDevices, cfg11.ExcludedInputDevices);
        Assert.Empty(agent1.Configs);
        Assert.DoesNotContain(factory.Logs.GetSnapshot(), r => r.Id.Name == "ConfigNotificationFailed");

        // Cambio profilo della postazione 11: Normale (elenco vuoto), poi di nuovo Simulatore.
        await factory.WithDbAsync(db => db.StationProfiles
            .Where(p => p.Id == normalProfileId)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.ExcludedInputDevicesJson, "[\"Generic Pad\"]"), ct));
        DrainConfigs(agent1, agent10, agent11);

        using (var req = Put($"/api/stations/{station11Id}/profile", csrf, new { profileId = normalProfileId, displayName = "PC 11" }))
        using (var res = await http.SendAsync(req, ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        var reassigned = await WaitForConfigAsync(agent11, c => c.ProfileName == "Normale", ct);
        Assert.Equal(GenericPadDevices, reassigned.ExcludedInputDevices);
        Assert.Empty(agent10.Configs);
        Assert.Empty(agent1.Configs);
    }

    // Criterio 4.
    [Fact]
    [Trait("Req", "AG-02")]
    [Trait("Req", "FE-07")]
    public void StationConfig_TrailingField_IsBackwardAndForwardCompatible()
    {
        foreach (var options in new[] { JsonDefaults.Options, SignalROptions })
        {
            // JSON di M4 (senza il campo) letto con il record nuovo -> null.
            var m4 = new StationConfigM4(11, "PC 11", "Simulatore", "Guide", 400, 30, 10);
            var m4Json = JsonSerializer.Serialize(m4, options);
            Assert.DoesNotContain("excludedInputDevices", m4Json, StringComparison.OrdinalIgnoreCase);
            var asNew = JsonSerializer.Deserialize<StationConfig>(m4Json, options);
            Assert.NotNull(asNew);
            Assert.Null(asNew.ExcludedInputDevices);
            Assert.Equal(400, asNew.RateCentsPerHour);

            // JSON nuovo (con il campo) letto con la copia del record di M4 -> riuscito, campo ignorato.
            var current = new StationConfig(11, "PC 11", "Simulatore", "Guide", 400, 30, 10, FanatecDevices);
            var currentJson = JsonSerializer.Serialize(current, options);
            Assert.Contains("\"excludedInputDevices\":[\"Fanatec\",\"ClubSport\"]", currentJson, StringComparison.Ordinal);
            var asOld = JsonSerializer.Deserialize<StationConfigM4>(currentJson, options);
            Assert.Equal(m4, asOld);

            // Andata e ritorno del record nuovo.
            var roundTrip = JsonSerializer.Deserialize<StationConfig>(currentJson, options);
            Assert.NotNull(roundTrip);
            Assert.Equal(FanatecDevices, roundTrip.ExcludedInputDevices);
        }
    }

    private static async Task<Guid> SetProfileDevicesJsonAsync(UnderdomeServerFactory factory, Guid stationId, string json)
        => await factory.WithDbAsync(async db =>
        {
            var profileId = await db.Stations.AsNoTracking().Where(s => s.Id == stationId).Select(s => s.ProfileId).SingleAsync();
            await db.StationProfiles.Where(p => p.Id == profileId)
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.ExcludedInputDevicesJson, json));
            return profileId;
        });

    private static void DrainConfigs(params FakeAgent[] agents)
    {
        foreach (var agent in agents)
        {
            while (agent.Configs.TryDequeue(out _))
            {
            }
        }
    }

    private static HttpRequestMessage Put(string url, string csrf, object body)
    {
        var req = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(body) };
        req.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
        return req;
    }

    private static async Task<StationConfig> WaitForConfigAsync(FakeAgent agent, Func<StationConfig, bool> predicate, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            while (agent.Configs.TryDequeue(out var cfg))
            {
                if (predicate(cfg))
                {
                    return cfg;
                }
            }

            await Task.Delay(25, ct);
        }

        throw new TimeoutException("ConfigChanged atteso non ricevuto dall'agente entro 5 secondi.");
    }
}
