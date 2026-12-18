using System.Text;

namespace Underdome.Agent.Launching;

/// <summary>
/// Filtro dell'ambiente dei processi avviati come utente cliente (piano 051, par. 5.1; rilievo I-1). Codice puro: toglie le
/// variabili con cui il cliente potrebbe caricare codice proprio nel processo (hook di avvio e profiler .NET, argomenti di
/// WebView2) e rimette i valori della macchina nelle variabili che indicano cartelle di sistema. I prefissi sono costanti di
/// sicurezza, non configurazione: nessuna opzione per riammetterli.
/// </summary>
// Req: SC-01, SC-03, SC-04, SC-12, AG-12
internal static class ChildEnvironment
{
    /// <summary>Prefissi tolti sempre, senza distinzione di maiuscole.</summary>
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

    /// <summary>Variabili che indicano cartelle di sistema: valgono sempre i valori della macchina.</summary>
    public static IReadOnlyList<string> MachineVariables { get; } =
    [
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
        "ComSpec",
        "Path",
    ];

    /// <summary>
    /// Ambiente filtrato: prefissi vietati tolti, cartelle di sistema con i valori fidati (tolte se il valore fidato manca),
    /// le altre variabili invariate. Uscita ordinata per nome, senza duplicati (l'ultima vince).
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Sanitize(
        IReadOnlyList<KeyValuePair<string, string>> source,
        IReadOnlyDictionary<string, string?> trustedValues)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(trustedValues);

        var trusted = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in trustedValues)
        {
            trusted[pair.Key] = pair.Value;
        }

        var result = new Dictionary<string, KeyValuePair<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var variable in source)
        {
            var name = variable.Key;
            if (string.IsNullOrEmpty(name) || IsRemoved(name) || IsMachineVariable(name))
            {
                continue;
            }

            result[name] = new KeyValuePair<string, string>(name, variable.Value ?? string.Empty);
        }

        // Le cartelle di sistema hanno sempre il valore della macchina, qualunque cosa contenga il blocco dell'utente.
        foreach (var name in MachineVariables)
        {
            if (trusted.TryGetValue(name, out var value) && !string.IsNullOrEmpty(value))
            {
                result[name] = new KeyValuePair<string, string>(name, value);
            }
        }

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

    private static bool IsRemoved(string name) =>
        RemovedPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static bool IsMachineVariable(string name) =>
        MachineVariables.Contains(name, StringComparer.OrdinalIgnoreCase);
}
