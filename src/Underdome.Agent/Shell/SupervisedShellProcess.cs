namespace Underdome.Agent.Shell;

/// <summary>
/// PID della shell avviata o adottata dal supervisore (piano 054, par. 5.2; rilievo I-B), o <see langword="null"/>. Si pubblica
/// solo con un handle del processo aperto (<see cref="Processes.IProcessExitWatch"/>) e si azzera subito all'uscita osservata
/// o al cambio di sessione. La pipe accetta solo questo processo.
/// </summary>
// Req: SC-01, AG-06, AG-08
internal sealed class SupervisedShellProcess
{
    private readonly Lock _lock = new();
    private int _processId = -1;

    /// <summary>Cambio del PID sorvegliato (nuovo valore, <see langword="null"/> = nessuna shell sorvegliata).</summary>
    public event EventHandler<int?>? Changed;

    public int? ProcessId
    {
        get
        {
            var value = Volatile.Read(ref _processId);
            return value < 0 ? null : value;
        }
    }

    public void Set(int processId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        bool changed;
        lock (_lock)
        {
            changed = _processId != processId;
            Volatile.Write(ref _processId, processId);
        }

        if (changed)
        {
            Changed?.Invoke(this, processId);
        }
    }

    /// <summary>Azzera solo se e' ancora quel processo.</summary>
    public void Clear(int processId)
    {
        bool cleared;
        lock (_lock)
        {
            cleared = _processId == processId && processId > 0;
            if (cleared)
            {
                Volatile.Write(ref _processId, -1);
            }
        }

        if (cleared)
        {
            Changed?.Invoke(this, null);
        }
    }
}
