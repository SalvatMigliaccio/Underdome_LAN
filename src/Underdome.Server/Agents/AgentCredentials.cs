using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Underdome.Server.Agents;

/// <summary>
/// Token delle postazioni e codici di registrazione (piano 010, par. 5.2). Si salva solo lo SHA-256 in
/// esadecimale minuscolo: token (256 bit casuali) e codici in chiaro non vanno mai nel database o nei log.
/// </summary>
// Req: SC-13
public static class AgentCredentials
{
    /// <summary>Byte casuali del token (256 bit).</summary>
    public const int TokenBytes = 32;

    /// <summary>Caratteri del codice di registrazione (Q22).</summary>
    public const int EnrollmentCodeLength = 8;

    /// <summary>Alfabeto Crockford Base32: senza I, L, O, U.</summary>
    public const string CrockfordAlphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>Lunghezza massima accettata nell'intestazione Authorization (il token e' di 43 caratteri).</summary>
    public const int MaxTokenLength = 128;

    /// <summary>Nuovo token: 32 byte da <see cref="RandomNumberGenerator"/>, Base64url senza <c>=</c>.</summary>
    public static string CreateToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));

    /// <summary>SHA-256 del token, esadecimale minuscolo (nessun sale: il token e' casuale a 256 bit).</summary>
    public static string HashToken(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return Sha256Hex(token);
    }

    /// <summary>Nuovo codice di registrazione da 8 caratteri Crockford, mostrato come <c>XXXX-XXXX</c>.</summary>
    public static string CreateEnrollmentCode()
    {
        Span<char> chars = stackalloc char[EnrollmentCodeLength];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = CrockfordAlphabet[RandomNumberGenerator.GetInt32(CrockfordAlphabet.Length)];
        }

        return string.Concat(chars[..4], "-", chars[4..]);
    }

    /// <summary>Normalizza il codice digitato: maiuscole, via trattini e spazi, <c>O</c> -> <c>0</c>,
    /// <c>I</c>/<c>L</c> -> <c>1</c>. Restituisce <c>null</c> se non sono 8 caratteri dell'alfabeto.</summary>
    public static string? NormalizeEnrollmentCode(string? code)
    {
        if (code is null || code.Length > 64)
        {
            return null;
        }

        var builder = new StringBuilder(EnrollmentCodeLength);
        foreach (var raw in code)
        {
            if (raw is '-' or ' ')
            {
                continue;
            }

            var c = char.ToUpperInvariant(raw) switch
            {
                'O' => '0',
                'I' or 'L' => '1',
                var other => other,
            };
            if (!CrockfordAlphabet.Contains(c, StringComparison.Ordinal) || builder.Length == EnrollmentCodeLength)
            {
                return null;
            }

            builder.Append(c);
        }

        return builder.Length == EnrollmentCodeLength ? builder.ToString() : null;
    }

    /// <summary>SHA-256 del codice gia' normalizzato.</summary>
    public static string HashEnrollmentCode(string normalizedCode)
    {
        ArgumentNullException.ThrowIfNull(normalizedCode);
        return Sha256Hex(normalizedCode);
    }

    private static string Sha256Hex(string value)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
