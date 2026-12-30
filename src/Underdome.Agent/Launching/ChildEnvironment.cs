using System.Text;

namespace Underdome.Agent.Launching;

/// <summary>
/// Filtro dell'ambiente dei processi avviati come utente cliente (piano 051, par. 5.1; piano 054, par. 5.1, rilievo I-A;
/// piano 070, par. 5.2, Q115 = A). Codice puro:
/// <list type="number">
/// <item>le variabili di <see cref="ProfileDerivedVariables"/> hanno <b>sempre</b> il valore ricavato dal profilo registrato e
///   dalla sessione (<see cref="DeriveProfileVariables"/>), qualunque cosa contengano il blocco dell'utente o la macchina (N-2);</item>
/// <item>dal blocco dell'utente passano solo le altre variabili dell'elenco ammesso (<c>Agent:ChildEnvironment:UserVariables</c>)
///   con valore "sicuro" (<see cref="IsSafeUserValue"/>); le voci il cui nome inizia con <c>=</c> si scartano sempre (N-6);</item>
/// <item>dalla macchina (ambiente del servizio SYSTEM, che il cliente non scrive, Q91) passano tutte le variabili tranne quelle
///   dell'elenco ammesso, quelle ricavate, quelle con i prefissi di <see cref="RemovedPrefixes"/> e quelle che iniziano con
///   <c>=</c>.</item>
/// </list>
/// Prefissi, nomi vietati e variabili ricavate sono costanti di sicurezza, non configurazione: nessuna opzione per cambiarli (Q92).
/// </summary>
// Req: SC-01, SC-03, SC-04, SC-05, SC-06, SC-07, SC-12, AG-12
internal static class ChildEnvironment
{
    /// <summary>Lunghezza massima di un nome nell'elenco ammesso.</summary>
    public const int MaxUserVariableNameLength = 255;

    /// <summary>Lunghezza massima di un valore del blocco dell'utente che passa al processo (piano 070, par. 5.2).</summary>
    public const int MaxUserValueLength = 2048;

    /// <summary>
    /// Variabili di identita' e cartelle dell'utente (piano 070, par. 5.2): valore sempre ricavato dal profilo registrato in
    /// <c>HKLM</c> e dalla sessione, mai dal blocco dell'utente.
    /// </summary>
    public static IReadOnlySet<string> ProfileDerivedVariables { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "USERPROFILE",
        "APPDATA",
        "LOCALAPPDATA",
        "TEMP",
        "TMP",
        "HOMEDRIVE",
        "HOMEPATH",
        "PUBLIC",
        "USERNAME",
        "USERDOMAIN",
        "LOGONSERVER",
    };

    /// <summary>Prefissi tolti sempre, senza distinzione di maiuscole (anche se impostati sulla macchina).</summary>
    public static IReadOnlyList<string> RemovedPrefixes { get; } =
    [
        "DOTNET_",
        "CORECLR_",
        "COR_",
        "COMPlus_",
        "COREHOST_",
        "ASPNETCORE_",
        "WEBVIEW2_",
    ];

    /// <summary>
    /// Nomi mai ammessi nell'elenco delle variabili dell'utente (piano 054, par. 5.1): cartelle e percorsi di sistema, che
    /// devono avere sempre il valore della macchina, e variabili con cui un runtime carica codice indicato dal chiamante
    /// (Node/Electron, Qt, Java, livello di compatibilita', simboli, Python, Perl, Ruby). Un errore di configurazione non deve
    /// poter riaprire il rilievo I-A.
    /// </summary>
    public static IReadOnlySet<string> ForbiddenUserVariables { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Path",
        "PATHEXT",
        "ComSpec",
        "SystemRoot",
        "windir",
        "SystemDrive",
        "ProgramFiles",
        "ProgramFiles(x86)",
        "ProgramW6432",
        "CommonProgramFiles",
        "CommonProgramFiles(x86)",
        "CommonProgramW6432",
        "ProgramData",
        "ALLUSERSPROFILE",
        "NODE_OPTIONS",
        "ELECTRON_RUN_AS_NODE",
        "QT_PLUGIN_PATH",
        "QT_QPA_PLATFORM_PLUGIN_PATH",
        "QT_QPA_PLATFORM",
        "JAVA_TOOL_OPTIONS",
        "_JAVA_OPTIONS",
        "JDK_JAVA_OPTIONS",
        "__COMPAT_LAYER",
        "_NT_SYMBOL_PATH",
        "_NT_ALT_SYMBOL_PATH",
        "PYTHONPATH",
        "PYTHONSTARTUP",
        "PYTHONHOME",
        "PERL5OPT",
        "PERL5LIB",
        "RUBYOPT",
        "LD_PRELOAD",
    };

