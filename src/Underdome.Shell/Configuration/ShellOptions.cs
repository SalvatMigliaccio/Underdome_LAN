namespace Underdome.Shell.Configuration;

/// <summary>
/// Configurazione della shell (sezione <c>Shell</c> di <c>appsettings.json</c>; piano 042, par. 5.1). Percorsi, nomi e
/// intervalli stanno solo qui (NF-09). I percorsi possono contenere solo i segnaposti delle cartelle note ammessi da
/// <see cref="ShellPathExpander"/> (piano 051, par. 5.3), mai variabili d'ambiente.
/// </summary>
// Req: NF-09
public sealed class ShellOptions
{
    public const string SectionName = "Shell";

    public ShellPipeOptions Pipe { get; set; } = new();

    /// <summary>Percorso dell'eseguibile dell'agente atteso dall'altra parte della pipe (vuoto ammesso solo in Development).</summary>
    public string AgentExecutablePath { get; set; } = string.Empty;

    /// <summary>Cartella con il <c>dist</c> di <c>web/client-ui</c>.</summary>
    public string ClientUiDirectory { get; set; } = string.Empty;

    /// <summary>Cartella delle immagini del catalogo scaricate dall'agente (piano 039).</summary>
    public string MediaDirectory { get; set; } = string.Empty;

    /// <summary>Nome virtuale WebView2 del frontend (dominio riservato, mai risolto in rete).</summary>
    public string AppHost { get; set; } = string.Empty;

    /// <summary>Nome virtuale WebView2 delle immagini.</summary>
    public string MediaHost { get; set; } = string.Empty;

    public ShellWebView2Options WebView2 { get; set; } = new();

    public ShellForegroundOptions Foreground { get; set; } = new();

    /// <summary>Server di sviluppo di Vite (<c>http://localhost:&lt;porta&gt;</c>), usato solo in Development.</summary>
    public string DevServerUrl { get; set; } = string.Empty;

    public string ExpandedAgentExecutablePath => Expand(AgentExecutablePath);

    public string ExpandedClientUiDirectory => Expand(ClientUiDirectory);

    public string ExpandedMediaDirectory => Expand(MediaDirectory);

    public string ExpandedUserDataFolder => Expand(WebView2.UserDataFolder);

    /// <summary>Base delle immagini per il frontend (<c>shellInfo</c>, FE-11).</summary>
    public string MediaBaseUrl => $"https://{MediaHost}/";

    /// <summary>Pagina iniziale del frontend da file locali.</summary>
    public string StartPageUrl => $"https://{AppHost}/index.html";

    private static string Expand(string value) => ShellPathExpander.System.ExpandOrEmpty(value);
}

/// <summary>Collegamento alla pipe dell'agente.</summary>
public sealed class ShellPipeOptions
{
    /// <summary>Nome della pipe: uguale a <c>Agent:Pipe:Name</c>.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Attesa tra due tentativi di collegamento.</summary>
    public int ReconnectMilliseconds { get; set; }
}

/// <summary>Opzioni di WebView2.</summary>
public sealed class ShellWebView2Options
{
    /// <summary>Dati del browser nel profilo del cliente (spariscono con il profilo usa-e-getta, M6).</summary>
    public string UserDataFolder { get; set; } = string.Empty;
}

/// <summary>Lettura della finestra in primo piano.</summary>
public sealed class ShellForegroundOptions
{
    /// <summary>Intervallo di lettura della finestra in primo piano (Q61).</summary>
    public int PollMilliseconds { get; set; }
}
