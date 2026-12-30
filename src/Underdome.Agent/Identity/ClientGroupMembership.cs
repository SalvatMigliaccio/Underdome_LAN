using System.Security.Principal;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Interop;

namespace Underdome.Agent.Identity;

/// <summary>Esito del controllo dei gruppi dell'utente cliente (piano 077, par. 5.2).</summary>
// Req: SC-01, SC-07
internal enum ClientGroupCheck
{
    /// <summary>Nel gruppo richiesto, in nessun gruppo vietato, non amministratore.</summary>
    Allowed = 0,

    /// <summary>Membro di Administrators (<c>S-1-5-32-544</c>), anche solo <i>deny-only</i> nel token.</summary>
    Administrator = 1,

    /// <summary>Membro di un gruppo di <c>Agent:ClientGroups:Forbidden</c>.</summary>
    ForbiddenGroup = 2,

    /// <summary>Non membro di <c>Agent:ClientGroups:Required</c>.</summary>
    NotInRequiredGroup = 3,

    /// <summary>Gruppi non verificabili (API in errore, token non leggibile, nome di gruppo non traducibile).</summary>
    Unknown = 4,
}

/// <summary>Priorita' e codici di log degli esiti (piano 077, par. 5.2).</summary>
internal static class ClientGroupChecks
{
    /// <summary>Esito piu' grave: <c>Administrator</c> &gt; <c>ForbiddenGroup</c> &gt; <c>Unknown</c> &gt; <c>NotInRequiredGroup</c> &gt; <c>Allowed</c>.</summary>
    public static ClientGroupCheck Worst(ClientGroupCheck a, ClientGroupCheck b) => Rank(a) >= Rank(b) ? a : b;

    /// <summary>Motivo per il log (mai nomi di gruppi).</summary>
    public static string Reason(ClientGroupCheck check) => check switch
    {
        ClientGroupCheck.Allowed => "allowed",
        ClientGroupCheck.Administrator => "administrator",
        ClientGroupCheck.ForbiddenGroup => "forbidden-group",
        ClientGroupCheck.NotInRequiredGroup => "not-in-required-group",
        _ => "unverifiable",
    };

    private static int Rank(ClientGroupCheck check) => check switch
    {
        ClientGroupCheck.Administrator => 4,
        ClientGroupCheck.ForbiddenGroup => 3,
        ClientGroupCheck.Unknown => 2,
        ClientGroupCheck.NotInRequiredGroup => 1,
        _ => 0,
    };
}

/// <summary>
/// Gruppi dell'utente cliente (piano 077, par. 5.2, I-2): un cliente amministratore, manutentore o fuori da <c>UnderdomeClients</c>
/// non passa i passi distruttivi della pulizia ne' l'avvio dell'agente. Finta nei test (mai account o gruppi reali).
/// </summary>
// Req: SC-01, SC-07
internal interface IClientGroupMembership
{
    /// <summary>
    /// Esito per <paramref name="clientSid"/>: sempre dai gruppi locali dell'account; in piu', con <paramref name="sessionId"/>, dal
    /// token di quella sessione. Mai eccezioni.
    /// </summary>
    ClientGroupCheck Check(SecurityIdentifier clientSid, int? sessionId);
}

/// <summary>Gruppi locali di un utente per nome (<c>NetUserGetLocalGroups</c>); <see langword="null"/> = API in errore.</summary>
internal interface ILocalGroupReader
{
    IReadOnlyList<string>? GetLocalGroupNames(string userName);
}

/// <summary>Utente e gruppi (ogni attributo) del token di una sessione; <see langword="null"/> = token non leggibile.</summary>
internal interface ITokenGroupReader
{
    (SecurityIdentifier User, IReadOnlyList<SecurityIdentifier> Groups)? GetSessionTokenGroups(int sessionId);
}

/// <summary>Nome di un gruppo locale tradotto in SID; <see langword="null"/> se non esiste. Mai eccezioni.</summary>
internal interface IGroupNameTranslator
{
    SecurityIdentifier? Translate(string groupName);
}

/// <summary>
/// <c>Wts</c>: controllo del piano 077, par. 5.2. Gruppi locali dell'account (nome <c>Agent:ClientUserName</c>, sempre, anche senza
/// sessione) tradotti in SID; con una sessione anche i gruppi del suo token con <b>qualunque</b> attributo (copre il token filtrato
/// da UAC, in cui Administrators e' <i>deny-only</i>). Administrators per SID, sempre vietato. Il gruppo richiesto si verifica sui
/// gruppi locali correnti (il token e' fermo all'accesso). Un gruppo vietato che non esiste non ha membri; un gruppo richiesto che
/// non esiste = non membro.
/// </summary>
// Req: SC-01, SC-07, NF-09
internal sealed class ClientGroupMembership : IClientGroupMembership
{
    /// <summary><c>BUILTIN\Administrators</c>.</summary>
    public static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    private readonly AgentOptions _options;
    private readonly ILocalGroupReader _localGroups;
    private readonly ITokenGroupReader _tokens;
    private readonly IGroupNameTranslator _translator;

