using System.Net;

namespace Underdome.Tools.FakeAgent;

/// <summary>Argomenti della riga di comando dell'agente simulato.</summary>
internal sealed record FakeAgentOptions(Uri Server, string Code, string MacAddress, bool TrustDevelopmentCertificate, string? CaFile)
{
    public const string AgentVersion = "fake-agent-0.1";

    public const string Usage = """
        Uso: Underdome.FakeAgent --server https://localhost:5443 --code XXXX-XXXX [--mac 02-00-00-00-00-01]
                                 [--trust-dev-certificate | --ca <root.cer>]
          --trust-dev-certificate  solo sviluppo: accetta il certificato di sviluppo, solo con server localhost/loopback
          --ca <root.cer>          accetta solo certificati firmati da questa CA (come l'agente vero)
        """;

    public static FakeAgentOptions Parse(string[] args)
    {
        Uri? server = null;
        string? code = null;
        var mac = "02-00-00-00-00-01";
        var trustDev = false;
        string? ca = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--server":
                    var rawServer = Next(args, ref i);
                    if (!Uri.TryCreate(rawServer, UriKind.Absolute, out server))
                    {
                        throw new ArgumentException($"Indirizzo --server non valido: {rawServer}");
                    }

                    break;
                case "--code":
                    code = Next(args, ref i);
                    break;
                case "--mac":
                    mac = Next(args, ref i);
                    break;
                case "--trust-dev-certificate":
                    trustDev = true;
                    break;
                case "--ca":
                    ca = Next(args, ref i);
                    break;
                default:
                    throw new ArgumentException($"Argomento sconosciuto: {args[i]}");
            }
        }

        if (server is null || string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException("Servono --server e --code.");
        }

        if (server.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Il server si raggiunge solo in HTTPS (SC-13).");
        }

        if (trustDev && ca is not null)
        {
            throw new ArgumentException("Usa --trust-dev-certificate oppure --ca, non entrambi.");
        }

        if (trustDev && !IsLoopback(server))
        {
            throw new ArgumentException("--trust-dev-certificate e' ammesso solo con un server localhost/loopback.");
        }

        return new FakeAgentOptions(server, code, mac, trustDev, ca);
    }

    public static bool IsLoopback(Uri server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return server.IsLoopback || (IPAddress.TryParse(server.IdnHost, out var ip) && IPAddress.IsLoopback(ip));
    }

    private static string Next(string[] args, ref int i)
        => ++i < args.Length ? args[i] : throw new ArgumentException($"Manca il valore di {args[i - 1]}.");
}
