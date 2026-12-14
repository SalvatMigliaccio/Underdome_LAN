using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Verifica qa-engineer del piano 029 (sessioni del pannello): casi non coperti dai test dell'implementatore.
// Req: SC-14.
public sealed class QaPanelSessionHardeningTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Dictionary<string, string?> QuietBackgroundSettings() => new()
    {
        ["AccessRequests:SweepIntervalSeconds"] = "3600",
        ["Agents:OfflineAfterSeconds"] = "3600",
        ["Agents:PresenceCheckSeconds"] = "3600",
    };

    // Piano 029, criterio 5: l'upgrade WebSocket di /hubs/panel (senza header personalizzati) non e' attivita'.
    [Fact]
    [Trait("Req", "SC-14")]
    public async Task HubWebSocketUpgrade_AfterTimeAdvance_DoesNotUpdateLastSeenAt_AndSessionStillExpires()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock, extraSettings: QuietBackgroundSettings());
        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Nadia", "246810", OperatorRole.Operator);

        var (http, _, cookie) = await FakePanelClient.LoginAsync(factory, op.Id, "246810");
        using var _ = http;

        // Connessione (upgrade WebSocket, SkipNegotiation) 10 minuti dopo il login.
        clock.Advance(TimeSpan.FromMinutes(10));
        await using (var panel = await FakePanelClient.ConnectAsync(factory, cookie))
        {
            await PanelAuthTestHost.WaitForPanelConnectionsAsync(factory, c => c.Count == 1);

            var lastSeen = await PanelAuthTestHost.WithDbAsync(factory, db => db.PanelSessions.Select(s => s.LastSeenAt).SingleAsync(Ct));
            Assert.Equal(TestData.T0, lastSeen);
        }

        // Una riconnessione a T0+14 non sposta la scadenza: a T0+15 la sessione e' scaduta.
        clock.Advance(TimeSpan.FromMinutes(4));
        await using (var reconnect = await FakePanelClient.ConnectAsync(factory, cookie))
        {
            await PanelAuthTestHost.WaitForPanelConnectionsAsync(factory, c => c.Count == 1);
            var lastSeen = await PanelAuthTestHost.WithDbAsync(factory, db => db.PanelSessions.Select(s => s.LastSeenAt).SingleAsync(Ct));
            Assert.Equal(TestData.T0, lastSeen);
        }

        clock.Advance(TimeSpan.FromMinutes(1));
        using var me = await http.GetAsync("/api/auth/me", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    // Piano 029, par. 5.3: regola dei percorsi non interattivi (segmenti, non prefisso di stringa).
    [Theory]
    [Trait("Req", "SC-14")]
    [InlineData("GET", "/hubs/panel", null, true)]
    [InlineData("POST", "/hubs/panel/negotiate", null, true)]
    [InlineData("GET", "/HUBS/Panel", null, true)]
    [InlineData("GET", "/hubs/panelx", null, false)]
    [InlineData("GET", "/hubs/agent", null, false)]
    [InlineData("GET", "/api/media/abc", null, true)]
    [InlineData("POST", "/api/media/abc", null, false)]
    [InlineData("GET", "/api/stations", "1", true)]
    [InlineData("GET", "/api/stations", " 1 ", true)]
    [InlineData("GET", "/api/stations", "0", false)]
    [InlineData("GET", "/api/stations", "true", false)]
    [InlineData("GET", "/api/stations", null, false)]
    public void IsNonInteractiveRequest_FollowsPlan029Rules(string method, string path, string? backgroundHeader, bool expected)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        if (backgroundHeader is not null)
        {
            context.Request.Headers[PanelAuthentication.BackgroundHeaderName] = backgroundHeader;
        }

        Assert.Equal(expected, PanelAuthentication.IsNonInteractiveRequest(context.Request));
        Assert.Equal("/hubs/panel", PanelHub.HubPath);
    }
}
