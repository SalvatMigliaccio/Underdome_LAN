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
        if (process.IsInvalid)
        {
            return null;
        }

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
    public static unsafe string? TryGetImagePath(int processId)
    {
        using var process = Kernel32.OpenProcess(processId, ProcessAccessRight.QueryLimitedInformation);
        if (process.IsInvalid)
        {
            return null;
        }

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
    /// e' leggibile.
    /// </summary>
    public static unsafe int StartProcessAsSessionUser(
        int sessionId,
        string executablePath,
        string commandLine,
        string workingDirectory,
        Func<IReadOnlyList<KeyValuePair<string, string>>, IReadOnlyList<KeyValuePair<string, string>>> environmentFilter)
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
                    {
                        created = AdvApi32.CreateProcessAsUser(
                            primary,
                            application,
                            line,
                            IntPtr.Zero,
                            IntPtr.Zero,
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

                    using var processHandle = new SafeKernelHandle(info.Process);
                    using var threadHandle = new SafeKernelHandle(info.Thread);
                    return info.ProcessId;
                }
                finally
                {
                    Marshal.FreeHGlobal(desktop);
                }
            }
        }
    }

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
