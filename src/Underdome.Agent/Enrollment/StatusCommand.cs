using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Storage;

namespace Underdome.Agent.Enrollment;

/// <summary>Sottocomando <c>status</c> (piano 036, par. 5.1): numero della postazione, server, impronta della CA e
/// sequenze del journal. Mai il token.</summary>
// Req: SC-13, TR-04
internal sealed class StatusCommand
{
    private readonly AgentOptions _options;
    private readonly DataDirectories _directories;
    private readonly IAgentJournal _journal;
    private readonly IAgentConsole _console;

    public StatusCommand(IOptions<AgentOptions> options, DataDirectories directories, IAgentJournal journal, IAgentConsole console)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _directories = directories;
        _journal = journal;
        _console = console;
    }

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        _console.WriteLine("Modalita': " + _options.SessionMode);
        _console.WriteLine("Cartella dei dati: " + _directories.DataDirectory);
        if (!_options.IsEnrolled)
        {
            _console.WriteLine("Postazione non registrata (eseguire 'enroll').");
        }
        else
        {
            _console.WriteLine("Server: " + _options.Server.Url);
            _console.WriteLine("Impronta SHA-256 della CA: "
                + (string.IsNullOrWhiteSpace(_options.Server.CaSha256) ? "(certificato di sviluppo)" : AgentOptionsValidator.NormalizeSha256(_options.Server.CaSha256)));
        }

        if (!File.Exists(_directories.JournalPath))
        {
            _console.WriteLine("Journal: assente.");
            return AgentExitCodes.Success;
        }

        try
        {
            await _journal.InitializeAsync(cancellationToken).ConfigureAwait(false);
            var number = await _journal.GetMetaAsync(JournalMetaKeys.StationNumber, cancellationToken).ConfigureAwait(false);
            var sequences = await _journal.GetSequencesAsync(cancellationToken).ConfigureAwait(false);
            var state = await _journal.GetStateAsync(cancellationToken).ConfigureAwait(false);
            var hasToken = await _journal.GetProtectedTokenAsync(cancellationToken).ConfigureAwait(false) is { Length: > 0 };
            _console.WriteLine("Postazione: " + (number ?? "-"));
            _console.WriteLine("Stato locale: " + state.State);
            _console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Sequenze: prossima {sequences.NextSequence}, ultima confermata {sequences.LastAckedSequence}, eventi in coda {sequences.PendingEvents}."));
            _console.WriteLine("Token: " + (hasToken ? "presente (cifrato)" : "assente"));
            return AgentExitCodes.Success;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException || (ex is SqliteException sqlite && sqlite.SqliteErrorCode == 14))
        {
            _console.WriteError("Journal non leggibile: serve un prompt dei comandi elevato.");
            return AgentExitCodes.Usage;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SqliteException)
        {
            _console.WriteError("Journal non valido: " + _directories.JournalPath);
            return AgentExitCodes.InvalidConfiguration;
        }
    }
}
