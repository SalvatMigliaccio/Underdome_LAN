using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Enrollment;
using Underdome.Agent.Storage;
using Underdome.Agent.Tls;

namespace Underdome.Agent.Hosting;

/// <summary>
/// Primo servizio dell'host (piano 036): cartelle e ACL, impronta della CA, journal. Ogni errore scrive il proprio
/// evento Critical e ferma l'avvio con codice 3: mai un avvio parziale.
/// </summary>
// Req: SC-01, SC-13, NF-09, TR-04
internal sealed class AgentStartupChecks : IHostedService
{
    private readonly AgentOptions _options;
    private readonly IHostEnvironment _environment;
    private readonly DataDirectories _directories;
    private readonly ServerTrust _trust;
    private readonly IAgentJournal _journal;
    private readonly ILogger<AgentStartupChecks> _logger;

    public AgentStartupChecks(
        IOptions<AgentOptions> options,
        IHostEnvironment environment,
        DataDirectories directories,
        ServerTrust trust,
        IAgentJournal journal,
        ILogger<AgentStartupChecks> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _environment = environment;
        _directories = directories;
        _trust = trust;
        _journal = journal;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var version = EnrollCommand.AgentVersion;
        AgentLog.AgentStarting(_logger, _options.SessionMode, _environment.EnvironmentName, version);
        _directories.Prepare();

        if (_trust.ServerUri is { } server)
        {
            var caFile = _options.Server.ExpandedCaCertificateFile;
            try
            {
                _trust.Initialize();
            }
            catch (CaFingerprintMismatchException)
            {
                AgentLog.CaFingerprintMismatch(_logger, caFile);
                throw new AgentStartupException(AgentExitCodes.InvalidConfiguration, "Impronta della CA diversa.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                AgentLog.CaCertificateUnreadable(_logger, caFile);
                throw new AgentStartupException(AgentExitCodes.InvalidConfiguration, "CA non leggibile.");
            }

            if (_trust.UsesDevelopmentCertificate)
            {
                AgentLog.DevelopmentCertificateTrusted(_logger, server.IdnHost);
            }
        }
        else
        {
            AgentLog.AgentNotEnrolled(_logger);
        }

        try
        {
            await _journal.InitializeAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SqliteException or InvalidDataException or IOException or UnauthorizedAccessException or FormatException)
        {
            AgentLog.JournalUnavailable(_logger, _directories.JournalPath, ex);
            throw new AgentStartupException(AgentExitCodes.InvalidConfiguration, "Journal non valido.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
