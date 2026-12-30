using System.Security.Principal;
using Microsoft.Win32;
using Underdome.Agent.Interop;

namespace Underdome.Agent.Cleanup;

/// <summary>Stato di una sessione WTS (<c>WTS_CONNECTSTATE_CLASS</c>).</summary>
internal enum WtsSessionState
{
    Active = 0,
    Connected = 1,
    ConnectQuery = 2,
    Shadow = 3,
    Disconnected = 4,
    Idle = 5,
    Listen = 6,
    Reset = 7,
    Down = 8,
    Init = 9,
}

/// <summary>Sessione WTS della macchina.</summary>
internal readonly record struct WtsSessionEntry(int SessionId, WtsSessionState State);

/// <summary>
/// Sessioni della macchina per la pulizia (piano 071, passi 3 e 6): elenco, utente di una sessione, logout. Finta nei test (mai
/// sessioni reali); quella nativa esiste solo con <c>SessionMode = Wts</c>.
/// </summary>
// Req: AG-05, AG-12
internal interface IWtsSessions
{
    IReadOnlyList<WtsSessionEntry> EnumerateSessions();

    (string User, string Domain)? QuerySessionUser(int sessionId);

    /// <summary>Logout della sessione con attesa della fine (<c>WTSLogoffSession(..., TRUE)</c>): codice Win32, 0 = riuscito.</summary>
    int Logoff(int sessionId);
}

/// <summary>Eliminazione del profilo di un utente (piano 071, passo 4). Finta nei test; quella nativa solo con <c>Wts</c>.</summary>
// Req: SC-07, AG-12
internal interface IProfileApi
{
    /// <summary><c>DeleteProfileW(sid, profilePath, NULL)</c>: codice Win32, 0 = riuscito.</summary>
    int DeleteProfile(string sid, string profilePath);
}

/// <summary>Valore stringa letto dall'hive dell'utente (chiave relativa all'hive, nome, valore non espanso).</summary>
internal sealed record UserHiveValue(string Key, string Name, string Value);

/// <summary>
/// Lettura delle chiavi di reindirizzamento dall'hive caricato dell'utente (<c>HKU\&lt;SID&gt;</c>, piano 071 passo 2). Finta nei
/// test (il registro reale non si tocca).
/// </summary>
// Req: SC-06
internal interface IUserHiveReader
{
    /// <summary>
    /// Valori stringa di <c>User Shell Folders</c>, <c>Shell Folders</c> e <c>Environment</c>, senza espansione; <see langword="null"/>
    /// se l'hive non e' caricato (nessuna sessione del cliente). Un hive non leggibile lancia un'eccezione (passo fallito).
    /// </summary>
    IReadOnlyList<UserHiveValue>? ReadRedirectionValues(string sid);
}

/// <summary>
/// Dominio degli account locali della macchina (<c>S-1-5-21-&lt;dominio&gt;</c>) per la guardia del SID (piano 071). Finto nei test.
/// </summary>
// Req: SC-07
internal interface IMachineAccountDomain
{
    /// <summary>
    /// Dominio della macchina se <paramref name="candidate"/> e' un account locale di questo computer, altrimenti
    /// <see langword="null"/>. Mai eccezioni.
    /// </summary>
    SecurityIdentifier? TryGetMachineDomain(SecurityIdentifier candidate);
}

/// <summary>Sessioni del cliente: utente <c>Agent:ClientUserName</c> sul computer locale, mai la sessione 0.</summary>
internal static class ClientSessions
{
    public static IReadOnlyList<WtsSessionEntry> Find(IWtsSessions wts, string clientUserName)
    {
        ArgumentNullException.ThrowIfNull(wts);
        var result = new List<WtsSessionEntry>();
        if (string.IsNullOrWhiteSpace(clientUserName))
        {
            return result;
        }

        foreach (var session in wts.EnumerateSessions())
        {
            if (session.SessionId == 0 || wts.QuerySessionUser(session.SessionId) is not { } user)
            {
                continue;
            }

            if (string.Equals(user.User, clientUserName.Trim(), StringComparison.OrdinalIgnoreCase)
                && string.Equals(user.Domain, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(session);
            }
        }

        return result;
    }
}

/// <summary>Sessioni con le API WTS (servizio SYSTEM, <c>Wts</c>).</summary>
internal sealed class WindowsWtsSessions : IWtsSessions
{
    public IReadOnlyList<WtsSessionEntry> EnumerateSessions() =>
        [.. NativeSessions.EnumerateSessions().Select(s => new WtsSessionEntry(s.SessionId, (WtsSessionState)s.State))];

