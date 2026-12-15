namespace Underdome.Agent.Configuration;

/// <summary>Come l'agente raggiunge la sessione del cliente (piano 036, Q70).</summary>
// Req: SC-01, NF-09
public enum AgentSessionMode
{
    /// <summary>Servizio SYSTEM che lavora nella sessione del cliente tramite WTS (postazioni vere).</summary>
    Wts = 0,

    /// <summary>Solo sviluppo: agente da console con l'utente corrente (ammesso solo in <c>Development</c>).</summary>
    CurrentUser = 1,
}

/// <summary>
/// Sezione <c>Agent</c> (piani 036 e 037). Nessun valore predefinito nel codice (NF-09): i valori stanno in
/// <c>appsettings.json</c>, la parte del server in <c>agent.settings.json</c> scritto da <c>enroll</c>.
/// Una chiave mancante (0 o vuota) non supera <see cref="AgentOptionsValidator"/>.
/// </summary>
// Req: NF-09, SC-01, SC-13, AG-01, AG-02
public sealed class AgentOptions
{
    public const string SectionName = "Agent";

    /// <summary>Nome del servizio di Windows (piano 002).</summary>
    public string ServiceName { get; set; } = string.Empty;

    /// <summary>Cartella dei dati (journal, CA, impostazioni di registrazione); variabili d'ambiente espanse.</summary>
    public string DataDirectory { get; set; } = string.Empty;

    /// <summary>Cartella della cache del catalogo e delle immagini (piano 039).</summary>
    public string CacheDirectory { get; set; } = string.Empty;

    public AgentSessionMode SessionMode { get; set; }

    /// <summary>Utente Windows del cliente (obbligatorio in <see cref="AgentSessionMode.Wts"/>; piani 040-041).</summary>
    public string ClientUserName { get; set; } = string.Empty;

    /// <summary>Facoltativo: MAC da dichiarare (PC con piu' schede di rete, WL-01).</summary>
    public string MacAddressOverride { get; set; } = string.Empty;

    public AgentJournalOptions Journal { get; set; } = new();

    public AgentServerOptions Server { get; set; } = new();

    public AgentTlsOptions Tls { get; set; } = new();

    public AgentReconnectOptions Reconnect { get; set; } = new();

    public AgentClockOptions Clock { get; set; } = new();

    public AgentBootOptions Boot { get; set; } = new();

    public AgentOutboxOptions Outbox { get; set; } = new();

    public AgentAlertOptions Alerts { get; set; } = new();

    public AgentCleanupOptions Cleanup { get; set; } = new();

    public AgentMessageOptions Messages { get; set; } = new();

    public AgentStaffCallOptions StaffCall { get; set; } = new();

    public AgentShellOptions Shell { get; set; } = new();

    public AgentSessionOptions Session { get; set; } = new();

    /// <summary>Cartella dei dati con le variabili d'ambiente espanse.</summary>
    public string ExpandedDataDirectory => Expand(DataDirectory);

    /// <summary>Cartella della cache con le variabili d'ambiente espanse.</summary>
    public string ExpandedCacheDirectory => Expand(CacheDirectory);

    /// <summary>Vero se la postazione e' registrata (c'e' l'indirizzo del server).</summary>
    public bool IsEnrolled => !string.IsNullOrWhiteSpace(Server.Url);

    private static string Expand(string value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : Environment.ExpandEnvironmentVariables(value.Trim());
}

/// <summary>Sotto-sezione <c>Agent:Journal</c> (docs/04 par. 3).</summary>
public sealed class AgentJournalOptions
{
    /// <summary>Ogni quanto si aggiorna <c>LastAliveAt</c> (30 s).</summary>
    public int LastAliveIntervalSeconds { get; set; }

    /// <summary>Quanti comandi eseguiti si ricordano per l'idempotenza (500).</summary>
    public int ExecutedCommandsRetention { get; set; }

    /// <summary>Silenzio oltre il quale, con una sessione aperta, si dichiara un buco (30 s, piano 037).</summary>
    public int GapThresholdSeconds { get; set; }
}

/// <summary>Sotto-sezione <c>Agent:Server</c>: scritta da <c>enroll</c> in <c>agent.settings.json</c>.</summary>
public sealed class AgentServerOptions
{
    /// <summary>Indirizzo HTTPS del server (es. <c>https://tablet:porta</c>).</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Copia locale della CA della sala.</summary>
    public string CaCertificateFile { get; set; } = string.Empty;

    /// <summary>Impronta SHA-256 (esadecimale) della CA fissata.</summary>
    public string CaSha256 { get; set; } = string.Empty;

    /// <summary>Numero della postazione ricevuto alla registrazione (solo informativo).</summary>
    public int StationNumber { get; set; }

    /// <summary>Id della postazione ricevuto alla registrazione (solo informativo).</summary>
    public string StationId { get; set; } = string.Empty;

