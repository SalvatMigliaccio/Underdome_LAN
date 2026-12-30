using System.Diagnostics;
using System.Security.Principal;
using Underdome.Agent.Processes;

namespace Underdome.Agent.IntegrationTests;

// Req: AG-06, AG-11, SC-01 - piano 069, par. 5.1 e 5.3: processi reali sul PC di sviluppo (utente corrente, nessun SYSTEM).
[Collection(TestAppProcessesGroup.Name)]
public sealed class SessionHostProcessTests
{
    private static readonly string SessionHostPath = Path.Combine(AppContext.BaseDirectory, "Underdome.SessionHost.exe");
    private static readonly string TestAppPath = Path.Combine(AppContext.BaseDirectory, "Underdome.Agent.TestApp.exe");

    [Fact]
    [Trait("Req", "AG-06")]
    public async Task SessionHost_StaysAliveWithoutWindow_UntilKilled()
    {
        // Criterio 1 (Q112 = A): il segnaposto resta in esecuzione e non apre finestre.
        Assert.True(File.Exists(SessionHostPath), "Underdome.SessionHost.exe non copiato nell'output dei test.");
        using var process = Process.Start(new ProcessStartInfo(SessionHostPath) { UseShellExecute = false })!;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            process.Refresh();

            Assert.False(process.HasExited);
            Assert.Equal(IntPtr.Zero, process.MainWindowHandle);
        }
        finally
        {
            process.Kill();
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "AG-08")]
    public async Task Watch_OnCreationHandle_CompletesWhenProcessExits()
    {
        // Piano 069 (N-3): attesa sull'handle ricevuto (RegisterWaitForSingleObject), senza riaprire il processo per PID.
        using var process = Process.Start(new ProcessStartInfo(TestAppPath) { UseShellExecute = false })!;
        var waiter = new ProcessExitWaiter();
        using var watch = waiter.Watch(process.SafeHandle, process.Id);
        try
        {
            await Task.Delay(200, TestContext.Current.CancellationToken);
            Assert.False(watch.Exited.IsCompleted);
        }
        finally
        {
            process.Kill();
        }

        await watch.Exited.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(process.SafeHandle.IsClosed);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task Watch_Disposed_CountsAsExit_HandleStillOwnedByCaller()
    {
        using var process = Process.Start(new ProcessStartInfo(TestAppPath) { UseShellExecute = false })!;
        try
        {
            var watch = new ProcessExitWaiter().Watch(process.SafeHandle, process.Id);
            watch.Dispose();
            watch.Dispose();

            await watch.Exited.WaitAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
            Assert.False(process.SafeHandle.IsClosed);
            Assert.False(process.HasExited);
        }
        finally
        {
            process.Kill();
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task Inspector_ReadsPathSessionAndUserOnOneHandle()
    {
        // Piano 069, par. 5.3: un solo OpenProcess(QueryLimitedInformation | Synchronize) e letture sullo stesso handle.
        using var process = Process.Start(new ProcessStartInfo(TestAppPath) { UseShellExecute = false })!;
        try
        {
            using var inspected = new NativeProcessInspector().TryOpen(process.Id);
            Assert.NotNull(inspected);
            Assert.Equal(TestAppPath, inspected.ReadImagePath(), ignoreCase: true);
            using var current = Process.GetCurrentProcess();
            Assert.Equal(current.SessionId, inspected.ReadSessionId());
            using var identity = WindowsIdentity.GetCurrent();
            Assert.Equal(identity.User!.Value, inspected.ReadUserSid());

            using var watch = new ProcessExitWaiter().Watch(inspected.Handle, process.Id);
            process.Kill();
            await watch.Exited.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Inspector_MissingProcess_ReturnsNull()
    {
        Assert.Null(new NativeProcessInspector().TryOpen(0));
        Assert.Null(new NativeProcessInspector().TryOpen(int.MaxValue - 3));
    }
}
