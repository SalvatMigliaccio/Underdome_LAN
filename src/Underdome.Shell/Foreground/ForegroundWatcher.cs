using Underdome.Contracts.Shell;

namespace Underdome.Shell.Foreground;

/// <summary>
/// Lettura periodica della finestra in primo piano (piano 042, par. 5.6; Q61): <see cref="PollAsync"/> legge il processo
/// della finestra in primo piano e manda <c>foregroundReport</c> all'agente solo quando cambia. Se l'invio non riesce
/// (pipe giù) il valore si rimanda al giro successivo; <see cref="Reset"/> lo fa rimandare dopo una riconnessione.
/// Solo <c>GetForegroundWindow</c> e <c>GetWindowThreadProcessId</c>: nessun hook (AG-11, AG-12).
/// </summary>
// Req: AG-04, FE-04, AG-12, NF-03
internal sealed class ForegroundWatcher
{
    private readonly IWindowSystem _windows;
    private readonly Func<ShellMessage, Task<bool>> _send;
    private bool _hasReported;
    private int? _lastReported;

    public ForegroundWatcher(IWindowSystem windows, Func<ShellMessage, Task<bool>> send)
    {
        _windows = windows;
        _send = send;
    }

    /// <summary>Un giro di lettura; vero se è stato mandato un <c>foregroundReport</c>.</summary>
    public async Task<bool> PollAsync()
    {
        var current = _windows.GetForegroundProcessId();
        if (_hasReported && current == _lastReported)
        {
            return false;
        }

        if (!await _send(new ForegroundReport(current)).ConfigureAwait(true))
        {
            return false;
        }

        _hasReported = true;
        _lastReported = current;
        return true;
    }

    /// <summary>Dimentica l'ultimo valore mandato: il prossimo giro lo rimanda (nuova connessione con l'agente).</summary>
    public void Reset() => _hasReported = false;
}
