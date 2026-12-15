using Underdome.Agent.Catalog;

namespace Underdome.Agent.Processes;

/// <summary>Processo della sessione del cliente con la voce associata (se c'è).</summary>
internal sealed record ClientProcess(int ProcessId, string ImageName, CachedCatalogItem? Item);

/// <summary>Una voce in esecuzione: il primo processo trovato e quanti processi ha.</summary>
internal sealed record RunningItem(CachedCatalogItem Item, string ProcessName, int ProcessCount);

/// <summary>Fotografia dei processi del cliente dopo un giro del monitor (immutabile).</summary>
internal sealed class RunningProcessSnapshot
{
    public RunningProcessSnapshot(IReadOnlyDictionary<int, ClientProcess> processes, IReadOnlyList<RunningItem> running)
    {
        Processes = processes;
        Running = running;
    }

    public static RunningProcessSnapshot Empty { get; } = new(new Dictionary<int, ClientProcess>(), []);

    /// <summary>Processi della sessione del cliente per pid (esclusi agente e shell).</summary>
    public IReadOnlyDictionary<int, ClientProcess> Processes { get; }

    /// <summary>Voci in esecuzione nell'ordine del catalogo.</summary>
    public IReadOnlyList<RunningItem> Running { get; }
}

/// <summary>
/// Ultima fotografia del monitor dei processi (piano 044, par. 5.2-5.3), letta da primo piano e avanzamento dell'avvio.
/// </summary>
// Req: AG-09, AG-04
internal sealed class RunningProcessView
{
    private RunningProcessSnapshot _current = RunningProcessSnapshot.Empty;

    /// <summary>Nuova fotografia pubblicata (sul thread del monitor).</summary>
    public event EventHandler<RunningProcessSnapshot>? Updated;

    public RunningProcessSnapshot Current => Volatile.Read(ref _current);

    public void Publish(RunningProcessSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Volatile.Write(ref _current, snapshot);
        Updated?.Invoke(this, snapshot);
    }
}

/// <summary>Processo della shell collegata alla pipe (verificato dal piano 041), o <see langword="null"/>.</summary>
// Req: AG-04, FE-04
internal sealed class ConnectedShellProcess
{
    private int _processId = -1;

    public int? ProcessId
    {
        get
        {
            var value = Volatile.Read(ref _processId);
            return value < 0 ? null : value;
        }
    }

    public void Set(int? processId) => Volatile.Write(ref _processId, processId is > 0 ? processId.Value : -1);

    /// <summary>Azzera solo se è ancora quel processo.</summary>
    public void Clear(int processId) => Interlocked.CompareExchange(ref _processId, -1, processId);
}
