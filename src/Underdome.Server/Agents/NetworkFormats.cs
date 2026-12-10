using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;

namespace Underdome.Server.Agents;

/// <summary>MAC e IP dichiarati o visti per una postazione (piano 010, par. 5.3 e 5.5). Il MAC non e' un segreto.</summary>
// Req: WL-01
public static class NetworkFormats
{
    /// <summary>Lunghezza massima di <c>AgentVersion</c> (piano 010, par. 5.3 e 5.5).</summary>
    public const int MaxAgentVersionLength = 32;

    /// <summary>Accetta solo versioni ASCII stampabili in <c>[A-Za-z0-9._+-]</c> (1..32 caratteri):
    /// rifiuta spazi, caratteri di controllo (<c>\r\n</c>) ed escape ANSI prima di scrivere su log o console.</summary>
    // Req: SC-13, NF-06
    public static bool IsValidAgentVersion([NotNullWhen(true)] string? version)
    {
        if (string.IsNullOrEmpty(version) || version.Length > MaxAgentVersionLength)
        {
            return false;
        }

        foreach (var c in version)
        {
            if (!((c is >= 'A' and <= 'Z')
                || (c is >= 'a' and <= 'z')
                || (c is >= '0' and <= '9')
                || c is '.' or '_' or '+' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Accetta <c>AA-BB-CC-DD-EE-FF</c>, <c>AA:BB:CC:DD:EE:FF</c>, <c>AABBCCDDEEFF</c> (maiuscole o minuscole);
    /// rifiuta indirizzi multicast/broadcast e tutto zero. Normalizza in <c>AA-BB-CC-DD-EE-FF</c>.</summary>
    public static bool TryNormalizeMac(string? input, [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;
        if (input is null)
        {
            return false;
        }

        string hex;
        if (input.Length == 12)
        {
            hex = input;
        }
        else if (input.Length == 17 && (HasSeparators(input, '-') || HasSeparators(input, ':')))
        {
            hex = string.Concat(Enumerable.Range(0, 6).Select(i => input.Substring(i * 3, 2)));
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

        // Bit I/G del primo byte: 1 = multicast (anche FF-FF-FF-FF-FF-FF). Un magic packet va a un MAC unicast.
        if ((bytes[0] & 0x01) != 0 || bytes.All(b => b == 0))
        {
            return false;
        }

        normalized = Convert.ToHexString(bytes).Chunk(2).Select(pair => new string(pair)).Aggregate((a, b) => a + "-" + b);
        return true;
    }

    /// <summary>IP remoto come testo; un IPv4 mappato su IPv6 torna IPv4.</summary>
    public static string? NormalizeIp(IPAddress? address)
    {
        if (address is null)
        {
            return null;
        }

        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }

    private static bool HasSeparators(string input, char separator)
    {
        for (var i = 2; i < input.Length; i += 3)
        {
            if (input[i] != separator)
            {
                return false;
            }
        }

        return true;
    }
}
