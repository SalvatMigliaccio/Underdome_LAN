using System.Security.AccessControl;
using System.Security.Principal;
using Underdome.Agent.Launching;

namespace Underdome.Agent.Shell;

/// <summary>
/// Descrittori ristretti del processo e del thread iniziale della shell (piano 069, par. 5.2; rilievo N-1), costruiti solo con
/// classi gestite (<see cref="RawSecurityDescriptor"/>) e passati a <c>CreateProcessAsUserW</c>. DACL protetta, nessun
/// proprietario o gruppo (li assegna il token del cliente):
/// <list type="table">
/// <item><term>SYSTEM</term><description>controllo completo di processo e thread (l'agente).</description></item>
/// <item><term>Cliente (SID della sessione)</term><description>solo <c>SYNCHRONIZE</c> e informazioni limitate.</description></item>
/// <item><term>OWNER RIGHTS</term><description>come il cliente: il proprietario non riceve <c>READ_CONTROL</c>/<c>WRITE_DAC</c>
///   impliciti e non puo' riscrivere la DACL.</description></item>
/// </list>
/// Cosi' il codice del cliente non puo' terminare la shell, leggerne o scriverne la memoria, sospenderne i thread o
/// iniettarvi codice. Piano 077 (I-1): la stessa protezione vale per i thread e gli oggetti creati dopo l'avvio, tramite la DACL
/// predefinita del token duplicato per la shell. Solo per la shell: le voci del catalogo (giochi, anticheat) nascono senza
/// descrittore e con il token invariato.
/// </summary>
// Req: SC-01, AG-06, AG-11
internal static class ShellProcessSecurity
{
    /// <summary>Tutti i diritti specifici e standard di un oggetto processo (0x001FFFFF), solo per SYSTEM.</summary>
    internal const int SystemProcessRights = 0x001F_FFFF;

    /// <summary>Tutti i diritti specifici e standard di un oggetto thread (0x001FFFFF), solo per SYSTEM.</summary>
    internal const int SystemThreadRights = 0x001F_FFFF;

    /// <summary><c>SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION</c>.</summary>
    internal const int ClientProcessRights = 0x0010_1000;

    /// <summary><c>SYNCHRONIZE | THREAD_QUERY_LIMITED_INFORMATION</c>.</summary>
    internal const int ClientThreadRights = 0x0010_0800;

    internal static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);

    /// <summary><c>S-1-3-4</c>.</summary>
    internal static readonly SecurityIdentifier OwnerRights = new("S-1-3-4");

    /// <summary>Piano 077: <c>GENERIC_ALL</c>, solo per SYSTEM nella DACL predefinita del token.</summary>
    internal const int SystemDefaultRights = 0x1000_0000;

    /// <summary>
    /// Piano 077: <c>SYNCHRONIZE</c>, l'unico diritto con lo stesso significato per ogni tipo di oggetto (processo, thread, mutex,
    /// evento...): nella DACL predefinita del token il cliente e OWNER RIGHTS non ricevono altro.
    /// </summary>
    internal const int ClientDefaultRights = 0x0010_0000;

    /// <summary>
    /// Descrittori in forma binaria auto-relativa per il cliente <paramref name="clientSid"/>. Piano 077, par. 5.1 (I-1): con
    /// <paramref name="restrictDefaultDacl"/> anche la DACL predefinita del token (<see cref="DefaultDacl"/>), che vale per i
    /// thread e gli oggetti creati dalla shell dopo l'avvio.
    /// </summary>
    public static ProcessSecurity Create(string clientSid, bool restrictDefaultDacl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientSid);
        var client = new SecurityIdentifier(clientSid);
        return new ProcessSecurity(
            ToBinary(ProcessDescriptor(client)),
            ToBinary(ThreadDescriptor(client)),
            restrictDefaultDacl ? ToBinary(DefaultDacl(client)) : null);
    }

    /// <summary>
    /// Piano 077, par. 5.1: DACL predefinita del token della shell. SYSTEM <c>GENERIC_ALL</c>; cliente e OWNER RIGHTS solo
    /// <c>SYNCHRONIZE</c> (nessun bit specifico: cambiano significato da un tipo di oggetto all'altro).
    /// </summary>
    internal static RawAcl DefaultDacl(SecurityIdentifier client)
    {
        ArgumentNullException.ThrowIfNull(client);
        var dacl = new RawAcl(GenericAcl.AclRevision, 3);
        dacl.InsertAce(0, Allow(SystemDefaultRights, LocalSystem));
        dacl.InsertAce(1, Allow(ClientDefaultRights, client));
        dacl.InsertAce(2, Allow(ClientDefaultRights, OwnerRights));
        return dacl;
    }

    internal static RawSecurityDescriptor ProcessDescriptor(SecurityIdentifier client) =>
        Descriptor(SystemProcessRights, ClientProcessRights, client);

    internal static RawSecurityDescriptor ThreadDescriptor(SecurityIdentifier client) =>
        Descriptor(SystemThreadRights, ClientThreadRights, client);

    private static RawSecurityDescriptor Descriptor(int systemRights, int clientRights, SecurityIdentifier client)
    {
        ArgumentNullException.ThrowIfNull(client);
        var dacl = new RawAcl(GenericAcl.AclRevision, 3);
        dacl.InsertAce(0, Allow(systemRights, LocalSystem));
        dacl.InsertAce(1, Allow(clientRights, client));
        dacl.InsertAce(2, Allow(clientRights, OwnerRights));
        return new RawSecurityDescriptor(
            ControlFlags.DiscretionaryAclPresent | ControlFlags.DiscretionaryAclProtected,
            owner: null,
            group: null,
            systemAcl: null,
            discretionaryAcl: dacl);
    }

    private static CommonAce Allow(int mask, SecurityIdentifier sid) =>
        new(AceFlags.None, AceQualifier.AccessAllowed, mask, sid, isCallback: false, opaque: null);

    private static byte[] ToBinary(RawSecurityDescriptor descriptor)
    {
        var binary = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(binary, 0);
        return binary;
    }

    private static byte[] ToBinary(RawAcl acl)
    {
        var binary = new byte[acl.BinaryLength];
        acl.GetBinaryForm(binary, 0);
        return binary;
    }
}

/// <summary>Testi italiani degli avvisi della shell al pannello (piano 069, par. 5.2 e 5.5).</summary>
// Req: AG-04, NF-10
internal static class ShellAlertTexts
{
    public const string Unrestricted =
        "Shell avviata senza protezione del processo (Agent:Shell:RestrictProcessAccess disattivato): da riattivare appena possibile.";

    public const string Adopted =
        "Dopo il riavvio dell'agente e' stata adottata la shell gia' in esecuzione: restera' attiva fino al termine della sessione del cliente.";

    /// <summary>Piano 077, par. 5.1: DACL predefinita del token della shell non ristretta (ripiego per WebView2).</summary>
    public const string DefaultDaclUnrestricted =
        "Shell avviata senza DACL predefinita ristretta (Agent:Shell:RestrictDefaultDacl disattivato): i thread creati dopo l'avvio non sono protetti, da riattivare appena possibile.";

    /// <summary>Piano 070, par. 5.2: profilo del cliente mancante, non sicuro o temporaneo.</summary>
    public const string ProfileUnavailable =
        "Il profilo dell'utente cliente non e' disponibile o e' temporaneo: shell e giochi non partono finche' non si ripristina.";
}
