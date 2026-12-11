using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Time;
using Underdome.Server.Wake;

namespace Underdome.Server.Admin;

/// <summary>
/// Riga di comando di amministrazione (piano 010, par. 5.8; piano 014, par. 5.4; piano 016, par. 5.7; D-29, Q44):
/// <c>enrollment-code</c>, <c>revoke-token</c>, <c>stations</c>, <c>wake</c>,
/// <c>create-operator</c>, <c>reset-pin</c>, <c>operators</c>, <c>help</c>.
/// Solo da processo elevato (in <c>Development</c> i comandi operatore funzionano anche senza elevazione UAC, Q44).
/// Mai codici o PIN nei log o negli argomenti di processo. Non migra e non crea il database: lo fa il servizio all'avvio.
/// Codici di uscita: 0 riuscito, 1 operazione non riuscita, 3 database/chiavi non disponibili,
/// 4 postazione/operatore inesistente, 5 non amministratore, 64 argomenti non validi.
/// </summary>
// Req: SC-13, WL-01, PN-14, SC-14, NF-06
public sealed class AdminCli
{
    public const int ExitSuccess = 0;
    public const int ExitOperationFailed = 1;
    public const int ExitDatabaseUnavailable = 3;
    public const int ExitStationNotFound = 4;
    public const int ExitNotFound = ExitStationNotFound;
    public const int ExitNotElevated = 5;
    public const int ExitUsage = 64;

    /// <summary>Canale registrato in <c>AuditEntry.DetailsJson</c>.</summary>
    public const string Via = "cli";

    private readonly Func<IHost> _hostFactory;
    private readonly IElevationCheck _elevation;
    private readonly TextWriter _output;
    private readonly TextWriter _error;
    private readonly TextReader _input;
    private readonly Func<string, string?> _readSecret;
    private readonly string _environmentName;

    public AdminCli(
        Func<IHost> hostFactory,
        IElevationCheck elevation,
        TextWriter output,
        TextWriter error,
        TextReader? input = null,
        Func<string, string?>? readSecret = null,
        string? environmentName = null)
    {
        _hostFactory = hostFactory;
        _elevation = elevation;
        _output = output;
        _error = error;
        _input = input ?? Console.In;
        _readSecret = readSecret ?? ReadSecretFromConsole;
        _environmentName = string.IsNullOrWhiteSpace(environmentName) ? Environments.Production : environmentName;
    }

    /// <summary>Vero se il processo e' stato avviato come <c>Underdome.Server.exe admin …</c>.</summary>
    public static bool IsAdminCommand(string[] args)
        => args is { Length: > 0 } && string.Equals(args[0], "admin", StringComparison.OrdinalIgnoreCase);

    /// <summary>Risolve l'ambiente effettivo della CLI: <c>Development</c> (bypass UAC per comandi operatore, Q44)
    /// e' ammesso solo se accanto all'eseguibile esiste <c>appsettings.Development.json</c> (escluso dal publish).</summary>
    public static string ResolveCliEnvironment(string resolvedEnv, string baseDirectory)
        => string.Equals(resolvedEnv, Environments.Development, StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(baseDirectory, "appsettings.Development.json"))
            ? Environments.Development
            : Environments.Production;

    /// <summary>Punto di ingresso da <c>Program.cs</c>.</summary>
    public static Task<int> RunFromCommandLineAsync(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var cli = new AdminCli(
            () => AdminHost.Build(),
            new WindowsElevationCheck(),
            Console.Out,
            Console.Error,
            Console.In,
            environmentName: ResolveCliEnvironment(AdminHost.ResolveEnvironment(), AppContext.BaseDirectory));
        return cli.RunAsync(args.Skip(1).ToArray());
    }

