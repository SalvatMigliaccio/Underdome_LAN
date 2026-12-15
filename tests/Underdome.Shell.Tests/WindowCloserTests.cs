using Underdome.Shell.Foreground;
using Underdome.Shell.Tests.Support;

namespace Underdome.Shell.Tests;

// Req: AG-10, AG-11 - piano 042, par. 5.7, criterio 7 (Q73).
public sealed class WindowCloserTests
{
    private const int ShellPid = 999;
    private const int ShellSession = 2;

    [Fact]
    [Trait("Req", "AG-10")]
    public void CloseWindowsOf_OnlyVisibleWindowsOfListedProcessesInSameSession()
    {
        var windows = new FakeWindowSystem();
        windows.Windows.Add(new FakeWindow(1, 10, Visible: true));
        windows.Windows.Add(new FakeWindow(2, 10, Visible: false));
        windows.Windows.Add(new FakeWindow(3, 20, Visible: true));
        windows.Windows.Add(new FakeWindow(4, ShellPid, Visible: true));
        windows.Windows.Add(new FakeWindow(5, 30, Visible: true));
        windows.Sessions[10] = ShellSession;
        windows.Sessions[20] = ShellSession;
        windows.Sessions[30] = 0;
        windows.Sessions[ShellPid] = ShellSession;

        var count = new WindowCloser(windows, ShellPid, ShellSession).CloseWindowsOf([10, ShellPid, 30]);

        Assert.Equal(1, count);
        Assert.Equal([(IntPtr)1], windows.Closed);
    }

    [Fact]
    [Trait("Req", "AG-10")]
    public void CloseWindowsOf_ShellSessionUnknown_ClosesNothing()
    {
        var windows = new FakeWindowSystem();
        windows.Windows.Add(new FakeWindow(1, 10, Visible: true));
        windows.Sessions[10] = ShellSession;

        Assert.Equal(0, new WindowCloser(windows, ShellPid, shellSessionId: null).CloseWindowsOf([10]));
        Assert.Empty(windows.Closed);
    }

    [Fact]
    [Trait("Req", "AG-10")]
    public void CloseWindowsOf_ProcessSessionUnknown_Skipped()
    {
        var windows = new FakeWindowSystem();
        windows.Windows.Add(new FakeWindow(1, 10, Visible: true));

        Assert.Equal(0, new WindowCloser(windows, ShellPid, ShellSession).CloseWindowsOf([10]));
    }

    [Fact]
    [Trait("Req", "AG-10")]
    public void CloseWindowsOf_EmptyList_ClosesNothing()
    {
        var windows = new FakeWindowSystem();
        windows.Windows.Add(new FakeWindow(1, 10, Visible: true));
        windows.Sessions[10] = ShellSession;

        Assert.Equal(0, new WindowCloser(windows, ShellPid, ShellSession).CloseWindowsOf([]));
    }
}
