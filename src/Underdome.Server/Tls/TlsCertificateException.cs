namespace Underdome.Server.Tls;

/// <summary>Perche' i certificati non sono utilizzabili: decide l'EventId del log (D-30).</summary>
public enum TlsCertificateProblem
{
    /// <summary>File manomessi, copiati da un'altra macchina, incompleti (EventId 1034).</summary>
    Unusable,

    /// <summary>Cartella dei certificati o file <c>.dpapi</c> leggibili da gruppi ampi (EventId 1037, D-31).</summary>
    AclTooOpen,

    /// <summary>La CA esistente non ha i vincoli di nome configurati (EventId 1039, D-32).</summary>
    RootConstraintsMismatch,
}

/// <summary>
/// I file dei certificati esistono ma non sono utilizzabili (manomessi, copiati da un'altra macchina,
/// incompleti, con ACL troppo aperta, CA con vincoli diversi). Il server non rigenera la CA e non parte
/// (piano 008, par. 5.2, punto 3). Il messaggio non contiene mai chiavi, password o byte dei PFX.
/// </summary>
// Req: SC-13, D-24, D-31, D-32
public sealed class TlsCertificateException : Exception
{
    public TlsCertificateException()
    {
    }

    public TlsCertificateException(string message)
        : base(message)
    {
    }

    public TlsCertificateException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public TlsCertificateException(string message, TlsCertificateProblem problem)
        : base(message)
    {
        Problem = problem;
    }

    public TlsCertificateProblem Problem { get; } = TlsCertificateProblem.Unusable;
}
