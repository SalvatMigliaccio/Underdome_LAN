using System.Text;

namespace Underdome.Agent.Launching;

/// <summary>
/// Filtro dell'ambiente dei processi avviati come utente cliente (piano 051, par. 5.1; piano 054, par. 5.1, rilievo I-A).
/// Codice puro, ad <b>elenco di variabili ammesse</b>:
/// <list type="number">
/// <item>dal blocco dell'utente restano solo le variabili dell'elenco ammesso (<c>Agent:ChildEnvironment:UserVariables</c>) e le
///   voci che iniziano con <c>=</c> (cartelle correnti per unita'); tutte le altre si scartano, qualunque sia il nome;</item>
/// <item>dalla macchina (ambiente del servizio SYSTEM, che il cliente non scrive, Q91) passano tutte le variabili tranne quelle
///   dell'elenco ammesso, quelle con i prefissi di <see cref="RemovedPrefixes"/> e quelle che iniziano con <c>=</c>.</item>
/// </list>
/// Prefissi e nomi vietati sono costanti di sicurezza, non configurazione: nessuna opzione per riammetterli (Q92).
/// </summary>
// Req: SC-01, SC-03, SC-04, SC-12, AG-12
internal static class ChildEnvironment
{
    /// <summary>Lunghezza massima di un nome nell'elenco ammesso.</summary>
    public const int MaxUserVariableNameLength = 255;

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
    /// Ambiente filtrato (regole nel sommario della classe). Uscita ordinata per nome, senza duplicati (l'ultima vince).
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Sanitize(
        IReadOnlyList<KeyValuePair<string, string>> userBlock,
        IReadOnlyDictionary<string, string?> machineValues,
        IReadOnlySet<string> userVariables) =>
        Sanitize(userBlock, machineValues, userVariables, out _);

    /// <inheritdoc cref="Sanitize(IReadOnlyList{KeyValuePair{string, string}}, IReadOnlyDictionary{string, string?}, IReadOnlySet{string})"/>
    /// <param name="discardedUserVariables">Numero di voci del blocco dell'utente scartate (solo il numero va nel log).</param>
    public static IReadOnlyList<KeyValuePair<string, string>> Sanitize(
        IReadOnlyList<KeyValuePair<string, string>> userBlock,
        IReadOnlyDictionary<string, string?> machineValues,
        IReadOnlySet<string> userVariables,
        out int discardedUserVariables)
    {
        ArgumentNullException.ThrowIfNull(userBlock);
        ArgumentNullException.ThrowIfNull(machineValues);
        ArgumentNullException.ThrowIfNull(userVariables);

        var allowed = new HashSet<string>(userVariables, StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, KeyValuePair<string, string>>(StringComparer.OrdinalIgnoreCase);

        // 2. Dalla macchina: tutto tranne le variabili dell'utente, i prefissi vietati e le voci "=".
        foreach (var variable in machineValues)
        {
            var name = variable.Key;
            if (string.IsNullOrEmpty(name)
                || name[0] == '='
                || allowed.Contains(name)
                || IsRemoved(name)
                || string.IsNullOrEmpty(variable.Value))
            {
                continue;
            }

            result[name] = new KeyValuePair<string, string>(name, variable.Value);
        }

        // 1. Dal blocco dell'utente: solo l'elenco ammesso e le cartelle correnti per unita'.
        var discarded = 0;
        foreach (var variable in userBlock)
        {
            var name = variable.Key;
            var keep = !string.IsNullOrEmpty(name)
                && (name[0] == '=' || (allowed.Contains(name) && !IsRemoved(name) && !ForbiddenUserVariables.Contains(name)));
            if (!keep)
            {
                discarded++;
                continue;
            }

            result[name] = new KeyValuePair<string, string>(name, variable.Value ?? string.Empty);
        }

        discardedUserVariables = discarded;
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
