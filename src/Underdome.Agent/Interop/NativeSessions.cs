using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Underdome.Agent.Launching;

namespace Underdome.Agent.Interop;

/// <summary>
/// Operazioni native di alto livello del piano 040, tutte qui per tenere gli import nel namespace <c>Interop</c>:
/// sessione della console, utente e SID della sessione, percorso dell'immagine di un processo, avvio di un processo con il
/// token dell'utente della sessione. Nessun hook, nessuna iniezione, nessun accesso alla memoria di altri processi (AG-11).
/// </summary>
// Req: AG-11, AG-12, SC-01
internal static class NativeSessions
{
    private const string UserDesktop = "winsta0\\default";

    /// <summary>Sessione collegata alla console, o <see langword="null"/>.</summary>
    public static int? GetActiveConsoleSessionId()
    {
        var id = Kernel32.WTSGetActiveConsoleSessionId();
        return id == Kernel32.NoConsoleSession ? null : (int)id;
    }

    /// <summary>Utente e dominio della sessione; <see langword="null"/> se nessun utente e' collegato.</summary>
    public static (string User, string Domain)? QuerySessionUser(int sessionId)
    {
        var user = QueryString(sessionId, WtsApi32.WtsUserName);
        if (string.IsNullOrEmpty(user))
        {
            return null;
        }

        return (user, QueryString(sessionId, WtsApi32.WtsDomainName) ?? string.Empty);
    }

    /// <summary>SID dell'utente della sessione letto dal suo token (<c>GetTokenInformation(TokenUser)</c>). Serve SYSTEM.</summary>
    public static string? QuerySessionUserSid(int sessionId)
    {
        if (!WtsApi32.WTSQueryUserToken((uint)sessionId, out var token))
        {
            token.Dispose();
            return null;
        }

        using (token)
        {
            return ReadTokenUserSid(token);
        }
    }

    /// <summary>Processo client della pipe (<c>GetNamedPipeClientProcessId</c>), o <see langword="null"/> (piano 041).</summary>
    public static int? TryGetPipeClientProcessId(SafePipeHandle pipe) =>
        Kernel32.GetNamedPipeClientProcessId(pipe, out var processId) && processId != 0 ? (int)processId : null;

    /// <summary>Sessione di un processo (<c>ProcessIdToSessionId</c>), o <see langword="null"/> (piano 041).</summary>
    public static int? TryGetProcessSessionId(int processId) =>
        Kernel32.ProcessIdToSessionId((uint)processId, out var sessionId) ? (int)sessionId : null;

    /// <summary>
    /// SID dell'utente del token di un processo (piano 041, par. 5.2): <c>OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)</c>
    /// → <c>OpenProcessToken(TOKEN_QUERY)</c> → <c>GetTokenInformation(TokenUser)</c>. Nessun accesso alla memoria; accesso
    /// negato → <see langword="null"/>.
    /// </summary>
    public static string? TryGetProcessUserSid(int processId)
    {
        using var process = Kernel32.OpenProcess(processId, ProcessAccessRight.QueryLimitedInformation);
        return process.IsInvalid ? null : TryGetProcessUserSid(process);
    }

    /// <summary>SID dell'utente del token di un processo gia' aperto con <c>PROCESS_QUERY_LIMITED_INFORMATION</c> (piano 069, par. 5.3).</summary>
    public static string? TryGetProcessUserSid(SafeProcessHandle process)
    {
        ArgumentNullException.ThrowIfNull(process);
        if (!AdvApi32.OpenProcessToken(process, AdvApi32.TokenQuery, out var token))
        {
            token.Dispose();
            return null;
        }

        using (token)
        {
            return ReadTokenUserSid(token);
        }
    }

    /// <summary>
    /// Apertura per l'adozione della shell (piano 069, par. 5.3): un solo handle con <c>PROCESS_QUERY_LIMITED_INFORMATION</c> e
    /// <c>SYNCHRONIZE</c>, su cui si leggono percorso, utente e si attende l'uscita. Handle non valido se non apribile.
    /// </summary>
    public static SafeProcessHandle OpenForInspection(int processId) =>
        Kernel32.OpenProcess(processId, ProcessAccessRight.QueryLimitedInformation | ProcessAccessRight.Synchronize);

