using Microsoft.Extensions.Options;
using Underdome.Agent.Catalog;
using Underdome.Agent.Configuration;
using Underdome.Agent.Processes;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Closing;

/// <summary>Processo da chiudere: pid e nome dell'immagine (per riconoscerlo nei controlli successivi).</summary>
internal sealed record ClosableProcess(int ProcessId, string ImageName);

/// <summary>Dati di una selezione: elenco dei processi e processi da non toccare mai.</summary>
/// <param name="Processes">Elenco dei processi (nome e sessione, senza aprirli).</param>
/// <param name="ClientSessionId">Sessione Windows del cliente.</param>
/// <param name="ShellProcessId">Processo della shell collegata, se c'e'.</param>
/// <param name="AgentProcessId">Processo dell'agente.</param>
/// <param name="LaunchedProcesses">Processi avviati dall'agente (pid → nome dell'immagine).</param>
/// <param name="PathProvider">Percorso dell'immagine (solo <c>PROCESS_QUERY_LIMITED_INFORMATION</c>), o <see langword="null"/>.</param>
internal sealed record ClosableSelectionInput(
    IReadOnlyList<ProcessEntry> Processes,
    int ClientSessionId,
    int? ShellProcessId,
    int AgentProcessId,
    IReadOnlyDictionary<int, string> LaunchedProcesses,
    Func<int, string?> PathProvider);

/// <summary>
/// Quali processi si chiudono (piano 045, par. 5.1). Solo processi <b>nella sessione del cliente</b> che sono:
/// <list type="bullet">
/// <item>per una voce: associati alla voce dal matcher (piano 044); per una voce <c>Launcher</c> o <c>App</c> senza matcher, il
///   nome del file del suo <c>LaunchCommand</c> se e' un eseguibile, altrimenti i nomi di <c>Agent:Launch:LauncherProcessNames</c>
///   del suo launcher;</item>
/// <item>per "chiudi tutto": i processi associati a una qualunque voce, i processi dei launcher noti e i processi avviati
///   dall'agente.</item>
/// </list>
/// Mai: agente, shell (pid e nome dell'eseguibile), WebView2, processi di Windows (<see cref="ProtectedImageNames"/>), processi di
/// altre sessioni. Funzione pura sopra l'elenco dei processi.
/// </summary>
// Req: AG-10, SC-01, AG-11
internal sealed class ClosableProcessSelector
{
    /// <summary>
    /// Processi mai chiusi dall'agente, qualunque sia il catalogo: shell di Windows e processi di sistema della sessione,
    /// WebView2 della shell, agente e shell di Underdome. Elenco chiuso: e' una regola di sicurezza, non configurazione.
    /// </summary>
    public static readonly IReadOnlySet<string> ProtectedImageNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "msedgewebview2.exe", "explorer.exe", "dwm.exe", "csrss.exe", "winlogon.exe", "wininit.exe", "smss.exe", "lsass.exe",
        "services.exe", "svchost.exe", "sihost.exe", "ctfmon.exe", "fontdrvhost.exe", "taskhostw.exe", "runtimebroker.exe",
        "shellexperiencehost.exe", "startmenuexperiencehost.exe", "searchhost.exe", "searchapp.exe", "textinputhost.exe",
        "conhost.exe", "dllhost.exe", "userinit.exe", "logonui.exe", "audiodg.exe", "system", "system.exe", "idle", "idle.exe",
        "Underdome.Agent.exe", "Underdome.Shell.exe",
    };

    private readonly HashSet<string> _allLauncherNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<CatalogLauncher, HashSet<string>> _launcherNames = [];
    private readonly string? _shellImageName;

    public ClosableProcessSelector(IOptions<AgentOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        foreach (var (key, names) in options.Value.Launch.LauncherProcessNames)
        {
            if (Enum.TryParse<CatalogLauncher>(key, ignoreCase: true, out var launcher))
            {
                var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
                _launcherNames[launcher] = set;
                _allLauncherNames.UnionWith(set);
            }
        }

        var shell = options.Value.Shell.ExpandedExecutablePath;
        _shellImageName = string.IsNullOrEmpty(shell) ? null : Path.GetFileName(shell);
    }

    /// <summary>Processi della voce <paramref name="item"/>.</summary>
    public IReadOnlyList<ClosableProcess> SelectItem(ClosableSelectionInput input, IReadOnlyList<CachedCatalogItem> catalog, CachedCatalogItem item)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(item);
        var matcher = new CatalogProcessMatcher(catalog);
        var fallback = FallbackNames(item);
        var selected = new List<ClosableProcess>();
        foreach (var entry in Candidates(input))
        {
            var matched = matcher.Match(entry.ImageName, () => input.PathProvider(entry.ProcessId));
            if (matched?.Item.Id == item.Item.Id || (matched is null && fallback.Contains(entry.ImageName)))
            {
                selected.Add(new ClosableProcess(entry.ProcessId, entry.ImageName));
            }
        }

        return selected;
    }

    /// <summary>"Chiudi tutto": voci, launcher noti e processi avviati dall'agente.</summary>
    public IReadOnlyList<ClosableProcess> SelectAll(ClosableSelectionInput input, IReadOnlyList<CachedCatalogItem> catalog)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(catalog);
        var matcher = new CatalogProcessMatcher(catalog);
        var names = new HashSet<string>(_allLauncherNames, StringComparer.OrdinalIgnoreCase);
        foreach (var item in catalog)
        {
            names.UnionWith(FallbackNames(item));
        }

        var selected = new List<ClosableProcess>();
        foreach (var entry in Candidates(input))
        {
            var launched = input.LaunchedProcesses.TryGetValue(entry.ProcessId, out var launchedName)
                && string.Equals(launchedName, entry.ImageName, StringComparison.OrdinalIgnoreCase);
            if (launched || names.Contains(entry.ImageName) || matcher.Match(entry.ImageName, () => input.PathProvider(entry.ProcessId)) is not null)
            {
                selected.Add(new ClosableProcess(entry.ProcessId, entry.ImageName));
            }
        }

        return selected;
    }

    /// <summary>Vero se il processo non si chiude mai (agente, shell, WebView2, Windows).</summary>
    public bool IsProtected(ProcessEntry entry, int? shellProcessId, int agentProcessId)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.ProcessId <= 4
            || entry.ProcessId == agentProcessId
            || entry.ProcessId == shellProcessId
            || ProtectedImageNames.Contains(entry.ImageName)
            || (_shellImageName is not null && string.Equals(entry.ImageName, _shellImageName, StringComparison.OrdinalIgnoreCase));
    }

    private IEnumerable<ProcessEntry> Candidates(ClosableSelectionInput input) =>
        input.Processes.Where(e => e.SessionId == input.ClientSessionId && !IsProtected(e, input.ShellProcessId, input.AgentProcessId));

    /// <summary>Nomi per una voce <c>Launcher</c>/<c>App</c> senza matcher (par. 5.1); vuoto negli altri casi.</summary>
    private HashSet<string> FallbackNames(CachedCatalogItem item)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (item.Item.Kind is not (CatalogItemKind.Launcher or CatalogItemKind.App) || item.Matchers.Count > 0)
        {
            return names;
        }

        if (LaunchCommandShape.IsValid(item.Item.LaunchCommand, null, out var kind, out _) && kind == LaunchCommandKind.Executable)
        {
            names.Add(Path.GetFileName(item.Item.LaunchCommand.Trim()));
        }
        else if (_launcherNames.TryGetValue(item.Item.Launcher, out var launcherNames))
        {
            names.UnionWith(launcherNames);
        }

        return names;
    }
}
