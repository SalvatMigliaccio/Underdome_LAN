using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Stations;

// Req: CV-01, AG-02 - StationQueries combina database e StationPresenceTracker (piano 011, par. 5.7).
public sealed class StationQueriesTests
{
    [Fact]
    [Trait("Req", "CV-01")]
    [Trait("Req", "AG-02")]
    public async Task GetAndListStations_CombineDatabaseStateAndPresence()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;

        // Prima di qualsiasi connessione: tutte Offline, in stato Off, ordinate per numero.
        using (var scope = factory.Services.CreateScope())
        {
            var queries = scope.ServiceProvider.GetRequiredService<IStationQueries>();
            var list = await queries.ListStationsAsync(ct);
            Assert.Equal(11, list.Count);
            Assert.Equal(Enumerable.Range(1, 11), list.Select(s => s.Number));
            Assert.All(list, s =>
            {
                Assert.Equal(StationState.Off, s.State);
                Assert.Equal(ConnectivityState.Offline, s.Connectivity);
            });
            Assert.Null(await queries.GetStationAsync(999, ct));
        }

        // Postazione 1 si collega, manda Hello, transita in Booting e manda un Heartbeat.
        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();

        using (var scope = factory.Services.CreateScope())
        {
            var state = scope.ServiceProvider.GetRequiredService<IStationStateService>();
            var res = await state.ApplyAsync(enrolled.StationId, StationTrigger.AgentStarted, Actor.Agent(enrolled.StationId), null, ct);
            Assert.True(res.IsSuccess);
        }

        time.Advance(TimeSpan.FromSeconds(4));
        await agent.HeartbeatAsync(StationState.Booting);

        using (var scope = factory.Services.CreateScope())
        {
            var queries = scope.ServiceProvider.GetRequiredService<IStationQueries>();
            var view = await queries.GetStationAsync(1, ct);
            Assert.NotNull(view);
            Assert.Equal(enrolled.StationId, view.Id);
            Assert.Equal(1, view.Number);
            Assert.Equal(StationState.Booting, view.State);
            Assert.Equal(ConnectivityState.Online, view.Connectivity);
            Assert.Equal(TestData.T0.AddSeconds(4), view.LastSeenAt);
        }
    }
}