    /// <summary>
    /// Valori delle <see cref="ProfileDerivedVariables"/> (tabella del piano 070, par. 5.2) dalla cartella del profilo
    /// <paramref name="profileDirectory"/> (assoluta, locale, gia' verificata), dalla cartella pubblica (assente se
    /// <see langword="null"/>), dal nome dell'utente della sessione e dal nome del computer.
    /// </summary>
    public static IReadOnlyDictionary<string, string> DeriveProfileVariables(
        string profileDirectory,
        string? publicDirectory,
        string userName,
        string machineName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrWhiteSpace(machineName);

        var profile = profileDirectory.Length > 3 ? profileDirectory.TrimEnd('\\') : profileDirectory;
        var root = Path.GetPathRoot(profile);
        if (string.IsNullOrEmpty(root) || root.Length != 3 || root[1] != ':' || profile.Length <= root.Length)
        {
            throw new ArgumentException("Cartella del profilo non valida.", nameof(profileDirectory));
        }

        var homeDrive = root.TrimEnd('\\');
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["USERPROFILE"] = profile,
            ["APPDATA"] = profile + @"\AppData\Roaming",
            ["LOCALAPPDATA"] = profile + @"\AppData\Local",
            ["TEMP"] = profile + @"\AppData\Local\Temp",
            ["TMP"] = profile + @"\AppData\Local\Temp",
            ["HOMEDRIVE"] = homeDrive,
            ["HOMEPATH"] = profile[homeDrive.Length..],
            ["USERNAME"] = userName,
            ["USERDOMAIN"] = machineName,
            ["LOGONSERVER"] = @"\\" + machineName,
        };
        if (!string.IsNullOrWhiteSpace(publicDirectory))
        {
            values["PUBLIC"] = publicDirectory.Length > 3 ? publicDirectory.TrimEnd('\\') : publicDirectory;
        }

