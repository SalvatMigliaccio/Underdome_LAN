using System.IO;

namespace Underdome.Agent.Interop;

/// <summary>
/// Lettura di un blocco d'ambiente nativo (<c>nome=valore\0...\0\0</c>, UTF-16) restituito da <c>CreateEnvironmentBlock</c>
/// (piano 051, par. 5.1). Nessun P/Invoke: solo lettura della memoria del <b>proprio</b> processo, con un limite di sicurezza.
/// </summary>
// Req: SC-01, AG-12
internal static class EnvironmentBlock
{
    /// <summary>Dimensione massima letta (1 MB): oltre, il blocco si considera non valido.</summary>
    public const int MaxBytes = 1024 * 1024;

    /// <summary>
    /// Variabili del blocco nell'ordine in cui compaiono. Le voci che iniziano con <c>=</c> (cartelle correnti per unita')
    /// hanno il nome fino al secondo <c>=</c>. Lancia <see cref="InvalidDataException"/> se il doppio zero manca entro
    /// <paramref name="maxBytes"/>.
    /// </summary>
    public static unsafe IReadOnlyList<KeyValuePair<string, string>> Read(IntPtr block, int maxBytes = MaxBytes)
    {
        if (block == IntPtr.Zero)
        {
            throw new InvalidDataException("Blocco d'ambiente nullo.");
        }

        var maxChars = maxBytes / sizeof(char);
        var chars = (char*)block;
        var variables = new List<KeyValuePair<string, string>>();
        var start = 0;
        for (var i = 0; i < maxChars; i++)
        {
            if (chars[i] != '\0')
            {
                continue;
            }

            if (i == start)
            {
                // Stringa vuota: fine del blocco (doppio zero, o blocco vuoto con un solo zero iniziale seguito da zero).
                return variables;
            }

            var entry = new string(chars, start, i - start);
            var separator = entry.IndexOf('=', 1);
            if (separator > 0)
            {
                variables.Add(new KeyValuePair<string, string>(entry[..separator], entry[(separator + 1)..]));
            }

            start = i + 1;
        }

        throw new InvalidDataException("Blocco d'ambiente senza terminazione entro il limite di sicurezza.");
    }
}
