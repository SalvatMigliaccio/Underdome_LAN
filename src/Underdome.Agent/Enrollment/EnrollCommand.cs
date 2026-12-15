using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Security;
using Underdome.Agent.Storage;
using Underdome.Agent.Tls;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Enrollment;

/// <summary>Argomenti di <c>enroll</c> (piano 036, par. 5.5).</summary>
internal sealed record EnrollArguments(Uri Server, string? CaFile, string? CaSha256, string? Code);

/// <summary>
/// Sottocomando <c>enroll</c> (piano 036, par. 5.5, Q71): verifica elevazione (in <c>Wts</c>) e impronta della CA prima
/// di contattare il server, chiede il codice senza eco se manca <c>--code</c>, chiama <c>POST /agent/enroll</c> con la
/// validazione TLS fissata e salva token (DPAPI), CA e <c>agent.settings.json</c>. Mai token o codice in output o nei log.
/// </summary>
// Req: SC-13, SC-01, WL-01, NF-09
internal sealed class EnrollCommand
{
    public const string Usage =
        "Uso: Underdome.Agent.exe enroll --server https://<server>:<porta> --ca-file <root.cer> --ca-sha256 <impronta> [--code XXXX-XXXX]";

    private readonly AgentOptions _options;
    private readonly IHostEnvironment _environment;
    private readonly DataDirectories _directories;
    private readonly IAgentJournal _journal;
    private readonly TokenStore _tokens;
    private readonly IElevationCheck _elevation;
    private readonly IAgentConsole _console;
    private readonly IMacAddressResolver _mac;
    private readonly IAgentHttpHandlerFactory _handlers;
    private readonly TimeProvider _time;
    private readonly ILogger<EnrollCommand> _logger;

    public EnrollCommand(
        IOptions<AgentOptions> options,
        IHostEnvironment environment,
        DataDirectories directories,
        IAgentJournal journal,
        TokenStore tokens,
        IElevationCheck elevation,
        IAgentConsole console,
        IMacAddressResolver mac,
        IAgentHttpHandlerFactory handlers,
        TimeProvider time,
        ILogger<EnrollCommand> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _environment = environment;
        _directories = directories;
        _journal = journal;
        _tokens = tokens;
        _elevation = elevation;
        _console = console;
        _mac = mac;
        _handlers = handlers;
        _time = time;
        _logger = logger;
    }

    /// <summary>Versione dell'agente dichiarata al server (solo caratteri ammessi dal server).</summary>
    public static string AgentVersion =>
        typeof(EnrollCommand).Assembly.GetName().Version?.ToString() ?? "0.0.0.0";

    /// <summary>Analizza gli argomenti dopo <c>enroll</c>. Restituisce <see langword="null"/> e un messaggio se errati.</summary>
    public static EnrollArguments? Parse(IReadOnlyList<string> args, out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        error = null;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            string name;
            string? value;
            var eq = arg.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0)
            {
                name = arg[..eq];
                value = arg[(eq + 1)..];
            }
            else
            {
                name = arg;
                value = i + 1 < args.Count ? args[++i] : null;
            }

            if (name is not ("--server" or "--ca-file" or "--ca-sha256" or "--code") || string.IsNullOrWhiteSpace(value))
            {
                error = "Argomento non valido o senza valore: " + (name.StartsWith("--", StringComparison.Ordinal) ? name : "(valore)");
                return null;
            }