    /// <summary>Esegue un comando (argomenti dopo <c>admin</c>).</summary>
    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryParse(args, out var parsed, out var parseError))
        {
            await _error.WriteLineAsync(parseError ?? "Argomenti non validi.").ConfigureAwait(false);
            await WriteUsageAsync(_error).ConfigureAwait(false);
            return ExitUsage;
        }

        if (parsed.Command == Command.Help)
        {
            await WriteUsageAsync(_output).ConfigureAwait(false);
            return ExitSuccess;
        }

        var allowNonElevatedInDev = IsDevelopment() && parsed.Command is Command.CreateOperator or Command.ResetPin or Command.Operators;
        if (!allowNonElevatedInDev && !_elevation.IsElevated())
        {
            await _error.WriteLineAsync("Serve un prompt dei comandi aperto come amministratore (D-29).").ConfigureAwait(false);
            return ExitNotElevated;
        }

        using var host = _hostFactory();
        var scope = host.Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var services = scope.ServiceProvider;
            if (!await IsDatabaseReadyAsync(services, cancellationToken).ConfigureAwait(false))
            {
                return ExitDatabaseUnavailable;
            }

            try
            {
                return parsed.Command switch
                {
                    Command.EnrollmentCode => await EnrollmentCodeAsync(
                        services.GetRequiredService<AgentAdminService>(),
                        services.GetRequiredService<ServerTimeZone>(),
                        parsed.StationNumber,
                        cancellationToken).ConfigureAwait(false),
                    Command.RevokeToken => await RevokeTokenAsync(
                        services.GetRequiredService<AgentAdminService>(),
                        parsed.StationNumber,
                        cancellationToken).ConfigureAwait(false),
                    Command.WakeStation => await WakeStationAsync(
                        services.GetRequiredService<IWakeService>(),
                        services.GetRequiredService<IOptions<WakeOptions>>().Value,
                        parsed.StationNumber,
                        cancellationToken).ConfigureAwait(false),
                    Command.WakeMac => await WakeMacAsync(
                        services.GetRequiredService<IWakeService>(),
                        services.GetRequiredService<IOptions<WakeOptions>>().Value,
                        parsed.MacAddress!,
                        parsed.BroadcastAddress,
                        cancellationToken).ConfigureAwait(false),
                    Command.CreateOperator => await CreateOperatorAsync(
                        services.GetRequiredService<OperatorService>(),
                        parsed.OperatorName!,
                        parsed.OperatorRole,
                        parsed.PinFromStdin,
                        cancellationToken).ConfigureAwait(false),
                    Command.ResetPin => await ResetPinAsync(
                        services.GetRequiredService<OperatorService>(),
                        parsed.OperatorName!,
                        parsed.PinFromStdin,
                        cancellationToken).ConfigureAwait(false),
                    Command.Operators => await OperatorsAsync(
                        services.GetRequiredService<OperatorService>(),
                        services.GetRequiredService<ServerTimeZone>(),
                        cancellationToken).ConfigureAwait(false),
                    _ => await StationsAsync(
                        services.GetRequiredService<AgentAdminService>(),
                        services.GetRequiredService<ServerTimeZone>(),
                        cancellationToken).ConfigureAwait(false),
                };
            }
            catch (PanelKeysException ex)
            {
                await _error.WriteLineAsync($"Chiavi del pannello non utilizzabili: {ex.Message}").ConfigureAwait(false);
                return ExitDatabaseUnavailable;
            }
        }
    }

    private bool IsDevelopment()
        => string.Equals(_environmentName, Environments.Development, StringComparison.OrdinalIgnoreCase);

    private async Task<int> EnrollmentCodeAsync(AgentAdminService admin, ServerTimeZone zone, int stationNumber, CancellationToken cancellationToken)
    {
        var code = await admin.CreateEnrollmentCodeAsync(stationNumber, Actor.System, Via, cancellationToken).ConfigureAwait(false);
        if (code is null)
        {
            await _error.WriteLineAsync($"La postazione {stationNumber} non esiste.").ConfigureAwait(false);
            return ExitStationNotFound;
        }

        await _output.WriteLineAsync($"Postazione {code.StationNumber}: codice di registrazione {code.Code}").ConfigureAwait(false);
        await _output.WriteLineAsync(
            $"Valido una sola volta, fino alle {zone.ToLocal(code.ExpiresAt).ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture)} (ora della sala). Un nuovo codice sostituisce questo.")
            .ConfigureAwait(false);
        return ExitSuccess;
    }

    private async Task<int> RevokeTokenAsync(AgentAdminService admin, int stationNumber, CancellationToken cancellationToken)
    {
        if (!await admin.RevokeTokenAsync(stationNumber, Actor.System, Via, cancellationToken).ConfigureAwait(false))
        {
            await _error.WriteLineAsync($"La postazione {stationNumber} non esiste.").ConfigureAwait(false);
            return ExitStationNotFound;
        }

        await _output.WriteLineAsync(
            $"Token della postazione {stationNumber} revocato: il servizio chiude la connessione entro la prossima rivalidazione.")
            .ConfigureAwait(false);
        return ExitSuccess;
    }

    private async Task<int> StationsAsync(AgentAdminService admin, ServerTimeZone zone, CancellationToken cancellationToken)
    {
        var rows = await admin.ListStationsAsync(cancellationToken).ConfigureAwait(false);
        const string Format = "{0,-3} {1,-16} {2,-11} {3,-16} {4,-10} {5,-19} {6,-15} {7,-17} {8}";
        await _output.WriteLineAsync(string.Format(CultureInfo.InvariantCulture, Format,
            "N.", "Nome", "Connessione", "Stato", "Token", "Ultimo contatto", "IP", "MAC", "Agente")).ConfigureAwait(false);
        foreach (var row in rows)
        {
            var token = !row.IsEnabled ? "disattiva" : row.HasToken ? "si" : row.HasPendingCode ? "codice" : "no";
            var lastSeen = row.LastSeenAt is { } seen
                ? zone.ToLocal(seen).ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture)
                : "-";
            await _output.WriteLineAsync(string.Format(CultureInfo.InvariantCulture, Format,
                row.Number, row.DisplayName, row.Connectivity == Contracts.Stations.ConnectivityState.Online ? "online" : "offline",
                row.CurrentState, token, lastSeen, row.LastIp ?? "-", row.MacAddress ?? "-", row.AgentVersion ?? "-")).ConfigureAwait(false);
        }

        await _output.WriteLineAsync(
            "Connessione stimata dal database: online se l'ultimo contatto e' piu' recente di Agents:OfflineAfterSeconds.")
            .ConfigureAwait(false);
        return ExitSuccess;
    }

    private async Task<int> WakeStationAsync(
        IWakeService wake,
        WakeOptions options,
        int stationNumber,
        CancellationToken cancellationToken)
    {
        var result = await wake.WakeByNumberAsync(stationNumber, Actor.System, Via, cancellationToken).ConfigureAwait(false);
        switch (result.Outcome)
        {
            case WakeOutcome.Sent:
            {
                var targets = string.Join(", ", result.Targets.Select(static t => t.ToString()));
                await _output.WriteLineAsync(
                    $"Postazione {stationNumber}: pacchetto inviato a {targets} (porta {options.Port}, {options.Repeat} invii).")
                    .ConfigureAwait(false);
                return ExitSuccess;
            }

            case WakeOutcome.NotFound:
                await _error.WriteLineAsync($"La postazione {stationNumber} non esiste.").ConfigureAwait(false);
                return ExitStationNotFound;

            case WakeOutcome.Disabled:
                await _error.WriteLineAsync($"La postazione {stationNumber} e' disabilitata.").ConfigureAwait(false);
                return ExitOperationFailed;

            case WakeOutcome.NoMacAddress:
                await _error.WriteLineAsync($"La postazione {stationNumber} non ha un indirizzo MAC registrato.").ConfigureAwait(false);
                return ExitOperationFailed;

            default:
                await _error.WriteLineAsync($"Invio Wake-on-LAN per la postazione {stationNumber} non riuscito: {result.Error ?? result.Outcome.ToString()}.")
                    .ConfigureAwait(false);
                return ExitOperationFailed;
        }
    }

    private async Task<int> WakeMacAsync(
        IWakeService wake,
        WakeOptions options,
        string normalizedMac,
        IPAddress? broadcastOverride,
        CancellationToken cancellationToken)
    {
        var mac = PhysicalAddress.Parse(normalizedMac);
        var result = await wake.SendDirectAsync(mac, broadcastOverride, Actor.System, Via, cancellationToken).ConfigureAwait(false);
        if (!result.IsSent)
        {
            await _error.WriteLineAsync($"Invio Wake-on-LAN per {normalizedMac} non riuscito: {result.Error ?? result.Outcome.ToString()}.")
                .ConfigureAwait(false);
            return ExitOperationFailed;
        }

        var targets = string.Join(", ", result.Targets.Select(static t => t.ToString()));
        await _output.WriteLineAsync(
            $"Pacchetto inviato a {targets} per {normalizedMac} (porta {options.Port}, {options.Repeat} invii).")
            .ConfigureAwait(false);
        return ExitSuccess;
    }

    private async Task<int> CreateOperatorAsync(
        OperatorService operators,
        string name,
        OperatorRole role,
        bool pinFromStdin,
        CancellationToken cancellationToken)
    {
        var pin = await ReadPinAsync(pinFromStdin, cancellationToken).ConfigureAwait(false);
        if (pin is null)
        {
            return ExitOperationFailed;
        }

        var result = await operators.CreateAsync(name, pin, role, Actor.System, Via, cancellationToken).ConfigureAwait(false);
        if (result.Status != OperatorMutationStatus.Ok)
        {
            await _error.WriteLineAsync(result.Error ?? "Creazione operatore non riuscita.").ConfigureAwait(false);
            return ExitOperationFailed;
        }

        var created = result.Operator!;
        await _output.WriteLineAsync($"Operatore '{created.Name}' ({created.Role}) creato (id: {created.Id:D}).").ConfigureAwait(false);
        return ExitSuccess;
    }

    private async Task<int> ResetPinAsync(
        OperatorService operators,
        string name,
        bool pinFromStdin,
        CancellationToken cancellationToken)
    {
        var pin = await ReadPinAsync(pinFromStdin, cancellationToken).ConfigureAwait(false);
        if (pin is null)
        {
            return ExitOperationFailed;
        }

        var result = await operators.ResetPinByNameAsync(name, pin, Actor.System, Via, cancellationToken).ConfigureAwait(false);
        switch (result.Status)
        {
            case OperatorMutationStatus.Ok:
                await _output.WriteLineAsync(
                    $"PIN reimpostato per '{result.Operator!.Name}': blocco azzerato e sessioni precedenti invalidate.")
                    .ConfigureAwait(false);
                return ExitSuccess;

            case OperatorMutationStatus.NotFound:
                await _error.WriteLineAsync(result.Error ?? $"Operatore '{name}' non trovato.").ConfigureAwait(false);
                return ExitNotFound;

            default:
                await _error.WriteLineAsync(result.Error ?? "Reimpostazione PIN non riuscita.").ConfigureAwait(false);
                return ExitOperationFailed;
        }
    }

    private async Task<int> OperatorsAsync(OperatorService operators, ServerTimeZone zone, CancellationToken cancellationToken)
    {
        var list = await operators.ListAllAsync(cancellationToken).ConfigureAwait(false);
        if (list.Count == 0)
        {
            await _output.WriteLineAsync("Nessun operatore registrato.").ConfigureAwait(false);
            return ExitSuccess;
        }

        const string Format = "{0,-24} {1,-10} {2,-13} {3}";
        await _output.WriteLineAsync(string.Format(CultureInfo.InvariantCulture, Format, "Nome", "Ruolo", "Stato", "Blocco"))
            .ConfigureAwait(false);
        foreach (var op in list)
        {
            var status = op.IsEnabled ? "attivo" : "disabilitato";
            var lockout = op.LockedUntil is { } until
                ? $"bloccato fino al {zone.ToLocal(until).ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture)}"
                : "-";
            await _output.WriteLineAsync(string.Format(CultureInfo.InvariantCulture, Format, op.Name, op.Role, status, lockout))
                .ConfigureAwait(false);
        }

        return ExitSuccess;
    }

    private async Task<string?> ReadPinAsync(bool fromStdin, CancellationToken cancellationToken)
    {
        if (fromStdin)
        {
            var line = await _input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(line))
            {
                await _error.WriteLineAsync("PIN mancante su stdin.").ConfigureAwait(false);
                return null;
            }

            return line.TrimEnd('\r', '\n');
        }

        var first = _readSecret("PIN: ");
        if (string.IsNullOrEmpty(first))
        {
            await _error.WriteLineAsync("PIN vuoto o operazione annullata.").ConfigureAwait(false);
            return null;
        }

        var confirm = _readSecret("Conferma PIN: ");
        if (!string.Equals(first, confirm, StringComparison.Ordinal))
        {
            await _error.WriteLineAsync("I due PIN non coincidono.").ConfigureAwait(false);
            return null;
        }

        return first;
    }

    private string? ReadSecretFromConsole(string prompt)
    {
        _output.Write(prompt);
        var buffer = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                _output.WriteLine();
                return buffer.ToString();
            }

            if (key.Key == ConsoleKey.Escape)
            {
                _output.WriteLine();
                return null;
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (buffer.Length > 0)
                {
                    buffer.Length--;
                }

                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                buffer.Append(key.KeyChar);
            }
        }
    }

    private async Task<bool> IsDatabaseReadyAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var location = services.GetRequiredService<DatabaseLocation>();
        if (!File.Exists(location.DatabaseFile))
        {
            await _error.WriteLineAsync($"Database non trovato ({location.DatabaseFile}): avvia prima il servizio.").ConfigureAwait(false);
            return false;
        }

        var db = services.GetRequiredService<UnderdomeDbContext>();
        var pending = await db.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false);
        if (pending.Any())
        {
            await _error.WriteLineAsync("Il database non e' aggiornato: avvia prima il servizio, che applica le migrazioni.").ConfigureAwait(false);
            return false;
        }

        return true;
    }

    private static Task WriteUsageAsync(TextWriter writer) => writer.WriteLineAsync(
        """
        Uso (da prompt dei comandi come amministratore; in Development i comandi operatore non richiedono elevazione):
          Underdome.Server.exe admin enrollment-code --station <n>                         genera il codice di registrazione (10 minuti, monouso)
          Underdome.Server.exe admin revoke-token --station <n>                            revoca il token della postazione
          Underdome.Server.exe admin stations                                              elenco delle postazioni con lo stato di connessione
          Underdome.Server.exe admin wake --station <n>                                    invia il magic packet al MAC registrato della postazione
          Underdome.Server.exe admin wake --mac <MAC> [--broadcast <ip>]                   invia il magic packet a un MAC (collaudo PC pilota)
          Underdome.Server.exe admin create-operator --name <nome> --role <Admin|Operator> [--pin-stdin]
                                                                                           crea un operatore (PIN richiesto senza echo o da stdin)
          Underdome.Server.exe admin reset-pin --name <nome> [--pin-stdin]                 reimposta il PIN e azzera eventuale blocco
          Underdome.Server.exe admin operators                                             elenco degli operatori registrati
          Underdome.Server.exe admin help                                                  questo aiuto
        Codici di uscita: 0 riuscito, 1 operazione non riuscita, 3 database/chiavi non disponibili, 4 elemento inesistente, 5 non amministratore, 64 argomenti non validi.
        """);

    private static bool TryParse(IReadOnlyList<string> args, out ParsedArgs parsed, out string? error)
    {
        parsed = default;
        error = null;
        if (args.Count == 0)
        {
            return false;
        }

        // Mai accettare --pin sulla riga di comando (i parametri di processo compaiono in process list/log).
        if (args.Any(a => string.Equals(a, "--pin", StringComparison.OrdinalIgnoreCase)
                || a.StartsWith("--pin=", StringComparison.OrdinalIgnoreCase)))
        {
            error = "SC-13: --pin non e' ammesso sugli argomenti di riga di comando; usa il prompt interattivo o --pin-stdin.";
            return false;
        }

        switch (args[0].ToUpperInvariant())
        {
            case "HELP" or "--HELP" or "-H" or "/?" when args.Count == 1:
                parsed = new ParsedArgs(Command.Help);
                return true;
            case "STATIONS" when args.Count == 1:
                parsed = new ParsedArgs(Command.Stations);
                return true;
            case "OPERATORS" when args.Count == 1:
                parsed = new ParsedArgs(Command.Operators);
                return true;
            case "ENROLLMENT-CODE":
                if (!TryParseStation(args, out var enrollStation))
                {
                    return false;
                }

                parsed = new ParsedArgs(Command.EnrollmentCode, StationNumber: enrollStation);
                return true;
            case "REVOKE-TOKEN":
                if (!TryParseStation(args, out var revokeStation))
                {
                    return false;
                }

                parsed = new ParsedArgs(Command.RevokeToken, StationNumber: revokeStation);
                return true;
            case "WAKE":
                return TryParseWake(args, out parsed);
            case "CREATE-OPERATOR":
                return TryParseCreateOperator(args, out parsed);
            case "RESET-PIN":
                return TryParseResetPin(args, out parsed);
            default:
                return false;
        }
    }

    private static bool TryParseStation(IReadOnlyList<string> args, out int stationNumber)
    {
        stationNumber = 0;
        return args.Count == 3
            && string.Equals(args[1], "--station", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out stationNumber)
            && stationNumber > 0;
    }

    private static bool TryParseWake(IReadOnlyList<string> args, out ParsedArgs parsed)
    {
        parsed = default;
        if (args.Count == 3 && string.Equals(args[1], "--station", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var stationNumber) || stationNumber <= 0)
            {
                return false;
            }

            parsed = new ParsedArgs(Command.WakeStation, StationNumber: stationNumber);
            return true;
        }

        if (args.Count is not (3 or 5))
        {
            return false;
        }

        string? normalizedMac = null;
        IPAddress? broadcast = null;
        for (var i = 1; i < args.Count; i += 2)
        {
            var flag = args[i];
            var value = args[i + 1];
            if (string.Equals(flag, "--mac", StringComparison.OrdinalIgnoreCase))
            {
                if (normalizedMac is not null || !NetworkFormats.TryNormalizeMac(value, out normalizedMac))
                {
                    return false;
                }
            }
            else if (string.Equals(flag, "--broadcast", StringComparison.OrdinalIgnoreCase))
            {
                if (broadcast is not null || !WakeOptionsValidator.TryParseValidBroadcastIpv4(value, out broadcast))
                {
                    return false;
                }
            }
            else
            {
                return false;
            }
        }

        if (normalizedMac is null)
        {
            return false;
        }

        parsed = new ParsedArgs(Command.WakeMac, MacAddress: normalizedMac, BroadcastAddress: broadcast);
        return true;
    }

    private static bool TryParseCreateOperator(IReadOnlyList<string> args, out ParsedArgs parsed)
    {
        parsed = default;
        string? name = null;
        OperatorRole? role = null;
        var pinFromStdin = false;

        for (var i = 1; i < args.Count; i++)
        {
            var token = args[i];
            if (string.Equals(token, "--pin-stdin", StringComparison.OrdinalIgnoreCase))
            {
                if (pinFromStdin)
                {
                    return false;
                }

                pinFromStdin = true;
            }
            else if (string.Equals(token, "--name", StringComparison.OrdinalIgnoreCase))
            {
                if (name is not null || i + 1 >= args.Count || !OperatorService.TryNormalizeName(args[i + 1], out var normalized))
                {
                    return false;
                }

                name = normalized;
                i++;
            }
            else if (string.Equals(token, "--role", StringComparison.OrdinalIgnoreCase))
            {
                if (role is not null || i + 1 >= args.Count || !OperatorService.TryParseRole(args[i + 1], out var parsedRole))
                {
                    return false;
                }

                role = parsedRole;
                i++;
            }
            else
            {
                return false;
            }
        }

        if (name is null || role is null)
        {
            return false;
        }

        parsed = new ParsedArgs(Command.CreateOperator, OperatorName: name, OperatorRole: role.Value, PinFromStdin: pinFromStdin);
        return true;
    }

    private static bool TryParseResetPin(IReadOnlyList<string> args, out ParsedArgs parsed)
    {
        parsed = default;
        string? name = null;
        var pinFromStdin = false;

        for (var i = 1; i < args.Count; i++)
        {
            var token = args[i];
            if (string.Equals(token, "--pin-stdin", StringComparison.OrdinalIgnoreCase))
            {
                if (pinFromStdin)
                {
                    return false;
                }

                pinFromStdin = true;
            }
            else if (string.Equals(token, "--name", StringComparison.OrdinalIgnoreCase))
            {
                if (name is not null || i + 1 >= args.Count || !OperatorService.TryNormalizeName(args[i + 1], out var normalized))
                {
                    return false;
                }

                name = normalized;
                i++;
            }
            else
            {
                return false;
            }
        }

        if (name is null)
        {
            return false;
        }

        parsed = new ParsedArgs(Command.ResetPin, OperatorName: name, PinFromStdin: pinFromStdin);
        return true;
    }

    private readonly record struct ParsedArgs(
        Command Command,
        int StationNumber = 0,
        string? MacAddress = null,
        IPAddress? BroadcastAddress = null,
        string? OperatorName = null,
        OperatorRole OperatorRole = default,
        bool PinFromStdin = false);

    private enum Command
    {
        Help,
        Stations,
        EnrollmentCode,
        RevokeToken,
        WakeStation,
        WakeMac,
        CreateOperator,
        ResetPin,
        Operators,
    }
}
