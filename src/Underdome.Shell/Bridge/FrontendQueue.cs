using Underdome.Contracts.Shell;

namespace Underdome.Shell.Bridge;

/// <summary>
/// Messaggi per il frontend tenuti da parte mentre WebView2 è sospeso (FE-04, NF-03; piani 042 e 066). Dei
/// <c>sessionTick</c> e degli <c>agentLinkChanged</c> si tiene solo l'ultimo: il precedente si toglie dalla sua posizione e il
/// nuovo va in fondo, quindi resta dopo i messaggi della connessione caduta e prima di quelli della nuova (rilavoro dopo la
/// revisione M5: un agente che si riavvia di continuo non fa crescere la coda). Oltre la capacità si toglie il messaggio più
/// vecchio che non sia un <c>agentLinkChanged</c>. Non thread-safe: si usa solo dal thread della finestra.
/// </summary>
// Req: FE-04, NF-03, NF-04
internal sealed class FrontendQueue
{
    private readonly LinkedList<ShellMessage> _items = new();
    private readonly int _capacity;

    public FrontendQueue(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
    }

    public int Count => _items.Count;

    public void Enqueue(ShellMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message is SessionTickNotification)
        {
            RemoveFirst(static m => m is SessionTickNotification);
        }
        else if (message is AgentLinkChanged)
        {
            RemoveFirst(static m => m is AgentLinkChanged);
        }

        _items.AddLast(message);
        if (_items.Count > _capacity)
        {
            // Mai un avviso di collegamento: un connected:true perso lascerebbe il frontend su "Collegamento in corso".
            RemoveFirst(static m => m is not AgentLinkChanged);
        }
    }

    /// <summary>Messaggi in ordine d'arrivo; la coda resta vuota.</summary>
    public IReadOnlyList<ShellMessage> Drain()
    {
        var drained = new List<ShellMessage>(_items);
        _items.Clear();
        return drained;
    }

    private void RemoveFirst(Func<ShellMessage, bool> match)
    {
        for (var node = _items.First; node is not null; node = node.Next)
        {
            if (match(node.Value))
            {
                _items.Remove(node);
                return;
            }
        }
    }
}
