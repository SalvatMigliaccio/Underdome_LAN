namespace Underdome.Agent.Launching;

/// <summary>
/// Avvio come cliente rifiutato perche' il profilo registrato del cliente manca, non e' sicuro o e' temporaneo (piano 070,
/// par. 5.2): senza profilo non si possono ricavare le variabili dell'utente e non si avvia nulla. Deriva da
/// <see cref="UserProcessStartException"/>: chi non la distingue la tratta come un avvio fallito.
/// </summary>
// Req: SC-01, SC-07, AG-04
internal sealed class ProfileUnavailableException : UserProcessStartException
{
    /// <summary>Codice dell'avviso e del log (mai verso la shell, che riceve <c>launch-failed</c>).</summary>
    public const string Code = "profile-unavailable";

    public ProfileUnavailableException()
        : base("Profilo del cliente non disponibile.")
    {
    }

    public ProfileUnavailableException(string message)
        : base(message)
    {
    }

    public ProfileUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
