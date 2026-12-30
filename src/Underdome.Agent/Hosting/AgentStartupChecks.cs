using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Cleanup;
using Underdome.Agent.Configuration;
using Underdome.Agent.Enrollment;
using Underdome.Agent.Identity;
using Underdome.Agent.Storage;
using Underdome.Agent.Tls;

namespace Underdome.Agent.Hosting;

/// <summary>
/// Primo servizio dell'host (piano 036): cartelle e ACL, impronta della CA, journal. Ogni errore scrive il proprio
/// evento Critical e ferma l'avvio con codice 3: mai un avvio parziale. Piano 077, par. 5.2: prima di tutto i gruppi dell'utente
/// cliente (<see cref="ClientAccountStartupCheck"/>).
/// </summary>
// Req: SC-01, SC-13, NF-09, TR-04
internal sealed class AgentStartupChecks : IHostedService
{
    private readonly AgentOptions _options;
    private readonly IHostEnvironment _environment;
    private readonly DataDirectories _directories;
    private readonly ServerTrust _trust;
    private readonly IAgentJournal _journal;
    private readonly ClientAccountStartupCheck _clientAccount;
    private readonly ILogger<AgentStartupChecks> _logger;

    public AgentStartupChecks(
        IOptions<AgentOptions> options,
        IHostEnvironment environment,
        DataDirectories directories,
        ServerTrust trust,
        IAgentJournal journal,
        ClientAccountStartupCheck clientAccount,
        ILogger<AgentStartupChecks> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _environment = environment;
        _directories = directories;
        _trust = trust;
        _journal = journal;
        _clientAccount = clientAccount;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var version = EnrollCommand.AgentVersion;
        AgentLog.AgentStarting(_logger, _options.SessionMode, _environment.EnvironmentName, version);
        _clientAccount.Run();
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

/// <summary>
/// Piano 077, par. 5.2 (I-2): gruppi dell'utente cliente all'avvio dell'agente, solo in <c>Wts</c> e solo se
/// <c>Agent:ClientUserName</c> risolve un SID. Amministratore o in un gruppo vietato = evento <c>Critical</c> e codice di uscita 3;
/// fuori dal gruppo richiesto o non verificabile = solo <c>Warning</c> (prima del lockdown 072 il gruppo non c'e' ancora: la pulizia
/// fallisce comunque con <c>client-account-rejected</c>, Q130 = A). Con sessioni del cliente gia' aperte usa anche i loro token.
/// </summary>
// Req: SC-01
internal sealed class ClientAccountStartupCheck
{
    private readonly AgentOptions _options;
    private readonly IClientAccountResolver _accounts;
    private readonly IClientGroupMembership _groups;
    private readonly IWtsSessions _wts;
    private readonly ILogger<ClientAccountStartupCheck> _logger;

    public ClientAccountStartupCheck(
        IOptions<AgentOptions> options,
        IClientAccountResolver accounts,
        IClientGroupMembership groups,
        IWtsSessions wts,
        ILogger<ClientAccountStartupCheck> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _accounts = accounts;
        _groups = groups;
        _wts = wts;
        _logger = logger;
    }

    /// <summary>Esegue il controllo; <see cref="AgentStartupException"/> (codice 3) se il cliente e' amministratore o vietato.</summary>
    public void Run()
    {
        if (_options.SessionMode != AgentSessionMode.Wts || _accounts.TryResolveClientSid() is not { } sid)
        {
            return;
        }

        var sessions = ClientSessions.Find(_wts, _options.ClientUserName);
        var result = sessions.Count == 0 ? _groups.Check(sid, null) : ClientGroupCheck.Allowed;
        foreach (var session in sessions)
        {
            result = ClientGroupChecks.Worst(result, _groups.Check(sid, session.SessionId));
        }

        var reason = ClientGroupChecks.Reason(result);
        var sidText = sid.Value;
        switch (result)
        {
            case ClientGroupCheck.Administrator or ClientGroupCheck.ForbiddenGroup:
                AgentLog.ClientAccountForbidden(_logger, sidText, reason);
                throw new AgentStartupException(AgentExitCodes.InvalidConfiguration, "Utente cliente non ammesso.");
            case ClientGroupCheck.NotInRequiredGroup or ClientGroupCheck.Unknown:
                AgentLog.ClientAccountNotVerified(_logger, sidText, reason);
                break;
        }
    }
}
