using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Underdome.Agent.Configuration;

/// <summary>Formato del MAC dichiarato al server, con le stesse regole del server (piano 010): unicast, non tutto zero,
/// normalizzato in <c>AA-BB-CC-DD-EE-FF</c>. Il MAC non e' un segreto.</summary>
// Req: WL-01
internal static class MacAddressFormat
{
    public static bool TryNormalize(string? input, [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;
        if (input is null)
        {
            return false;
        }

        var trimmed = input.Trim();
        string hex;
        if (trimmed.Length == 12)
        {
            hex = trimmed;
        }
        else if (trimmed.Length == 17 && (HasSeparators(trimmed, '-') || HasSeparators(trimmed, ':')))
        {
            hex = string.Concat(Enumerable.Range(0, 6).Select(i => trimmed.Substring(i * 3, 2)));
        }
        else
        {
            return false;
        }

        var bytes = new byte[6];
        for (var i = 0; i < 6; i++)
        {
            if (!byte.TryParse(hex.AsSpan(i * 2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out bytes[i]))
            {
                return false;
            }
        }

        return TryFormat(bytes, out normalized);
    }

    /// <summary>Formatta 6 byte di indirizzo fisico; falso per multicast o tutto zero.</summary>
    public static bool TryFormat(ReadOnlySpan<byte> bytes, [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;
        if (bytes.Length != 6 || (bytes[0] & 0x01) != 0 || !bytes.ContainsAnyExcept((byte)0))
        {
            return false;
        }

        normalized = string.Join('-', bytes.ToArray().Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
        return true;
    }

    private static bool HasSeparators(string value, char separator)
    {
        for (var i = 2; i < value.Length; i += 3)
        {
            if (value[i] != separator)
            {
                return false;
            }
        }

        return true;
    }
}
