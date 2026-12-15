namespace Underdome.Shell.Foreground;

/// <summary>
/// Chiusura ordinata (piano 042, par. 5.7; Q73): manda <c>WM_CLOSE</c> alle finestre di primo livello visibili dei processi
/// indicati dall'agente, nella stessa sessione della shell, mai alla shell stessa. È ciò che farebbe la X della finestra:
/// nessun altro messaggio, nessuna terminazione (AG-10, AG-11).
/// </summary>
// Req: AG-10, AG-11
internal sealed class WindowCloser
{
    private readonly IWindowSystem _windows;
    private readonly int _shellProcessId;
    private readonly int? _shellSessionId;

    public WindowCloser(IWindowSystem windows, int shellProcessId, int? shellSessionId)
    {
        _windows = windows;
        _shellProcessId = shellProcessId;
        _shellSessionId = shellSessionId;
    }

    /// <summary>Finestre a cui è stato mandato <c>WM_CLOSE</c>.</summary>
    public int CloseWindowsOf(IReadOnlyCollection<int> processIds)
    {
        ArgumentNullException.ThrowIfNull(processIds);
        if (processIds.Count == 0 || _shellSessionId is not { } shellSession)
        {
            return 0;
        }

        var targets = processIds.Where(pid => pid > 0 && pid != _shellProcessId).ToHashSet();
        if (targets.Count == 0)
        {
            return 0;
        }

        var sessions = new Dictionary<int, int?>();
        var signalled = 0;
        foreach (var window in _windows.EnumerateTopLevelWindows())
        {
            if (_windows.GetProcessId(window) is not { } pid || pid == _shellProcessId || !targets.Contains(pid))
            {
                continue;
            }

            if (!_windows.IsVisible(window))
            {
                continue;
            }

            if (!sessions.TryGetValue(pid, out var session))
            {
                session = _windows.GetSessionId(pid);
                sessions[pid] = session;
            }

            if (session != shellSession)
            {
                continue;
            }

            if (_windows.RequestClose(window))
            {
                signalled++;
            }
        }

        return signalled;
    }
}