    public (string User, string Domain)? QuerySessionUser(int sessionId) => NativeSessions.QuerySessionUser(sessionId);

    public int Logoff(int sessionId) => NativeSessions.LogoffSession(sessionId);
}

/// <summary>
/// <c>CurrentUser</c> (sviluppo, Q70): nessuna sessione e logout impossibile. Difesa in profondita': i passi del 071 in
/// <c>CurrentUser</c> si saltano comunque prima di arrivare qui.
/// </summary>
internal sealed class DisabledWtsSessions : IWtsSessions
{
    public IReadOnlyList<WtsSessionEntry> EnumerateSessions() => [];

    public (string User, string Domain)? QuerySessionUser(int sessionId) => null;

    public int Logoff(int sessionId) => throw new InvalidOperationException("Logout non disponibile con SessionMode = CurrentUser.");
}

/// <summary>Eliminazione del profilo con <c>DeleteProfileW</c> (servizio SYSTEM, <c>Wts</c>).</summary>
internal sealed class WindowsProfileApi : IProfileApi
{
    public int DeleteProfile(string sid, string profilePath) => NativeProfiles.DeleteProfile(sid, profilePath);
}

/// <summary><c>CurrentUser</c> (sviluppo): il profilo dello sviluppatore non si tocca mai.</summary>
internal sealed class DisabledProfileApi : IProfileApi
{
    public int DeleteProfile(string sid, string profilePath) =>
        throw new InvalidOperationException("Eliminazione del profilo non disponibile con SessionMode = CurrentUser.");
}

/// <summary>Lettura con <see cref="Registry"/> di <c>HKU\&lt;SID&gt;</c> (vista a 64 bit, sola lettura, nessun P/Invoke).</summary>
internal sealed class RegistryUserHiveReader : IUserHiveReader
{
    private static readonly string[] Keys =
    [
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders",
        "Environment",
    ];

    public IReadOnlyList<UserHiveValue>? ReadRedirectionValues(string sid)
    {
        if (string.IsNullOrWhiteSpace(sid) || sid.Contains('\\', StringComparison.Ordinal))
        {
            return null;
        }

        // Errori di lettura propagati: il percorso li tratta come passo fallito (step-failed, postazione Bloccata).
        using var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
        using var hive = users.OpenSubKey(sid, writable: false);
        if (hive is null)
        {
            return null;
        }

        var values = new List<UserHiveValue>();
        foreach (var keyName in Keys)
        {
            using var key = hive.OpenSubKey(keyName, writable: false);
            if (key is null)
            {
                continue;
            }

            foreach (var name in key.GetValueNames())
            {
                var kind = key.GetValueKind(name);
                if (kind is RegistryValueKind.String or RegistryValueKind.ExpandString
                    && key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value)
                {
                    values.Add(new UserHiveValue(keyName, name, value));
                }
            }
        }

        return values;
    }
}

/// <summary>
/// Dominio della macchina con API gestite: <paramref name="candidate"/> tradotto in <c>DOMINIO\nome</c>; e' locale solo se il
/// dominio e' il nome del computer (nessun P/Invoke).
/// </summary>
internal sealed class LocalMachineAccountDomain : IMachineAccountDomain
{
    public SecurityIdentifier? TryGetMachineDomain(SecurityIdentifier candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        try
        {
            var account = ((NTAccount)candidate.Translate(typeof(NTAccount))).Value;
            var separator = account.IndexOf('\\', StringComparison.Ordinal);
            return separator > 0 && string.Equals(account[..separator], Environment.MachineName, StringComparison.OrdinalIgnoreCase)
                ? candidate.AccountDomainSid
                : null;
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException)
        {
            return null;
        }
    }
}