    public ClientGroupMembership(IOptions<AgentOptions> options, ILocalGroupReader localGroups, ITokenGroupReader tokens, IGroupNameTranslator translator)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(localGroups);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(translator);
        _options = options.Value;
        _localGroups = localGroups;
        _tokens = tokens;
        _translator = translator;
    }

    public ClientGroupCheck Check(SecurityIdentifier clientSid, int? sessionId)
    {
        ArgumentNullException.ThrowIfNull(clientSid);
        var unknown = false;

        // 1. Gruppi locali dell'account, sempre.
        var localSids = new HashSet<SecurityIdentifier>();
        var localNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var userName = _options.ClientUserName?.Trim() ?? string.Empty;
        var names = userName.Length == 0 ? null : SafeLocalGroups(userName);
        if (names is null)
        {
            unknown = true;
        }
        else
        {
            foreach (var name in names)
            {
                localNames.Add(name);
                if (SafeTranslate(name) is { } sid)
                {
                    localSids.Add(sid);
                }
                else
                {
                    unknown = true;
                }
            }
        }

        // 2. Token della sessione del cliente, se c'e'.
        var tokenSids = new HashSet<SecurityIdentifier>();
        if (sessionId is { } id)
        {
            var token = SafeTokenGroups(id);
            if (token is not { } read || read.User != clientSid)
            {
                unknown = true;
            }
            else
            {
                tokenSids.UnionWith(read.Groups);
            }
        }

        if (localSids.Contains(Administrators) || tokenSids.Contains(Administrators))
        {
            return ClientGroupCheck.Administrator;
        }

        foreach (var forbidden in _options.ClientGroups.Forbidden)
        {
            var name = forbidden?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            var sid = SafeTranslate(name);
            if (localNames.Contains(name) || (sid is not null && (localSids.Contains(sid) || tokenSids.Contains(sid))))
            {
                return ClientGroupCheck.ForbiddenGroup;
            }
        }

        if (unknown)
        {
            return ClientGroupCheck.Unknown;
        }

        var required = _options.ClientGroups.Required?.Trim();
        if (string.IsNullOrEmpty(required))
        {
            return ClientGroupCheck.NotInRequiredGroup;
        }

        var requiredSid = SafeTranslate(required);
        var inRequired = requiredSid is not null && localSids.Contains(requiredSid);
        return inRequired ? ClientGroupCheck.Allowed : ClientGroupCheck.NotInRequiredGroup;
    }

    private IReadOnlyList<string>? SafeLocalGroups(string userName)
    {
        try
        {
            return _localGroups.GetLocalGroupNames(userName);
        }
        catch (Exception ex) when (ex is SystemException)
        {
            return null;
        }
    }

    private (SecurityIdentifier User, IReadOnlyList<SecurityIdentifier> Groups)? SafeTokenGroups(int sessionId)
    {
        try
        {
            return _tokens.GetSessionTokenGroups(sessionId);
        }
        catch (Exception ex) when (ex is SystemException)
        {
            return null;
        }
    }

    private SecurityIdentifier? SafeTranslate(string name)
    {
        try
        {
            return _translator.Translate(name);
        }
        catch (Exception ex) when (ex is SystemException)
        {
            return null;
        }
    }
}

/// <summary><c>CurrentUser</c> (sviluppo, Q70): nessun controllo, sempre <see cref="ClientGroupCheck.Allowed"/>.</summary>
internal sealed class AllowAllClientGroupMembership : IClientGroupMembership
{
    public ClientGroupCheck Check(SecurityIdentifier clientSid, int? sessionId) => ClientGroupCheck.Allowed;
}

/// <summary>Gruppi locali con <c>NetUserGetLocalGroups</c> (solo <c>Wts</c>; unico chiamante di <see cref="NativeLocalGroups"/>).</summary>
internal sealed class NativeLocalGroupReader : ILocalGroupReader
{
    public IReadOnlyList<string>? GetLocalGroupNames(string userName) => NativeLocalGroups.GetLocalGroupNames(userName);
}

/// <summary>Gruppi del token della sessione con <c>WTSQueryUserToken</c> + <c>GetTokenInformation</c> (solo <c>Wts</c>).</summary>
internal sealed class NativeTokenGroupReader : ITokenGroupReader
{
    public (SecurityIdentifier User, IReadOnlyList<SecurityIdentifier> Groups)? GetSessionTokenGroups(int sessionId) =>
        NativeSessions.QuerySessionTokenGroups(sessionId);
}

/// <summary>
/// Nome del gruppo tradotto con <see cref="NTAccount.Translate(Type)"/> (API gestita): prima <c>COMPUTER\nome</c> (gruppi creati
/// dal lockdown), poi <c>BUILTIN\nome</c> (gruppi predefiniti come Users o Administrators, con il nome localizzato restituito da
/// Windows).
/// </summary>
internal sealed class NtAccountGroupNameTranslator : IGroupNameTranslator
{
    private const string BuiltinDomain = "BUILTIN";

    public SecurityIdentifier? Translate(string groupName)
    {
        if (string.IsNullOrWhiteSpace(groupName))
        {
            return null;
        }

        return TryTranslate(Environment.MachineName, groupName.Trim()) ?? TryTranslate(BuiltinDomain, groupName.Trim());
    }

    private static SecurityIdentifier? TryTranslate(string domain, string name)
    {
        try
        {
            return (SecurityIdentifier)new NTAccount(domain, name).Translate(typeof(SecurityIdentifier));
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException)
        {
            return null;
        }
    }
}
