using System.Globalization;

namespace Underdome.Tools.FakeAgent;

/// <summary>Tipo di comando interattivo accettato dalla console del simulatore (piano 021, par. 5.3).</summary>
internal enum ConsoleCommandKind
{
    Help,
    Status,
    RequestAccess,
    CancelAccess,
    StartGame,
    StartApp,
    StopGame,
    EndSession,
    StaffCall,
    CleanupOk,
    CleanupFail,
    Gap,
    Catalog,
    Quit,
}

/// <summary>Comando interattivo analizzato da una riga di stdin.</summary>
internal sealed record ParsedConsoleCommand(ConsoleCommandKind Kind, string? Argument = null, int? Minutes = null);

/// <summary>Parser puro dei comandi brevi della console interattiva (piano 021, par. 5.3).</summary>
internal static class ConsoleCommandParser
{
    public static bool TryParse(string? line, out ParsedConsoleCommand? command, out string? error)
    {
        command = null;
        error = null;

        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        var trimmed = line.Trim();
        var spaceIndex = trimmed.IndexOf(' ', StringComparison.Ordinal);
        var verb = (spaceIndex < 0 ? trimmed : trimmed[..spaceIndex]).ToLowerInvariant();
        var arg = spaceIndex < 0 ? null : trimmed[(spaceIndex + 1)..].Trim();
        if (string.IsNullOrWhiteSpace(arg))
        {
            arg = null;
        }

        switch (verb)
        {
            case "help" or "?":
                command = new ParsedConsoleCommand(ConsoleCommandKind.Help);
                return true;

            case "status":
                command = new ParsedConsoleCommand(ConsoleCommandKind.Status);
                return true;

            case "req":
                command = new ParsedConsoleCommand(ConsoleCommandKind.RequestAccess);
                return true;

            case "cancel":
                command = new ParsedConsoleCommand(ConsoleCommandKind.CancelAccess);
                return true;

            case "game":
                command = new ParsedConsoleCommand(ConsoleCommandKind.StartGame, arg);
                return true;

            case "app":
                command = new ParsedConsoleCommand(ConsoleCommandKind.StartApp, arg);
                return true;

            case "stop":
                command = new ParsedConsoleCommand(ConsoleCommandKind.StopGame);
                return true;

            case "end":
                command = new ParsedConsoleCommand(ConsoleCommandKind.EndSession);
                return true;

            case "staff":
                command = new ParsedConsoleCommand(ConsoleCommandKind.StaffCall, arg);
                return true;

            case "clean-ok":
                command = new ParsedConsoleCommand(ConsoleCommandKind.CleanupOk);
                return true;

            case "clean-fail":
                command = new ParsedConsoleCommand(ConsoleCommandKind.CleanupFail, arg);
                return true;

            case "gap":
                if (arg is null || !int.TryParse(arg, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) || minutes <= 0)
                {
                    error = "Uso: gap <minuti> (numero intero positivo, es. gap 10).";
                    return false;
                }

                command = new ParsedConsoleCommand(ConsoleCommandKind.Gap, Minutes: minutes);
                return true;

            case "catalog":
                command = new ParsedConsoleCommand(ConsoleCommandKind.Catalog);
                return true;

            case "quit" or "exit":
                command = new ParsedConsoleCommand(ConsoleCommandKind.Quit);
                return true;

            default:
                error = $"Comando sconosciuto: '{verb}'. Digita 'help' per l'elenco dei comandi.";
                return false;
        }
    }
}

