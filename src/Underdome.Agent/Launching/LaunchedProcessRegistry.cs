namespace Underdome.Agent.Launching;

/// <summary>
/// Processi avviati dall'agente nella sessione del cliente (piano 045, par. 5.1): pid e nome dell'immagine, per includerli in
/// "chiudi tutto" anche se non corrispondono a nessuna voce (es. il gestore di un link). Il nome evita di scambiare un pid
/// riusato da Windows per un altro processo. Solo in memoria: dopo un riavvio dell'agente valgono le voci e i launcher.
/// </summary>
// Req: AG-10, AG-07
internal sealed class LaunchedProcessRegistry
{
    /// <summary>Voci tenute al massimo (le piu' vecchie escono per prime).</summary>
    public const int Capacity = 256;

    private readonly Dictionary<int, string> _processes = [];
    private readonly Queue<int> _order = new();
    private readonly Lock _lock = new();

    public void Register(int processId, string imageName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageName);
        if (processId <= 0)
        {
            return;
        }

        lock (_lock)
        {
            if (_processes.TryAdd(processId, imageName))
            {
                _order.Enqueue(processId);
            }
            else
            {
                _processes[processId] = imageName;
            }

            while (_processes.Count > Capacity && _order.TryDequeue(out var oldest))
            {
                _processes.Remove(oldest);
            }
        }
    }

    /// <summary>Fotografia dei processi registrati (pid → nome dell'immagine).</summary>
    public IReadOnlyDictionary<int, string> Snapshot()
    {
        lock (_lock)
        {
            return new Dictionary<int, string>(_processes);
        }
    }

    /// <summary>Dimentica i processi che non sono piu' in esecuzione.</summary>
    public void Prune(IReadOnlySet<int> runningProcessIds)
    {
        ArgumentNullException.ThrowIfNull(runningProcessIds);
        lock (_lock)
        {
            foreach (var pid in _processes.Keys.Where(pid => !runningProcessIds.Contains(pid)).ToList())
            {
                _processes.Remove(pid);
            }

            var kept = _order.Where(_processes.ContainsKey).ToList();
            _order.Clear();
            foreach (var pid in kept)
            {
                _order.Enqueue(pid);
            }
        }
    }
}
