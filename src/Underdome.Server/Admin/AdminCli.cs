using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Persistence;
using Underdome.Server.Time;
using Underdome.Server.Wake;

namespace Underdome.Server.Admin;

/// <summary>
/// Riga di comando di amministrazione (piano 010, par. 5.8; piano 014, par. 5.4; D-29), finche' non c'e' il pannello (M3):
/// <c>Underdome.Server.exe admin enrollment-code --station &lt;n&gt;</c>, <c>revoke-token --station &lt;n&gt;</c>,
/// <c>stations</c>, <c>wake --station &lt;n&gt;</c>, <c>wake --mac &lt;AA-BB-CC-DD-EE-FF&gt; [--broadcast &lt;ip&gt;]</c>, <c>help</c>.
/// Solo da processo elevato. Il codice di registrazione compare solo sulla console,
/// mai nei log. Non migra e non crea il database: lo fa il servizio all'avvio.
/// Codici di uscita: 0 riuscito, 1 operazione non riuscita, 3 database non disponibile, 4 postazione inesistente,
/// 5 non amministratore, 64 argomenti non validi.
/// </summary>
// Req: SC-13, WL-01, NF-06
public sealed class AdminCli
{
    public const int ExitSuccess = 0;
    public const int ExitOperationFailed = 1;
    public const int ExitDatabaseUnavailable = 3;
    public const int ExitStationNotFound = 4;
    public const int ExitNotElevated = 5;
    public const int ExitUsage = 64;

    /// <summary>Canale registrato in <c>AuditEntry.DetailsJson</c>.</summary>
    public const string Via = "cli";

    private readonly Func<IHost> _hostFactory;
    private readonly IElevationCheck _elevation;
    private readonly TextWriter _output;
    private readonly TextWriter _error;

    public AdminCli(Func<IHost> hostFactory, IElevationCheck elevation, TextWriter output, TextWriter error)
    {
        _hostFactory = hostFactory;
        _elevation = elevation;
        _output = output;
        _error = error;
    }

    /// <summary>Vero se il processo e' stato avviato come <c>Underdome.Server.exe admin …</c>.</summary>
    public static bool IsAdminCommand(string[] args)
        => args is { Length: > 0 } && string.Equals(args[0], "admin", StringComparison.OrdinalIgnoreCase);

    /// <summary>Punto di ingresso da <c>Program.cs</c>.</summary>
    public static Task<int> RunFromCommandLineAsync(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var cli = new AdminCli(() => AdminHost.Build(), new WindowsElevationCheck(), Console.Out, Console.Error);
        return cli.RunAsync(args.Skip(1).ToArray());
    }

    /// <summary>Esegue un comando (argomenti dopo <c>admin</c>).</summary>
    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryParse(args, out var parsed))
        {
            await _error.WriteLineAsync("Argomenti non validi.").ConfigureAwait(false);
            await WriteUsageAsync(_error).ConfigureAwait(false);
            return ExitUsage;
        }

        if (parsed.Command == Command.Help)
        {
            await WriteUsageAsync(_output).ConfigureAwait(false);
            return ExitSuccess;
        }

        if (!_elevation.IsElevated())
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
                _ => await StationsAsync(
                    services.GetRequiredService<AgentAdminService>(),
                    services.GetRequiredService<ServerTimeZone>(),
                    cancellationToken).ConfigureAwait(false),
            };
        }
    }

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
        Uso (da prompt dei comandi come amministratore):
          Underdome.Server.exe admin enrollment-code --station <n>        genera il codice di registrazione (10 minuti, monouso)
          Underdome.Server.exe admin revoke-token --station <n>           revoca il token della postazione
          Underdome.Server.exe admin stations                             elenco delle postazioni con lo stato di connessione
          Underdome.Server.exe admin wake --station <n>                   invia il magic packet al MAC registrato della postazione
          Underdome.Server.exe admin wake --mac <MAC> [--broadcast <ip>]  invia il magic packet a un MAC (collaudo PC pilota)
          Underdome.Server.exe admin help                                 questo aiuto
        Codici di uscita: 0 riuscito, 1 operazione non riuscita, 3 database non disponibile, 4 postazione inesistente, 5 non amministratore, 64 argomenti non validi.
        """);

    private static bool TryParse(IReadOnlyList<string> args, out ParsedArgs parsed)
    {
        parsed = default;
        if (args.Count == 0)
        {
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

    private readonly record struct ParsedArgs(
        Command Command,
        int StationNumber = 0,
        string? MacAddress = null,
        IPAddress? BroadcastAddress = null);

    private enum Command
    {
        Help,
        Stations,
        EnrollmentCode,
        RevokeToken,
        WakeStation,
        WakeMac,
    }
}
