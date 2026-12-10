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

        // R4 (piano 008): in Tls:Mode=SelfSigned nessun certificato dalla configurazione; eviterebbe il
        // certificato generato e porterebbe password nei file. Si controlla solo l'esistenza delle sezioni.
        if (!IsDevelopmentCertificateMode(configuration))
        {
            if (configuration.GetSection(CertificatesSection).Exists())
            {
                errors.Add($"SC-13: in Tls:Mode=SelfSigned la sezione {CertificatesSection} non e' ammessa");
            }

            // Le versioni di TLS le fissa il server (1.2 e 1.3): dalla configurazione si potrebbero riaprire
            // protocolli deboli (correzione 3 della revisione del piano 008).
            if (configuration.GetSection(EndpointDefaultsSection + ":SslProtocols").Exists())
            {
                errors.Add($"SC-13: in Tls:Mode=SelfSigned {EndpointDefaultsSection}:SslProtocols non e' ammesso");
            }

            foreach (var endpoint in configuration.GetSection(EndpointsSection).GetChildren())
            {
                if (endpoint.GetSection("Certificate").Exists())
                {
                    errors.Add($"SC-13: in Tls:Mode=SelfSigned il certificato dell'endpoint {endpoint.Key} non e' ammesso");
                }

                // Anche i certificati per nome (SNI) sostituirebbero quello generato.
                if (endpoint.GetSection("Sni").GetChildren().Any(sni => sni.GetSection("Certificate").Exists()))
                {
                    errors.Add($"SC-13: in Tls:Mode=SelfSigned i certificati SNI dell'endpoint {endpoint.Key} non sono ammessi");
                }

                if (endpoint.GetSection("SslProtocols").Exists()
                    || endpoint.GetSection("Sni").GetChildren().Any(sni => sni.GetSection("SslProtocols").Exists()))
                {
                    errors.Add($"SC-13: in Tls:Mode=SelfSigned SslProtocols dell'endpoint {endpoint.Key} non e' ammesso");
                }
            }
        }

        return errors;
    }

    public const string CertificatesSection = "Kestrel:Certificates";

    public const string EndpointDefaultsSection = "Kestrel:EndpointDefaults";

    /// <summary>Vero solo con <c>Tls:Mode=DevelopmentCertificate</c>; un valore mancante vale <c>SelfSigned</c>.
    /// Che la modalita' di sviluppo sia ammessa solo in Development lo controlla <c>TlsOptionsValidator</c>.</summary>
    private static bool IsDevelopmentCertificateMode(IConfiguration configuration)
        => string.Equals(configuration["Tls:Mode"]?.Trim(), "DevelopmentCertificate", StringComparison.OrdinalIgnoreCase);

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
