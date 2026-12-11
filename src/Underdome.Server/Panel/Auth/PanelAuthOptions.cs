namespace Underdome.Server.Panel.Auth;

/// <summary>Sezione <c>Panel:Auth</c> (piano 016, par. 5.2 e 5.5; SC-14, NF-09, Q42, Q43).
/// Nessun valore predefinito nel codice: i valori stanno in <c>appsettings.json</c>;
/// una chiave mancante o incoerente non supera la validazione all'avvio.</summary>
// Req: SC-14, NF-09, D-31
public sealed class PanelAuthOptions
{
    public const string SectionName = "Panel:Auth";

    /// <summary>Numero minimo di iterazioni PBKDF2-SHA256 consentito dalla validazione (piano 016, par. 5.2).</summary>
    public const int MinimumPbkdf2Iterations = 100_000;

    /// <summary>Lunghezza minima ammessa per il PIN (Q42, Q43).</summary>
    public const int AbsoluteMinimumPinLength = 6;

    /// <summary>Lunghezza massima ammessa per il PIN.</summary>
    public const int AbsoluteMaximumPinLength = 16;

    /// <summary>Cartella delle chiavi Data Protection e del pepper PIN, relativa a <c>Storage:DataDirectory</c> (o assoluta).</summary>
    public string KeysDirectory { get; set; } = string.Empty;

    /// <summary>Lunghezza minima del PIN in cifre (Q43: 6).</summary>
    public int MinPinLength { get; set; }

    /// <summary>Lunghezza massima del PIN in cifre (Q43: 8).</summary>
    public int MaxPinLength { get; set; }

    /// <summary>Iterazioni PBKDF2-SHA256 per l'hashing del PIN (Q04: 600 000).</summary>
    public int Pbkdf2Iterations { get; set; }

    /// <summary>Tentativi falliti consecutivi prima del primo blocco (Q43: 5).</summary>
    public int MaxFailedAttempts { get; set; }

    /// <summary>Durate crescenti di blocco in minuti (Q43: [1, 5, 15, 60]).</summary>
    public List<int> LockoutMinutesSteps { get; set; } = [];

    /// <summary>Limite di frequenza per IP e globale su <c>POST /api/auth/login</c> (Q43: 10/min per IP, 30/min globale).</summary>
    public LoginRateLimitOptions LoginRateLimit { get; set; } = new();
}

/// <summary>Sotto-sezione <c>Panel:Auth:LoginRateLimit</c>: finestra fissa per IP remoto e globale (SC-14, Q43).</summary>
public sealed class LoginRateLimitOptions
{
    public int PermitLimit { get; set; }

    public int GlobalPermitLimit { get; set; }

    public int WindowSeconds { get; set; }
}