/// <summary>Ciclo di lettura comandi interattivi da console (piano 021, par. 5.3).</summary>
// Req: CV-01, TR-03, TR-04, TR-06, PN-02, PN-05, SC-10, FE-09
internal static class ConsoleCommandLoop
{
    public const string HelpText = """
        Comandi disponibili:
          help                   Stampa questo elenco
          status                 Stato locale, sessione, gioco corrente, tariffa e catalogo
          req                    Invia richiesta di accesso (AccessRequested)
          cancel                 Annulla richiesta di accesso (AccessCancelled)
          game [nome o indice]   Avvia un gioco (voce Game) del catalogo: il tempo parte
          app [nome o indice]    Avvia un launcher o un'app del catalogo (GameStarted, il tempo non parte)
          stop                   Ferma il gioco corrente (GameStopped)
          end                    Richiede chiusura sessione lato cliente (CloseRequested)
          staff [nota]           Invia chiamata staff (ReportAlert StaffCall)
          clean-ok               Completa pulizia manualmente (CleanupSucceeded -> Ready)
          clean-fail [codice]    Simula fallimento pulizia (CleanupFailed -> Blocked)
          gap <minuti>           Invia GapDetected retroattivo sulla sessione aperta
          catalog                Riscarica GET /agent/catalog e stampa le voci
          quit                   Disconnette pulitamente e termina
        """;

    public static async Task RunAsync(
        SimulatedStation station,
        TextReader input,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(station);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);

        WriteLine(output, "Modalita' interattiva attiva. Digita 'help' per i comandi, 'quit' o Ctrl+C per uscire.");

        while (!cancellationToken.IsCancellationRequested)
        {
            Write(output, station.FormatPrompt());

            string? line;
            try
            {
                line = await input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (line is null)
            {
                break;
            }

            if (!ConsoleCommandParser.TryParse(line, out var parsed, out var error))
            {
                if (error is not null)
                {
                    WriteLine(output, error);
                }

                continue;
            }

            try
            {
                var keepRunning = await ExecuteAsync(station, parsed!, output, cancellationToken).ConfigureAwait(false);
                if (!keepRunning)
                {
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                WriteLine(output, $"[ERRORE] {ex.Message}");
            }
        }
    }

    public static async Task<bool> ExecuteAsync(
        SimulatedStation station,
        ParsedConsoleCommand command,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(station);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(output);

        switch (command.Kind)
        {
            case ConsoleCommandKind.Help:
                WriteLine(output, HelpText);
                return true;

            case ConsoleCommandKind.Status:
                WriteLine(output, station.FormatStatus());
                return true;

            case ConsoleCommandKind.RequestAccess:
                await station.RequestAccessAsync(cancellationToken).ConfigureAwait(false);
                return true;

            case ConsoleCommandKind.CancelAccess:
                await station.CancelAccessAsync(cancellationToken).ConfigureAwait(false);
                return true;

            case ConsoleCommandKind.StartGame:
                await station.StartGameAsync(command.Argument, cancellationToken).ConfigureAwait(false);
                return true;

            case ConsoleCommandKind.StartApp:
                await station.StartAppAsync(command.Argument, cancellationToken).ConfigureAwait(false);
                return true;

            case ConsoleCommandKind.StopGame:
                await station.StopGameAsync(cancellationToken).ConfigureAwait(false);
                return true;

            case ConsoleCommandKind.EndSession:
                await station.RequestCloseSessionAsync(cancellationToken).ConfigureAwait(false);
                return true;

            case ConsoleCommandKind.StaffCall:
                await station.ReportStaffCallAsync(command.Argument, cancellationToken).ConfigureAwait(false);
                return true;

            case ConsoleCommandKind.CleanupOk:
                await station.ReportCleanupSucceededAsync(cancellationToken).ConfigureAwait(false);
                return true;

            case ConsoleCommandKind.CleanupFail:
                await station.ReportCleanupFailedAsync(command.Argument, cancellationToken).ConfigureAwait(false);
                return true;

            case ConsoleCommandKind.Gap:
                await station.ReportGapAsync(command.Minutes ?? 0, cancellationToken).ConfigureAwait(false);
                return true;

            case ConsoleCommandKind.Catalog:
                await station.RefreshCatalogAndReportInstalledAsync(cancellationToken).ConfigureAwait(false);
                WriteLine(output, station.FormatCatalog());
                return true;

            case ConsoleCommandKind.Quit:
                return false;

            default:
                return true;
        }
    }

    private static void Write(TextWriter output, string text)
    {
        lock (output)
        {
            output.Write(text);
        }
    }

    private static void WriteLine(TextWriter output, string text)
    {
        lock (output)
        {
            output.WriteLine(text);
        }
    }
}
