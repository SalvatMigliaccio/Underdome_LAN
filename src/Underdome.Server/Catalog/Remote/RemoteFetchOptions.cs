namespace Underdome.Server.Catalog.Remote;

/// <summary>
/// Sezione <c>Catalog:RemoteFetch</c>: importazione di copertine e loghi da un indirizzo https (piano 048, par. 5.1; D-35).
/// Nessun valore predefinito nel codice: i valori stanno in <c>appsettings.json</c> e sono validati all'avvio (NF-09).
/// Gli intervalli di indirizzi sempre bloccati (<see cref="EgressAddressPolicy"/>) non sono configurabili.
/// </summary>
// Req: D-35, NF-09, SC-13, SV-04
public sealed class RemoteFetchOptions
{
    public const string SectionName = "Catalog:RemoteFetch";

    /// <summary>Funzione attiva; se falsa ogni importazione risponde <c>remote-fetch-disabled</c>.</summary>
    public bool Enabled { get; set; }

    /// <summary>Porte di destinazione ammesse (Q82: solo 443).</summary>
    public List<int> AllowedPorts { get; set; } = [];

    /// <summary>Numero massimo di redirect seguiti (0..10).</summary>
    public int MaxRedirects { get; set; }

    /// <summary>Timeout di ogni tentativo di connessione TCP (1..30 s).</summary>
    public int ConnectTimeoutSeconds { get; set; }

    /// <summary>Timeout complessivo: DNS, connessione, redirect e lettura del corpo (ConnectTimeoutSeconds..120 s).</summary>
    public int TotalTimeoutSeconds { get; set; }

    /// <summary>Lunghezza massima dell'indirizzo incollato (64..8192).</summary>
    public int MaxUrlLength { get; set; }

    /// <summary>Dimensione massima degli header di risposta in KB (8..256).</summary>
    public int MaxResponseHeadersKb { get; set; }

    /// <summary>User-Agent generico, senza riferimenti alla sala.</summary>
    public string UserAgent { get; set; } = string.Empty;

    /// <summary>Se falso (Q82) si usano solo indirizzi IPv4.</summary>
    public bool AllowIpv6 { get; set; }

    /// <summary>Reti CIDR bloccate in aggiunta agli intervalli costanti.</summary>
    public List<string> BlockedNetworks { get; set; } = [];

    /// <summary>Suffissi di host sempre rifiutati (minuscolo, senza punto iniziale).</summary>
    public List<string> BlockedHostSuffixes { get; set; } = [];

    /// <summary>Se non vuota, solo questi domini e i loro sottodomini sono ammessi (Q81: vuota).</summary>
    public List<string> AllowedHostSuffixes { get; set; } = [];

    /// <summary>Importazioni contemporanee massime (1..10).</summary>
    public int MaxConcurrentFetches { get; set; }

    /// <summary>Rate limit per operatore (finestra fissa).</summary>
    public RemoteFetchRateLimitOptions RateLimit { get; set; } = new();
}

/// <summary>Finestra fissa per operatore di <c>POST /api/media/from-url</c> (piano 048, par. 5.8).</summary>
// Req: D-35, NF-09
public sealed class RemoteFetchRateLimitOptions
{
    public int PermitLimit { get; set; }

    public int WindowSeconds { get; set; }
}
