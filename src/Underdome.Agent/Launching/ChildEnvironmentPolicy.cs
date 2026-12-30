using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Identity;
using Underdome.Agent.Session;

namespace Underdome.Agent.Launching;

/// <summary>
/// Filtro dell'ambiente applicato a ogni avvio come cliente in <c>Wts</c>, shell e voci del catalogo (piano 054, par. 5.1; Q87;
/// piano 070, par. 5.2): ambiente della macchina (<see cref="TrustedEnvironment"/>), variabili di identita' e cartelle ricavate
/// dal profilo registrato e dalla sessione, e le sole altre variabili dell'utente ammesse da
/// <c>Agent:ChildEnvironment:UserVariables</c> con valore sicuro. Nel log solo numeri, mai nomi ne' valori.
/// </summary>
// Req: SC-01, SC-03, SC-04, SC-07, SC-12, AG-07, AG-12, NF-09
internal sealed class ChildEnvironmentPolicy
{
    private readonly TrustedEnvironment _trusted;
    private readonly IReadOnlySet<string> _userVariables;
    private readonly string _machineName;
    private readonly ILogger<ChildEnvironmentPolicy> _logger;

    public ChildEnvironmentPolicy(TrustedEnvironment trusted, IOptions<AgentOptions> options, ILogger<ChildEnvironmentPolicy> logger)
        : this(trusted, options, logger, Environment.MachineName)
    {
    }

    internal ChildEnvironmentPolicy(TrustedEnvironment trusted, IOptions<AgentOptions> options, ILogger<ChildEnvironmentPolicy> logger, string machineName)
    {
        ArgumentNullException.ThrowIfNull(trusted);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentException.ThrowIfNullOrWhiteSpace(machineName);
        _trusted = trusted;
        _userVariables = new HashSet<string>(options.Value.ChildEnvironment.UserVariables, StringComparer.OrdinalIgnoreCase);
        _machineName = machineName;
        _logger = logger;

        // Piano 070: un nome ricavato nell'elenco si accetta e si ignora (vale sempre il valore del profilo).
        var derivedInList = _userVariables.Count(ChildEnvironment.ProfileDerivedVariables.Contains);
        if (derivedInList > 0)
        {
            AgentLog.ProfileDerivedVariablesConfigured(_logger, derivedInList);
        }
    }

    /// <summary>Variabili dell'utente ammesse (test).</summary>
    public IReadOnlySet<string> UserVariables => _userVariables;

    /// <summary>Filtro da passare all'avvio dei processi del cliente, con le variabili ricavate da <paramref name="profile"/>.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Sanitize(
        IReadOnlyList<KeyValuePair<string, string>> userBlock,
        ClientProfile profile,
        ClientSession session)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(session);
        var derived = ChildEnvironment.DeriveProfileVariables(profile.ProfileDirectory, profile.PublicDirectory, session.UserName, _machineName);
        var result = ChildEnvironment.Sanitize(userBlock, _trusted.Values, _userVariables, derived, out var discarded, out var unsafeValues);
        AgentLog.ChildEnvironmentFiltered(_logger, discarded, unsafeValues);
        return result;
    }
}
