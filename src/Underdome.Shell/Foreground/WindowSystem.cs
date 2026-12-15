using Underdome.Shell.Interop;

namespace Underdome.Shell.Foreground;

/// <summary>
/// Letture sulle finestre e unica azione ammessa (<c>WM_CLOSE</c>), dietro un'interfaccia per i test (piano 042, par. 5.6-5.7).
/// </summary>
// Req: AG-04, AG-10, AG-11, AG-12
internal interface IWindowSystem
{
    /// <summary>Processo della finestra in primo piano, o <see langword="null"/>.</summary>
    int? GetForegroundProcessId();

    /// <summary>Finestre di primo livello.</summary>
    IReadOnlyList<IntPtr> EnumerateTopLevelWindows();

    bool IsVisible(IntPtr window);

    /// <summary>Processo proprietario della finestra, o <see langword="null"/>.</summary>
    int? GetProcessId(IntPtr window);

    /// <summary>Sessione Windows del processo, o <see langword="null"/>.</summary>
    int? GetSessionId(int processId);

    /// <summary>Manda <c>WM_CLOSE</c> alla finestra.</summary>
    bool RequestClose(IntPtr window);
}

/// <summary>Implementazione con le API native ammesse.</summary>
internal sealed class NativeWindowSystem : IWindowSystem
{
    public int? GetForegroundProcessId() => NativeProcesses.TryGetForegroundProcessId();

    public IReadOnlyList<IntPtr> EnumerateTopLevelWindows() => NativeProcesses.EnumerateTopLevelWindows();

    public bool IsVisible(IntPtr window) => NativeProcesses.IsWindowVisible(window);

    public int? GetProcessId(IntPtr window) => NativeProcesses.TryGetWindowProcessId(window);

    public int? GetSessionId(int processId) => NativeProcesses.TryGetSessionId(processId);

    public bool RequestClose(IntPtr window) => NativeProcesses.RequestClose(window);
}
