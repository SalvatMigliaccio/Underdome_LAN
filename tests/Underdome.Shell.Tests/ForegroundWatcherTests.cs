using Underdome.Contracts.Shell;
using Underdome.Shell.Foreground;
using Underdome.Shell.Tests.Support;

namespace Underdome.Shell.Tests;

// Req: AG-04, FE-04 - piano 042, par. 5.6, criterio 6 (Q61).
public sealed class ForegroundWatcherTests
{
    [Fact]
    [Trait("Req", "AG-04")]
    public async Task PollAsync_ReportsOnlyChanges()
    {
        var windows = new FakeWindowSystem();
        foreach (var pid in new int?[] { 100, 100, 200, null, null })
        {
            windows.ForegroundSequence.Enqueue(pid);
        }

        var sent = new List<ShellMessage>();
        var watcher = new ForegroundWatcher(windows, m => { sent.Add(m); return Task.FromResult(true); });
        for (var i = 0; i < 5; i++)
        {
            await watcher.PollAsync();
        }

        Assert.Equal([100, 200, null], sent.Cast<ForegroundReport>().Select(r => r.ProcessId));
    }

    [Fact]
    [Trait("Req", "AG-04")]
    public async Task PollAsync_SendFailed_RetriedNextPoll()
    {
        var windows = new FakeWindowSystem();
        windows.ForegroundSequence.Enqueue(100);
        windows.ForegroundSequence.Enqueue(100);
        var succeed = false;
        var sent = new List<ShellMessage>();
        var watcher = new ForegroundWatcher(windows, m =>
        {
            if (succeed)
            {
                sent.Add(m);
            }

            return Task.FromResult(succeed);
        });

        Assert.False(await watcher.PollAsync());
        succeed = true;
        Assert.True(await watcher.PollAsync());
        Assert.Single(sent);
    }

    [Fact]
    [Trait("Req", "AG-04")]
    public async Task Reset_ResendsSameValue()
    {
        var windows = new FakeWindowSystem();
        windows.ForegroundSequence.Enqueue(100);
        windows.ForegroundSequence.Enqueue(100);
        var sent = new List<ShellMessage>();
        var watcher = new ForegroundWatcher(windows, m => { sent.Add(m); return Task.FromResult(true); });

        await watcher.PollAsync();
        watcher.Reset();
        await watcher.PollAsync();

        Assert.Equal(2, sent.Count);
    }
}