        return values;
    }

    /// <summary>
    /// Valore del blocco dell'utente che puo' passare (piano 070, par. 5.2 b): al piu' <see cref="MaxUserValueLength"/> caratteri,
    /// nessun carattere di controllo, nessuna occorrenza di <c>\\</c> (UNC, <c>\\?\</c>, <c>\\.\</c>).
    /// </summary>
    public static bool IsSafeUserValue(string? value) =>
        value is null
        || (value.Length <= MaxUserValueLength
            && !value.Any(char.IsControl)
            && !value.Contains(@"\\", StringComparison.Ordinal));

    /// <summary>
    /// Ambiente filtrato (regole nel sommario della classe). Uscita ordinata per nome, senza duplicati (l'ultima vince).
    /// </summary>
    /// <param name="derived">Valori delle variabili ricavate (<see cref="DeriveProfileVariables"/>); solo i nomi di
    /// <see cref="ProfileDerivedVariables"/> vengono usati.</param>
    /// <param name="discardedUserVariables">Voci del blocco dell'utente scartate (solo il numero va nel log).</param>
    /// <param name="unsafeUserValues">Di queste, quelle ammesse ma con valore non sicuro (solo il numero va nel log).</param>
    public static IReadOnlyList<KeyValuePair<string, string>> Sanitize(
        IReadOnlyList<KeyValuePair<string, string>> userBlock,
        IReadOnlyDictionary<string, string?> machineValues,
        IReadOnlySet<string> userVariables,
        IReadOnlyDictionary<string, string> derived,
        out int discardedUserVariables,
        out int unsafeUserValues)
    {
        ArgumentNullException.ThrowIfNull(userBlock);
        ArgumentNullException.ThrowIfNull(machineValues);
        ArgumentNullException.ThrowIfNull(userVariables);
        ArgumentNullException.ThrowIfNull(derived);

        var allowed = new HashSet<string>(userVariables, StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, KeyValuePair<string, string>>(StringComparer.OrdinalIgnoreCase);

        // (d) Dalla macchina: tutto tranne variabili dell'utente, ricavate, prefissi vietati e voci "=".
        foreach (var variable in machineValues)
        {
            var name = variable.Key;
            if (string.IsNullOrEmpty(name)
                || name[0] == '='
                || allowed.Contains(name)
                || ProfileDerivedVariables.Contains(name)
                || IsRemoved(name)
                || string.IsNullOrEmpty(variable.Value))
            {
                continue;
            }

            result[name] = new KeyValuePair<string, string>(name, variable.Value);
        }

        // (b, c) Dal blocco dell'utente: solo le variabili ammesse non ricavate, con valore sicuro; mai le voci "=" (N-6).
        var discarded = 0;
        var unsafeValues = 0;
        foreach (var variable in userBlock)
        {
            var name = variable.Key;
            var admitted = !string.IsNullOrEmpty(name)
                && name[0] != '='
                && allowed.Contains(name)
                && !ProfileDerivedVariables.Contains(name)
                && !IsRemoved(name)
                && !ForbiddenUserVariables.Contains(name);
            if (!admitted)
            {
                discarded++;
                continue;
            }

            if (!IsSafeUserValue(variable.Value))
            {
                discarded++;
                unsafeValues++;
                continue;
            }

            result[name] = new KeyValuePair<string, string>(name, variable.Value ?? string.Empty);
        }

        // (a) Variabili ricavate: sempre il valore del profilo e della sessione (N-2).
        foreach (var variable in derived)
        {
            if (ProfileDerivedVariables.Contains(variable.Key) && !string.IsNullOrEmpty(variable.Value))
            {
                result[variable.Key] = new KeyValuePair<string, string>(variable.Key, variable.Value);
            }
        }

        discardedUserVariables = discarded;
        unsafeUserValues = unsafeValues;
        return [.. result.Values.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Blocco nativo <c>nome=valore\0...\0\0</c> in UTF-16 per <c>CreateProcessAsUserW</c>.</summary>
    public static char[] ToNativeBlock(IReadOnlyList<KeyValuePair<string, string>> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        var builder = new StringBuilder();
        foreach (var variable in variables)
        {
            if (variable.Key.Contains('\0', StringComparison.Ordinal) || (variable.Value?.Contains('\0', StringComparison.Ordinal) ?? false))
            {
                throw new ArgumentException("Nome o valore di una variabile con un carattere nullo.", nameof(variables));
            }

            builder.Append(variable.Key).Append('=').Append(variable.Value).Append('\0');
        }

        if (variables.Count == 0)
        {
            // Blocco vuoto: comunque due zeri finali.
            builder.Append('\0');
        }

        builder.Append('\0');
        return builder.ToString().ToCharArray();
    }

    /// <summary>Vero se il nome inizia con uno dei <see cref="RemovedPrefixes"/>.</summary>
    public static bool IsRemoved(string name) =>
        RemovedPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Motivo per cui un nome non puo' stare nell'elenco ammesso, o <see langword="null"/> (piano 054, par. 5.1; validatore).
    /// </summary>
    public static string? CheckUserVariableName(string? name)
    {
        if (string.IsNullOrEmpty(name)
            || name.Length > MaxUserVariableNameLength
            || name.Contains('=', StringComparison.Ordinal)
            || name.Contains('\0', StringComparison.Ordinal)
            || name.Trim().Length != name.Length)
        {
            return "malformed";
        }

        if (IsRemoved(name))
        {
            return "forbidden-prefix";
        }

        return ForbiddenUserVariables.Contains(name) ? "forbidden-name" : null;
    }
}