    private static string? ReadTokenUserSid(SafeKernelHandle token)
    {
        AdvApi32.GetTokenInformation(token, AdvApi32.TokenUserClass, IntPtr.Zero, 0, out var length);
        if (length == 0)
        {
            return null;
        }

        var buffer = Marshal.AllocHGlobal((int)length);
        try
        {
            if (!AdvApi32.GetTokenInformation(token, AdvApi32.TokenUserClass, buffer, length, out _))
            {
                return null;
            }

            // TOKEN_USER { SID_AND_ATTRIBUTES { PSID Sid; DWORD Attributes; } }
            var sid = Marshal.ReadIntPtr(buffer);
            return new SecurityIdentifier(sid).Value;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Percorso completo dell'immagine con solo <c>PROCESS_QUERY_LIMITED_INFORMATION</c>; accesso negato → <see langword="null"/>.</summary>
    public static string? TryGetImagePath(int processId)
    {
        using var process = Kernel32.OpenProcess(processId, ProcessAccessRight.QueryLimitedInformation);
        return process.IsInvalid ? null : TryGetImagePath(process);
    }

    /// <summary>Percorso completo dell'immagine di un processo gia' aperto (piano 069, par. 5.3), o <see langword="null"/>.</summary>
    public static unsafe string? TryGetImagePath(SafeProcessHandle process)
    {
        ArgumentNullException.ThrowIfNull(process);
        var buffer = new char[1024];
        var size = (uint)buffer.Length;
        fixed (char* pointer = buffer)
        {
            return Kernel32.QueryFullProcessImageName(process, 0, pointer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
    }

    /// <summary>
    /// Avvia <paramref name="executablePath"/> nella sessione <paramref name="sessionId"/> con il token <b>dell'utente</b> della
    /// sessione (mai quello dell'agente, SC-01): <c>WTSQueryUserToken</c> → <c>DuplicateTokenEx</c> (primario) →
    /// <c>CreateEnvironmentBlock</c> → <c>CreateProcessAsUserW</c> su <c>winsta0\default</c>. Nessuna shell intermedia;
    /// nessuna modifica al processo dopo la creazione. L'ambiente dell'utente passa sempre da
    /// <paramref name="environmentFilter"/> (piano 051, par. 5.1) prima di arrivare al processo. Lancia
    /// <see cref="Win32Exception"/> con il codice dell'errore, <see cref="InvalidDataException"/> se il blocco d'ambiente non
    /// e' leggibile. Piano 069, par. 5.2-5.3: con <paramref name="security"/> il processo e il thread iniziale nascono con quei
    /// descrittori (<c>SECURITY_ATTRIBUTES</c>, handle non ereditabili); con <paramref name="keepHandle"/> l'handle del processo
    /// restituito da <c>CreateProcessAsUserW</c> passa al chiamante invece di essere chiuso (quello del thread si chiude sempre).
    /// Piano 077, par. 5.1: con <see cref="ProcessSecurity.DefaultDacl"/> il token duplicato riceve prima la DACL predefinita.
    /// </summary>
    public static unsafe SessionProcessStart StartProcessAsSessionUser(
        int sessionId,
        string executablePath,
        string commandLine,
        string workingDirectory,
        Func<IReadOnlyList<KeyValuePair<string, string>>, IReadOnlyList<KeyValuePair<string, string>>> environmentFilter,
        ProcessSecurity? security,
        bool keepHandle)
    {
        ArgumentNullException.ThrowIfNull(environmentFilter);
        if (!WtsApi32.WTSQueryUserToken((uint)sessionId, out var userToken))
        {
            var error = Marshal.GetLastPInvokeError();
            userToken.Dispose();
            throw new Win32Exception(error);
        }

        using (userToken)
        {
            const uint access = AdvApi32.TokenAssignPrimary | AdvApi32.TokenDuplicate | AdvApi32.TokenQuery
                | AdvApi32.TokenAdjustDefault | AdvApi32.TokenAdjustSessionId;
            if (!AdvApi32.DuplicateTokenEx(userToken, access, IntPtr.Zero, AdvApi32.SecurityImpersonation, AdvApi32.TokenPrimary, out var primary))
            {
                var error = Marshal.GetLastPInvokeError();
                primary.Dispose();
                throw new Win32Exception(error);
            }

            using (primary)
            {
                if (security?.DefaultDacl is { } defaultDacl)
                {
                    SetDefaultDacl(primary, defaultDacl);
                }

                if (!UserEnv.CreateEnvironmentBlock(out var environment, primary, inherit: false))
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }

                IReadOnlyList<KeyValuePair<string, string>> userVariables;
                try
                {
                    userVariables = EnvironmentBlock.Read(environment);
                }
                finally
                {
                    UserEnv.DestroyEnvironmentBlock(environment);
                }

                // Piano 051: blocco ricostruito dalle sole variabili ammesse dal filtro (CREATE_UNICODE_ENVIRONMENT invariato).
                var filteredBlock = ChildEnvironment.ToNativeBlock(environmentFilter(userVariables));
                var desktop = Marshal.StringToHGlobalUni(UserDesktop);
                try
                {
                    var startup = new AdvApi32.StartupInfo { Cb = sizeof(AdvApi32.StartupInfo), Desktop = desktop };

                    // CreateProcessAsUserW puo' modificare la riga di comando: buffer scrivibile terminato da zero.
                    var mutableCommandLine = (commandLine + '\0').ToCharArray();
                    AdvApi32.ProcessInformation info;
                    bool created;
                    fixed (char* application = executablePath)
                    fixed (char* line = mutableCommandLine)
                    fixed (char* directory = workingDirectory)
                    fixed (char* environmentBlock = filteredBlock)
                    fixed (byte* processDescriptor = security?.ProcessDescriptor)
                    fixed (byte* threadDescriptor = security?.ThreadDescriptor)
                    {
                        // Piano 069: descrittori fissati in memoria per la sola durata della chiamata.
                        var processAttributes = new AdvApi32.SecurityAttributes
                        {
                            Length = sizeof(AdvApi32.SecurityAttributes),
                            SecurityDescriptor = (IntPtr)processDescriptor,
                            InheritHandle = 0,
                        };
                        var threadAttributes = new AdvApi32.SecurityAttributes
                        {
                            Length = sizeof(AdvApi32.SecurityAttributes),
                            SecurityDescriptor = (IntPtr)threadDescriptor,
                            InheritHandle = 0,
                        };
                        created = AdvApi32.CreateProcessAsUser(
                            primary,
                            application,
                            line,
                            security is null ? IntPtr.Zero : (IntPtr)(&processAttributes),
                            security is null ? IntPtr.Zero : (IntPtr)(&threadAttributes),
                            inheritHandles: false,
                            AdvApi32.CreateUnicodeEnvironment,
                            (IntPtr)environmentBlock,
                            directory,
                            ref startup,
                            out info);
                    }

                    if (!created)
                    {
                        throw new Win32Exception(Marshal.GetLastPInvokeError());
                    }

                    using var threadHandle = new SafeKernelHandle(info.Thread);
                    if (keepHandle)
                    {
                        // Piano 069, par. 5.3: la sorveglianza si costruisce su questo handle, senza riaprire il processo per PID.
                        return new SessionProcessStart(info.ProcessId, new SafeProcessHandle(info.Process, ownsHandle: true));
                    }

                    using var processHandle = new SafeKernelHandle(info.Process);
                    return new SessionProcessStart(info.ProcessId, null);
                }
                finally
                {
                    Marshal.FreeHGlobal(desktop);
                }
            }
        }
    }

    /// <summary>
    /// Piano 077, par. 5.1 (I-1): DACL predefinita del token <b>duplicato</b> per la shell (<c>TOKEN_ADJUST_DEFAULT</c> gia' chiesto
    /// da <c>DuplicateTokenEx</c>), con l'ACL fissata in memoria per la sola durata della chiamata. Errore = <see cref="Win32Exception"/>:
    /// mai una shell avviata senza la DACL chiesta. Il token della sessione e quelli delle voci del catalogo non cambiano.
    /// </summary>
    private static unsafe void SetDefaultDacl(SafeKernelHandle primary, byte[] defaultDacl)
    {
        fixed (byte* acl = defaultDacl)
        {
            var information = new AdvApi32.TokenDefaultDacl { DefaultDacl = (IntPtr)acl };
            if (!AdvApi32.SetTokenInformation(primary, AdvApi32.TokenDefaultDaclClass, (IntPtr)(&information), (uint)sizeof(AdvApi32.TokenDefaultDacl)))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
    }

    /// <summary>
    /// Piano 077, par. 5.2 (I-2): utente e gruppi del token della sessione (<c>WTSQueryUserToken</c> + <c>GetTokenInformation</c>
    /// <c>TokenUser</c> e <c>TokenGroups</c>), con <b>ogni</b> attributo (anche <i>deny-only</i> del token filtrato da UAC). Solo
    /// lettura; <see langword="null"/> se il token o i gruppi non si leggono.
    /// </summary>
    public static (SecurityIdentifier User, IReadOnlyList<SecurityIdentifier> Groups)? QuerySessionTokenGroups(int sessionId)
    {
        if (!WtsApi32.WTSQueryUserToken((uint)sessionId, out var token))
        {
            token.Dispose();
            return null;
        }

        using (token)
        {
            var user = ReadTokenUserSid(token);
            if (user is null)
            {
                return null;
            }

            AdvApi32.GetTokenInformation(token, AdvApi32.TokenGroupsClass, IntPtr.Zero, 0, out var length);
            if (length == 0)
            {
                return null;
            }

            var buffer = Marshal.AllocHGlobal((int)length);
            try
            {
                if (!AdvApi32.GetTokenInformation(token, AdvApi32.TokenGroupsClass, buffer, length, out _))
                {
                    return null;
                }

                // TOKEN_GROUPS { DWORD GroupCount; SID_AND_ATTRIBUTES Groups[]; }: l'elenco e' allineato al puntatore.
                var count = Marshal.ReadInt32(buffer);
                var entrySize = Marshal.SizeOf<SidAndAttributes>();
                var first = buffer + IntPtr.Size;
                var groups = new List<SecurityIdentifier>(count);
                for (var i = 0; i < count; i++)
                {
                    var entry = Marshal.PtrToStructure<SidAndAttributes>(first + (i * entrySize));
                    groups.Add(new SecurityIdentifier(entry.Sid));
                }

                return (new SecurityIdentifier(user), groups);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SidAndAttributes
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    /// <summary>Piano 071: sessioni della macchina (id e stato <c>WTS_CONNECTSTATE_CLASS</c>); errore = elenco vuoto.</summary>
    public static IReadOnlyList<(int SessionId, int State)> EnumerateSessions()
    {
        if (!WtsApi32.WTSEnumerateSessions(WtsApi32.CurrentServer, 0, 1, out var buffer, out var count))
        {
            return [];
        }

        try
        {
            var result = new List<(int, int)>((int)count);
            var size = Marshal.SizeOf<WtsApi32.SessionInfo>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WtsApi32.SessionInfo>(buffer + (i * size));
                result.Add(((int)info.SessionId, info.State));
            }

            return result;
        }
        finally
        {
            WtsApi32.WTSFreeMemory(buffer);
        }
    }

    /// <summary>Piano 071: logout della sessione con attesa della fine; codice Win32 (0 = riuscito).</summary>
    public static int LogoffSession(int sessionId) =>
        WtsApi32.WTSLogoffSession(WtsApi32.CurrentServer, (uint)sessionId, wait: true) ? 0 : Marshal.GetLastPInvokeError();

    private static string? QueryString(int sessionId, int infoClass)
    {
        if (!WtsApi32.WTSQuerySessionInformation(WtsApi32.CurrentServer, (uint)sessionId, infoClass, out var buffer, out _))
        {
            return null;
        }

        try
        {
            return buffer == IntPtr.Zero ? null : Marshal.PtrToStringUni(buffer);
        }
        finally
        {
            WtsApi32.WTSFreeMemory(buffer);
        }
    }
}
