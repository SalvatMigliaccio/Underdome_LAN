using System.Net;
using System.Text.RegularExpressions;

namespace Underdome.Tools.FakeAgent;

/// <summary>Argomenti della riga di comando dell'agente simulato (piani 010 e 021).</summary>
// Req: SC-13, NF-09
internal sealed partial record FakeAgentOptions(
    Uri Server,
    string? Code,
    string MacAddress,
    bool TrustDevelopmentCertificate,
    string? CaFile,
    string? TokenFile = null,
    bool AutoCleanup = true,
    bool Interactive = true,
    string? CodeEnvironmentVariable = null)
{
    public const string AgentVersion = "fake-agent-0.2";

    public const string Usage = """
        Uso: Underdome.FakeAgent --server https://localhost:5443 (--code XXXX-XXXX | --code-env <NOME> | --token-file <percorso>)
                                 [--mac 02-00-00-00-00-01] [--auto-cleanup true|false] [--no-interactive]
                                 [--trust-dev-certificate | --ca <root.cer>]
          --code <codice>          codice monouso di registrazione; se abbinato a --token-file salva il token cifrato DPAPI
          --code-env <NOME>        legge il codice monouso dalla variabile d'ambiente <NOME> (non visibile nella riga di comando)
          --token-file <percorso>  solo sviluppo: legge/salva il token cifrato DPAPI CurrentUser (mai in chiaro)
          --auto-cleanup <bool>    true (predefinito): completa automaticamente la pulizia dopo 2 s; false: manuale (clean-ok/clean-fail)
          --no-auto-cleanup        equivalente a --auto-cleanup false
          --no-interactive         modalita' non interattiva (non legge stdin, adatta a esecuzione in background)
          --trust-dev-certificate  solo sviluppo: accetta il certificato di sviluppo, solo con server localhost/loopback
          --ca <root.cer>          accetta solo certificati firmati da questa CA (come l'agente vero)
        """;

    /// <summary>Analizza gli argomenti. <paramref name="readEnvironment"/> (predefinito
    /// <see cref="Environment.GetEnvironmentVariable(string)"/>) legge la variabile di <c>--code-env</c>;
    /// i messaggi di errore non contengono mai il valore del codice (SC-13, piano 030 par. 5.3).</summary>
    public static FakeAgentOptions Parse(string[] args, Func<string, string?>? readEnvironment = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        readEnvironment ??= Environment.GetEnvironmentVariable;
        Uri? server = null;
        string? code = null;
        string? codeEnv = null;
        var mac = "02-00-00-00-00-01";
        var trustDev = false;
        string? ca = null;
        string? tokenFile = null;
        var autoCleanup = true;
        var interactive = true;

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
                    if (string.IsNullOrWhiteSpace(code))
                    {
                        throw new ArgumentException("Il valore di --code non puo' essere vuoto.");
                    }

                    break;
                case "--code-env":
                    codeEnv = Next(args, ref i);
                    if (!EnvironmentVariableNamePattern().IsMatch(codeEnv))
                    {
                        // Il nome non viene ripetuto: potrebbe essere il codice passato per errore.
                        throw new ArgumentException("Nome di variabile d'ambiente non valido per --code-env (atteso ^[A-Z][A-Z0-9_]{0,63}$).");
                    }

                    break;
                case "--mac":
                    mac = Next(args, ref i);
                    if (string.IsNullOrWhiteSpace(mac))
                    {
                        throw new ArgumentException("Il valore di --mac non puo' essere vuoto.");
                    }

                    break;
                case "--trust-dev-certificate":
                    trustDev = true;
                    break;
                case "--ca":
                    ca = Next(args, ref i);
                    if (string.IsNullOrWhiteSpace(ca))
                    {
                        throw new ArgumentException("Il valore di --ca non puo' essere vuoto.");
                    }

                    break;
                case "--token-file":
                    tokenFile = Next(args, ref i);
                    if (string.IsNullOrWhiteSpace(tokenFile))
                    {
                        throw new ArgumentException("Il valore di --token-file non puo' essere vuoto.");
                    }

                    break;
                case "--auto-cleanup":
                    var rawAuto = Next(args, ref i);
                    if (!bool.TryParse(rawAuto, out autoCleanup))
                    {
                        throw new ArgumentException($"Valore --auto-cleanup non valido (atteso true o false): {rawAuto}");
                    }

                    break;
                case "--no-auto-cleanup":
                    autoCleanup = false;
                    break;
                case "--no-interactive":
                    interactive = false;
                    break;
                case "--interactive":
                    interactive = true;
                    break;
                default:
                    throw new ArgumentException($"Argomento sconosciuto: {args[i]}");
            }
        }

        if (server is null)
        {
            throw new ArgumentException("Serve --server.");
        }

        if (codeEnv is not null)
        {
            if (code is not null)
            {
                throw new ArgumentException("Usa --code oppure --code-env, non entrambi.");
            }

            code = readEnvironment(codeEnv);
            if (string.IsNullOrWhiteSpace(code))
            {
                // SC-13: non ripete il nome passato, che per errore potrebbe essere il codice stesso.
                throw new ArgumentException("Variabile d'ambiente indicata da --code-env assente o vuota.");
            }
        }

        if (string.IsNullOrWhiteSpace(code) && string.IsNullOrWhiteSpace(tokenFile))
        {
            throw new ArgumentException("Serve --code, --code-env oppure --token-file.");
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

        return new FakeAgentOptions(server, code, mac, trustDev, ca, tokenFile, autoCleanup, interactive, codeEnv);
    }

    public static bool IsLoopback(Uri server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return server.IsLoopback || (IPAddress.TryParse(server.IdnHost, out var ip) && IPAddress.IsLoopback(ip));
    }

    [GeneratedRegex("^[A-Z][A-Z0-9_]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex EnvironmentVariableNamePattern();

    private static string Next(string[] args, ref int i)
        => ++i < args.Length ? args[i] : throw new ArgumentException($"Manca il valore di {args[i - 1]}.");
}