            if (!values.TryAdd(name, value.Trim()))
            {
                error = "Argomento ripetuto: " + name;
                return null;
            }
        }

        if (!values.TryGetValue("--server", out var server) || !AgentOptionsValidator.IsValidServerUrl(server, out var uri))
        {
            error = "--server deve essere un indirizzo https:// assoluto (es. https://tablet:porta).";
            return null;
        }

        values.TryGetValue("--ca-file", out var caFile);
        values.TryGetValue("--ca-sha256", out var caSha);
        values.TryGetValue("--code", out var code);
        if ((caFile is null) != (caSha is null))
        {
            error = "--ca-file e --ca-sha256 vanno indicati insieme.";
            return null;
        }

        return new EnrollArguments(uri!, caFile is null ? null : Path.GetFullPath(caFile), caSha, code);
    }

    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        var parsed = Parse(args, out var parseError);
        if (parsed is null)
        {
            _console.WriteError(parseError!);
            _console.WriteError(Usage);
            return AgentExitCodes.Usage;
        }

        // Req: SC-01 - sulla postazione vera solo un amministratore registra la postazione.
        if (_options.SessionMode == AgentSessionMode.Wts && !_elevation.IsElevated())
        {
            _console.WriteError("Serve un prompt dei comandi elevato (Esegui come amministratore).");
            return AgentExitCodes.Usage;
        }

        var trustDev = parsed.CaFile is null;
        if (trustDev
            && !(_options.Tls.TrustDevelopmentCertificate && _environment.IsDevelopment() && AgentOptionsValidator.IsLoopbackHost(parsed.Server)))
        {
            _console.WriteError("Mancano --ca-file e --ca-sha256 (il certificato di sviluppo vale solo in Development verso localhost).");
            _console.WriteError(Usage);
            return AgentExitCodes.Usage;
        }

        ServerCertificateValidator validator;
        byte[]? caBytes = null;
        try
        {
            validator = ServerCertificateValidator.Create(parsed.Server, parsed.CaFile, parsed.CaSha256, trustDev);
            if (parsed.CaFile is not null)
            {
                caBytes = await File.ReadAllBytesAsync(parsed.CaFile, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (CaFingerprintMismatchException)
        {
            _console.WriteError("L'impronta SHA-256 di " + parsed.CaFile + " non coincide con --ca-sha256: controllare root.cer.sha256.txt sul server.");
            return AgentExitCodes.InvalidConfiguration;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            _console.WriteError("CA non leggibile: " + parsed.CaFile);
            return AgentExitCodes.InvalidConfiguration;
        }

        using (validator)
        {
            var code = parsed.Code ?? _console.ReadSecret("Codice di registrazione (non viene mostrato): ");
            code = code?.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code))
            {
                _console.WriteError("Codice di registrazione mancante.");
                return AgentExitCodes.Usage;
            }

            try
            {
                _directories.Prepare();
                await _journal.InitializeAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (AgentStartupException ex)
            {
                _console.WriteError("Cartella dei dati non valida: " + ex.Message);
                return ex.ExitCode;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
            {
                _console.WriteError("Journal locale non apribile in " + _directories.DataDirectory + ".");
                return AgentExitCodes.InvalidConfiguration;
            }

            var mac = await _mac.ResolveAsync(parsed.Server, cancellationToken).ConfigureAwait(false);
            if (mac is null)
            {
                _console.WriteError("MAC della scheda di rete non determinabile: impostare Agent:MacAddressOverride.");
                return AgentExitCodes.InvalidConfiguration;
            }

            var server = parsed.Server.GetLeftPart(UriPartial.Authority);
            EnrollResponse? response;
            using (var http = new HttpClient(_handlers.Create(validator), disposeHandler: true) { BaseAddress = parsed.Server, Timeout = TimeSpan.FromSeconds(30) })
            {
                try
                {
                    using var result = await http.PostAsJsonAsync(
                        new Uri(AgentProtocol.EnrollPath, UriKind.Relative),
                        new EnrollRequest(code, mac, AgentVersion),
                        AgentJson.Options,
                        cancellationToken).ConfigureAwait(false);
                    switch (result.StatusCode)
                    {
                        case HttpStatusCode.OK:
                            response = await result.Content.ReadFromJsonAsync<EnrollResponse>(AgentJson.Options, cancellationToken).ConfigureAwait(false);
                            break;
                        case HttpStatusCode.Unauthorized:
                            AgentLog.EnrollRejected(_logger, server, (int)result.StatusCode);
                            _console.WriteError("Codice non valido o scaduto.");
                            return AgentExitCodes.OperationalError;
                        case HttpStatusCode.TooManyRequests:
                            AgentLog.EnrollRejected(_logger, server, (int)result.StatusCode);
                            _console.WriteError("Troppi tentativi, riprova tra un minuto.");
                            return AgentExitCodes.OperationalError;
                        default:
                            AgentLog.EnrollRejected(_logger, server, (int)result.StatusCode);
                            _console.WriteError(string.Create(CultureInfo.InvariantCulture, $"Registrazione rifiutata dal server: HTTP {(int)result.StatusCode}."));
                            return AgentExitCodes.OperationalError;
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or AuthenticationException or JsonException
                    || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
                {
                    // Mai il messaggio dell'eccezione: potrebbe riportare parti della richiesta.
                    var kind = ex.GetType().Name;
                    AgentLog.EnrollUnreachable(_logger, server, kind);
                    _console.WriteError("Server " + server + " non raggiungibile o certificato non valido (" + kind + ").");
                    return AgentExitCodes.OperationalError;
                }
            }

            if (response is null || string.IsNullOrWhiteSpace(response.Token) || response.StationNumber < 1)
            {
                _console.WriteError("Risposta di registrazione non valida.");
                return AgentExitCodes.OperationalError;
            }

            var now = _time.GetUtcNow();
            await _journal.ResetForEnrollmentAsync(response.StationId, response.StationNumber, _tokens.Protect(response.Token), now, cancellationToken)
                .ConfigureAwait(false);

            string? caCopy = null;
            if (caBytes is not null)
            {
                caCopy = _directories.CaCopyPath;
                await AtomicFile.WriteAllBytesAsync(caCopy, caBytes, cancellationToken).ConfigureAwait(false);
            }

            await WriteSettingsAsync(parsed, caCopy, response, cancellationToken).ConfigureAwait(false);
            AgentLog.EnrollSucceeded(_logger, response.StationNumber, server, mac);
            _console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Postazione {response.StationNumber} registrata."));
            return AgentExitCodes.Success;
        }
    }

    private async Task WriteSettingsAsync(EnrollArguments parsed, string? caCopy, EnrollResponse response, CancellationToken cancellationToken)
    {
        var server = new Dictionary<string, object?>
        {
            ["Url"] = parsed.Server.GetLeftPart(UriPartial.Authority),
            ["StationNumber"] = response.StationNumber,
            ["StationId"] = response.StationId.ToString("D"),
        };
        if (caCopy is not null)
        {
            server["CaCertificateFile"] = caCopy;
            server["CaSha256"] = AgentOptionsValidator.NormalizeSha256(parsed.CaSha256);
        }

        var document = new Dictionary<string, object?>
        {
            ["_comment"] = "Scritto da 'Underdome.Agent.exe enroll'. Nessun segreto: il token e' cifrato nel journal.",
            ["Agent"] = new Dictionary<string, object?> { ["Server"] = server },
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(document, SettingsJson);
        await AtomicFile.WriteAllBytesAsync(_directories.SettingsPath, json, cancellationToken).ConfigureAwait(false);
    }

    private static readonly JsonSerializerOptions SettingsJson = CreateSettingsJson();

    private static JsonSerializerOptions CreateSettingsJson()
    {
        var options = new JsonSerializerOptions { WriteIndented = true };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}

/// <summary>Scrittura atomica: file temporaneo nella stessa cartella e rinomina.</summary>
internal static class AtomicFile
{
    public static async Task WriteAllBytesAsync(string path, byte[] content, CancellationToken cancellationToken)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, content, cancellationToken).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }
}
