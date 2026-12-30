using System.Security.Principal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Commands;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Identity;

namespace Underdome.Agent.Cleanup;

/// <summary>
/// Esito della guardia (piano 077, par. 5.2): SID ammesso <b>oppure</b> codice d'errore del passo (<c>profile-delete-failed</c> per i
/// rifiuti di forma del 071, <c>client-account-rejected</c> per i gruppi dell'account).
/// </summary>
internal readonly record struct ClientSidDecision(SecurityIdentifier? Sid, string? ErrorCode)
{
    public static ClientSidDecision Allowed(SecurityIdentifier sid) => new(sid, null);

    public static ClientSidDecision Rejected(string errorCode) => new(null, errorCode);
}

/// <summary>
/// Guardia del SID dei passi distruttivi della pulizia (piano 071, par. 5.2, passi 2-4 e 6). Il SID e' quello del nome configurato
/// (<see cref="IClientAccountResolver"/>) ed e' ammesso solo se e' un account locale di questa macchina
/// (<c>S-1-5-21-&lt;dominio della macchina&gt;-RID</c>) con RID non 500 e almeno 1000; mai <c>S-1-5-18/19/20</c> o altri SID noti.
/// Un SID rifiutato e' un errore (<c>Error</c> nel log, codice <c>profile-delete-failed</c>). Piano 077, par. 5.2 (I-2, Q130 = A):
/// dopo i controlli di forma, i gruppi dell'account (<see cref="IClientGroupMembership"/>, con il token della sessione del cliente
/// se richiesto e se esiste): amministratore, gruppo vietato, fuori dal gruppo richiesto o non verificabile = <c>client-account-rejected</c>.
/// </summary>
// Req: SC-07, SC-01
internal sealed class ClientSidGuard
{
    /// <summary>RID minimo degli account creati dall'utente (sotto: account predefiniti di Windows).</summary>
    public const int MinUserRid = 1000;

    /// <summary>RID dell'amministratore predefinito.</summary>
    public const int BuiltinAdministratorRid = 500;

    private readonly IClientAccountResolver _accounts;
    private readonly IMachineAccountDomain _domain;
    private readonly IClientGroupMembership _groups;
    private readonly IWtsSessions _wts;
    private readonly AgentOptions _options;
    private readonly ILogger<ClientSidGuard> _logger;

    public ClientSidGuard(
        IClientAccountResolver accounts,
        IMachineAccountDomain domain,
        IClientGroupMembership groups,
        IWtsSessions wts,
        IOptions<AgentOptions> options,
        ILogger<ClientSidGuard> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _accounts = accounts;
        _domain = domain;
        _groups = groups;
        _wts = wts;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Motivo del rifiuto di <paramref name="sid"/>, o <see langword="null"/> se ammesso.</summary>
    public string? Check(SecurityIdentifier sid)
    {
        ArgumentNullException.ThrowIfNull(sid);
        if (sid.IsWellKnown(WellKnownSidType.LocalSystemSid)
            || sid.IsWellKnown(WellKnownSidType.LocalServiceSid)
            || sid.IsWellKnown(WellKnownSidType.NetworkServiceSid))
        {
            return "well-known";
        }

        var domain = sid.AccountDomainSid;
        if (domain is null || !sid.Value.StartsWith("S-1-5-21-", StringComparison.Ordinal))
        {
            return "not-an-account";
        }

        var machineDomain = _domain.TryGetMachineDomain(sid);
        if (machineDomain is null || machineDomain != domain)
        {
            return "not-local";
        }

        var lastDash = sid.Value.LastIndexOf('-');
        if (!long.TryParse(sid.Value.AsSpan(lastDash + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var rid))
        {
            return "not-an-account";
        }

        if (rid == BuiltinAdministratorRid)
        {
            return "builtin-administrator";
        }

        return rid < MinUserRid ? "builtin-account" : null;
    }

    /// <summary>
    /// SID del cliente se esiste ed e' ammesso; altrimenti il codice d'errore del passo, con <c>Error</c> nel log. Con
    /// <paramref name="useClientSession"/> (passi 2 e 6, piano 077) il controllo dei gruppi usa anche il token di ogni sessione
    /// del cliente presente (esito piu' grave).
    /// </summary>
    public ClientSidDecision ResolveAllowedClientSid(string step, bool useClientSession = false)
    {
        var sid = _accounts.TryResolveClientSid();
        if (sid is null)
        {
            AgentLog.CleanupClientSidRejected(_logger, step, "-", "not-found");
            return ClientSidDecision.Rejected(CommandErrorCodes.ProfileDeleteFailed);
        }

        if (Check(sid) is { } reason)
        {
            AgentLog.CleanupClientSidRejected(_logger, step, sid.Value, reason);
            return ClientSidDecision.Rejected(CommandErrorCodes.ProfileDeleteFailed);
        }

        var result = CheckGroups(sid, useClientSession);
        if (result != ClientGroupCheck.Allowed)
        {
            AgentLog.CleanupClientAccountRejected(_logger, step, sid.Value, ClientGroupChecks.Reason(result));
            return ClientSidDecision.Rejected(CommandErrorCodes.ClientAccountRejected);
        }

        return ClientSidDecision.Allowed(sid);
    }

    private ClientGroupCheck CheckGroups(SecurityIdentifier sid, bool useClientSession)
    {
        var sessions = useClientSession ? ClientSessions.Find(_wts, _options.ClientUserName) : [];
        if (sessions.Count == 0)
        {
            return _groups.Check(sid, null);
        }

        var result = ClientGroupCheck.Allowed;
        foreach (var session in sessions)
        {
            result = ClientGroupChecks.Worst(result, _groups.Check(sid, session.SessionId));
        }

        return result;
    }
}