    /// <summary>Percorso della CA con le variabili d'ambiente espanse.</summary>
    public string ExpandedCaCertificateFile =>
        string.IsNullOrWhiteSpace(CaCertificateFile) ? string.Empty : Environment.ExpandEnvironmentVariables(CaCertificateFile.Trim());
}

/// <summary>Sotto-sezione <c>Agent:Tls</c>.</summary>
public sealed class AgentTlsOptions
{
    /// <summary>Solo in <c>Development</c> e verso un host di loopback: accetta il certificato di sviluppo di ASP.NET.</summary>
    public bool TrustDevelopmentCertificate { get; set; }
}

/// <summary>Sotto-sezione <c>Agent:Reconnect</c> (piano 037, par. 5.2).</summary>
public sealed class AgentReconnectOptions
{
    /// <summary>Attese tra i tentativi, in secondi; l'ultima si ripete per sempre.</summary>
    public IList<int> DelaysSeconds { get; } = [];
}

/// <summary>Sotto-sezione <c>Agent:Clock</c> (piano 037, par. 5.3).</summary>
public sealed class AgentClockOptions
{
    /// <summary>Scarto con il server oltre il quale si invia l'avviso <c>clock-skew</c> (60 s).</summary>
    public int WarnSkewSeconds { get; set; }
}

/// <summary>Sotto-sezione <c>Agent:Boot</c> (piano 037, par. 5.6).</summary>
public sealed class AgentBootOptions
{
    /// <summary>Attesa massima del primo <c>Hello</c> prima di decidere dal journal (20 s).</summary>
    public int WaitForServerSeconds { get; set; }
}

/// <summary>Sotto-sezione <c>Agent:Outbox</c> (piano 037, par. 5.5).</summary>
public sealed class AgentOutboxOptions
{
    /// <summary>Eventi per lotto (100, sotto il limite di 200 del server).</summary>
    public int MaxBatchSize { get; set; }

    /// <summary>Ogni quanto si ritenta l'invio se restano eventi non confermati (5 s).</summary>
    public int RetryIntervalSeconds { get; set; }
}

/// <summary>Sotto-sezione <c>Agent:Alerts</c> (piano 037, par. 5.7).</summary>
public sealed class AgentAlertOptions
{
    /// <summary>Avvisi tenuti in memoria mentre il server non c'e' (50).</summary>
    public int MaxQueuedOffline { get; set; }
}

/// <summary>Sotto-sezione <c>Agent:Cleanup</c> (piano 038, par. 5.4; Q69).</summary>
// Req: SC-10, CV-02, AG-05
public sealed class AgentCleanupOptions
{
    /// <summary>Passi della pulizia in ordine, per nome (elenco chiuso <c>CleanupStepNames</c>; nome sconosciuto = codice 3).</summary>
    public IList<string> Steps { get; } = [];

    /// <summary>Tempo massimo di un passo (60 s); superato = <c>step-timeout</c>.</summary>
    public int StepTimeoutSeconds { get; set; }

    /// <summary>
    /// Consenso esplicito a una pulizia incompleta (Q69): finche' mancano i passi di M6 la pulizia riuscita porta a Pronta
    /// solo con <see langword="true"/>. Da impostare solo in <c>appsettings.Local.json</c> sul PC di sviluppo o sul PC pilota
    /// con account di prova, mai nei file versionati.
    /// </summary>
    public bool PartialCleanupAcknowledged { get; set; }
}

/// <summary>Sotto-sezione <c>Agent:Messages</c> (piano 038, par. 5.2 <c>ShowMessage</c>).</summary>
public sealed class AgentMessageOptions
{
    /// <summary>Per quanto un messaggio del gestore resta in attesa se la shell non e' collegata (5 minuti).</summary>
    public int PendingTtlMinutes { get; set; }
}

/// <summary>Sotto-sezione <c>Agent:StaffCall</c> (piano 038, par. 5.3; PN-05).</summary>
public sealed class AgentStaffCallOptions
{
    /// <summary>Intervallo minimo tra due chiamate dello staff (30 s).</summary>
    public int MinIntervalSeconds { get; set; }
}

/// <summary>Sotto-sezione <c>Agent:Shell</c> (piano 040, par. 5.4; AG-08, Q67).</summary>
// Req: AG-08, NF-09
public sealed class AgentShellOptions
{
    /// <summary>Eseguibile della shell da tenere in vita nella sessione del cliente; vuoto = supervisione disattivata
    /// (con un avviso nel log). Variabili d'ambiente espanse.</summary>
    public string ExecutablePath { get; set; } = string.Empty;

    /// <summary>Attesa tra l'uscita della shell e il nuovo avvio (500 ms; al massimo 2500, AG-08 entro 3 s).</summary>
    public int RestartDelayMilliseconds { get; set; }

    /// <summary>Uscite oltre le quali, nella finestra, si parla di ciclo di crash (5).</summary>
    public int CrashLoopThreshold { get; set; }

    /// <summary>Finestra del ciclo di crash (60 s): al massimo un avviso per finestra.</summary>
    public int CrashLoopWindowSeconds { get; set; }

    /// <summary>Attesa prima del riavvio durante un ciclo di crash (2000 ms; al massimo 2500, sempre sotto i 3 s).</summary>
    public int CrashLoopDelayMilliseconds { get; set; }

    /// <summary>Nuovo tentativo dopo un avvio fallito (2000 ms).</summary>
    public int StartRetryDelayMilliseconds { get; set; }

    /// <summary>Percorso con le variabili d'ambiente espanse.</summary>
    public string ExpandedExecutablePath =>
        string.IsNullOrWhiteSpace(ExecutablePath) ? string.Empty : Environment.ExpandEnvironmentVariables(ExecutablePath.Trim());
}

/// <summary>Sotto-sezione <c>Agent:Session</c> (piano 040, par. 5.1).</summary>
public sealed class AgentSessionOptions
{
    /// <summary>Ogni quanto si rilegge la sessione della console in modalita' <c>Wts</c> (1000 ms).</summary>
    public int PollIntervalMilliseconds { get; set; }
}
