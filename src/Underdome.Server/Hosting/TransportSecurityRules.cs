namespace Underdome.Server.Hosting;

/// <summary>
/// Regole "solo HTTPS" sulla configurazione degli endpoint (piano 007, par. 5.2).
/// Pura: legge solo chiavi e URL, mai le sezioni <c>Certificate</c> (che possono contenere password).
/// </summary>
// Req: SC-13, D-24 - niente HTTP in chiaro, in nessun ambiente.
public static class TransportSecurityRules
{
    /// <summary>Chiavi radice con cui ASP.NET Core aprirebbe endpoint fuori da <c>Kestrel:Endpoints</c>
    /// (<c>ASPNETCORE_URLS</c>, <c>DOTNET_URLS</c>, <c>--urls</c>, <c>ASPNETCORE_HTTP_PORTS</c>, ...).</summary>
    public static readonly IReadOnlyList<string> ForbiddenRootKeys = ["urls", "http_ports", "https_ports"];

    public const string EndpointsSection = "Kestrel:Endpoints";

    /// <summary>Restituisce gli errori trovati; una lista vuota significa configurazione valida.</summary>
    public static IReadOnlyList<string> Validate(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var errors = new List<string>();

        // R1
        foreach (var key in ForbiddenRootKeys)
        {
            if (!string.IsNullOrWhiteSpace(configuration[key]))
            {
                errors.Add($"SC-13: endpoint fuori da Kestrel:Endpoints non ammessi (chiave {key})");
            }
        }

        // R2 e R3
        var endpointCount = 0;
        foreach (var endpoint in configuration.GetSection(EndpointsSection).GetChildren())
        {
            var url = endpoint["Url"];
            if (string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            endpointCount++;
            if (!IsHttps(url))
            {
                errors.Add($"SC-13: endpoint HTTP non ammesso: {endpoint.Key}");
            }
        }

        if (endpointCount == 0)
        {
            errors.Add("SC-13: nessun endpoint HTTPS configurato");
        }

        return errors;
    }

    /// <summary>Lo schema dell'indirizzo e' <c>https</c>, senza distinzione di maiuscole.</summary>
    public static bool IsHttps(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.TrimStart().StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Gli URL configurati in <c>Kestrel:Endpoints</c>, per i log (mai i certificati).</summary>
    public static IReadOnlyList<string> ConfiguredUrls(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration.GetSection(EndpointsSection).GetChildren()
            .Select(e => e["Url"])
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Select(u => u!)
            .ToList();
    }
}
