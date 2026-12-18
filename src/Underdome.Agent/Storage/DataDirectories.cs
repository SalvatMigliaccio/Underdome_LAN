using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;

namespace Underdome.Agent.Storage;

/// <summary>
/// Cartelle dell'agente (piano 036, par. 5.2). In <see cref="AgentSessionMode.Wts"/> la cartella dei dati nasce con
/// ACL esplicita solo SYSTEM e Administrators e a ogni avvio si verifica che nessun gruppo ampio vi abbia accesso;
/// in <see cref="AgentSessionMode.CurrentUser"/> (solo sviluppo) nessun controllo.
/// </summary>
// Req: SC-01, SC-13, NF-09
internal sealed class DataDirectories
{
    public const string JournalFileName = "agent.db";
    public const string SettingsFileName = "agent.settings.json";
    public const string CaFileName = "server-ca.cer";

    private readonly AgentOptions _options;
    private readonly IAclInspector _acl;
    private readonly ProtectedDirectories _protected;
    private readonly ILogger<DataDirectories> _logger;

    public DataDirectories(IOptions<AgentOptions> options, IAclInspector acl, ProtectedDirectories protectedDirectories, ILogger<DataDirectories> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _acl = acl;
        _protected = protectedDirectories;
        _logger = logger;
    }

    public string DataDirectory => _options.ExpandedDataDirectory;

    public string CacheDirectory => _options.ExpandedCacheDirectory;

    public string JournalPath => Path.Combine(DataDirectory, JournalFileName);

    public string SettingsPath => Path.Combine(DataDirectory, SettingsFileName);

    public string CaCopyPath => Path.Combine(DataDirectory, CaFileName);

    /// <summary>Percorso di <c>agent.settings.json</c> per una cartella dei dati (usato prima che l'host esista).</summary>
    public static string SettingsPathFor(string expandedDataDirectory) => Path.Combine(expandedDataDirectory, SettingsFileName);

    /// <summary>
    /// Crea le cartelle e verifica l'ACL; lancia <see cref="AgentStartupException"/> (codice 3) se larga o se radice o
    /// <c>Agent</c> non sono sicure (piano 052). In <c>Wts</c> la cartella <c>Cache</c> la prepara <see cref="Catalog.MediaCache"/>.
    /// </summary>
    public void Prepare()
    {
        if (_options.SessionMode == AgentSessionMode.Wts)
        {
            // Piano 052: radice e Agent nascono protette, mai collegamenti seguiti, mai padri creati con l'ACL ereditata.
            _protected.PrepareDataDirectories();

            foreach (var path in new[] { DataDirectory, JournalPath, SettingsPath, CaCopyPath })
            {
                if ((path == DataDirectory || File.Exists(path)) && _acl.GrantsAccessToBroadGroups(path))
                {
                    AgentLog.DataDirectoryAclTooBroad(_logger, path);
                    throw new AgentStartupException(AgentExitCodes.InvalidConfiguration, "ACL della cartella dei dati troppo larga.");
                }
            }
        }
        else
        {
            Directory.CreateDirectory(DataDirectory);

            // Solo sviluppo: nessuna ACL. In Wts Cache e media le prepara MediaCache con ProtectedDirectories (piano 052).
            Directory.CreateDirectory(CacheDirectory);
        }

        AgentLog.DataDirectoryReady(_logger, DataDirectory, _options.SessionMode);
    }
}
