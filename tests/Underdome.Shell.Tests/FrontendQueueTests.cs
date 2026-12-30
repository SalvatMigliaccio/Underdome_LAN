using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;
using Underdome.Shell.Bridge;

namespace Underdome.Shell.Tests;

// Req: FE-04, NF-03, NF-04 - piano 066, par. 5.4, criterio 6: coda dei messaggi con WebView2 sospeso.
public sealed class FrontendQueueTests
{
    private static SessionTickNotification Tick(long seconds) =>
        new(new SessionTick(Guid.Empty, true, false, seconds, 150, true, DateTimeOffset.UnixEpoch));

    [Fact]
    [Trait("Req", "FE-04")]
    public void Ticks_OnlyLastKept_MovedToEnd()
    {
        var queue = new FrontendQueue(3);
        var tick2 = Tick(2);

        queue.Enqueue(Tick(1));
        queue.Enqueue(new AgentLinkChanged(false));
        queue.Enqueue(tick2);

        Assert.Equal<ShellMessage>([new AgentLinkChanged(false), tick2], queue.Drain());
    }

    [Fact]
    [Trait("Req", "NF-04")]
    public void OverCapacity_DropsOldestNonLinkMessage()
    {
        var queue = new FrontendQueue(3);
        var catalog = new CatalogChangedNotification(8);
        var connectivity = new ConnectivityChanged(true);

        queue.Enqueue(new AgentLinkChanged(false));
        queue.Enqueue(new StateChanged(StationState.Ready, null));
        queue.Enqueue(catalog);
        queue.Enqueue(connectivity);

        Assert.Equal<ShellMessage>([new AgentLinkChanged(false), catalog, connectivity], queue.Drain());
    }

    // Rilavoro dopo la revisione M5: degli avvisi di collegamento resta solo l'ultimo, in fondo alla coda.
    [Fact]
    [Trait("Req", "NF-04")]
    public void LinkMessages_OnlyLastKept_MovedToEnd()
    {
        var queue = new FrontendQueue(2);

        queue.Enqueue(new AgentLinkChanged(false));
        queue.Enqueue(new AgentLinkChanged(true));
        queue.Enqueue(new AgentLinkChanged(false));

        Assert.Equal(1, queue.Count);
        Assert.Equal<ShellMessage>([new AgentLinkChanged(false)], queue.Drain());
        Assert.Equal(0, queue.Count);
        Assert.Empty(queue.Drain());
    }

    // Rilavoro dopo la revisione M5: agente che si riavvia di continuo con la pagina sospesa; la coda resta limitata e
    // l'ultimo stato segue i messaggi della connessione caduta e precede quelli della nuova.
    [Theory]
    [Trait("Req", "NF-04")]
    [Trait("Req", "NF-03")]
    [InlineData(true)]
    [InlineData(false)]
    public void ThousandLinkFlaps_BoundedAndOnlyLastStateInOrder(bool endConnected)
    {
        const int capacity = 8;
        var queue = new FrontendQueue(capacity);
        var before = new StateChanged(StationState.Ready, null);
        var oldConnection = new CatalogChangedNotification(1);
        queue.Enqueue(before);

        for (var i = 0; i < 1000; i++)
        {
            queue.Enqueue(new AgentLinkChanged(i % 2 == 0));
            Assert.True(queue.Count <= capacity);
        }

        queue.Enqueue(oldConnection);
        queue.Enqueue(new AgentLinkChanged(!endConnected));
        queue.Enqueue(new AgentLinkChanged(endConnected));
        var after = new ConnectivityChanged(true);
        queue.Enqueue(after);

        Assert.True(queue.Count <= capacity);
        Assert.Equal<ShellMessage>([before, oldConnection, new AgentLinkChanged(endConnected), after], queue.Drain());
    }

    [Fact]
    [Trait("Req", "FE-04")]
    public void Drain_KeepsArrivalOrder()
    {
        var queue = new FrontendQueue(256);
        ShellMessage[] messages = [new StateChanged(StationState.Ready, null), new AgentLinkChanged(true), new ConnectivityChanged(true)];

        foreach (var message in messages)
        {
            queue.Enqueue(message);
        }

        Assert.Equal(messages, queue.Drain());
    }
}
