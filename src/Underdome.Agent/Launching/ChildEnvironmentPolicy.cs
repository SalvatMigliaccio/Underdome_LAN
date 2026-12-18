using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;

namespace Underdome.Agent.Launching;

/// <summary>
/// Filtro dell'ambiente applicato a ogni avvio come cliente in <c>Wts</c>, shell e voci del catalogo (piano 054, par. 5.1; Q87):
/// ambiente della macchina (<see cref="TrustedEnvironment"/>) piu' le sole variabili dell'utente ammesse da
/// <c>Agent:ChildEnvironment:UserVariables</c> (insieme calcolato una volta). Nel log solo il numero delle variabili scartate.
/// </summary>
// Req: SC-01, SC-03, SC-04, SC-12, AG-07, AG-12, NF-09
internal sealed class ChildEnvironmentPolicy
{
    private readonly TrustedEnvironment _trusted;
    private readonly IReadOnlySet<string> _userVariables;
    private readonly ILogger<ChildEnvironmentPolicy> _logger;

    public ChildEnvironmentPolicy(TrustedEnvironment trusted, IOptions<AgentOptions> options, ILogger<ChildEnvironmentPolicy> logger)
    {
        ArgumentNullException.ThrowIfNull(trusted);
        ArgumentNullException.ThrowIfNull(options);
        _trusted = trusted;
        _userVariables = new HashSet<string>(options.Value.ChildEnvironment.UserVariables, StringComparer.OrdinalIgnoreCase);
        _logger = logger;
    }

    /// <summary>Variabili dell'utente ammesse (test).</summary>
    public IReadOnlySet<string> UserVariables => _userVariables;

    /// <summary>Filtro da passare all'avvio dei processi del cliente.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Sanitize(IReadOnlyList<KeyValuePair<string, string>> userBlock)
    {
        var result = ChildEnvironment.Sanitize(userBlock, _trusted.Values, _userVariables, out var discarded);
        AgentLog.ChildEnvironmentFiltered(_logger, discarded);
        return result;
    }
}
