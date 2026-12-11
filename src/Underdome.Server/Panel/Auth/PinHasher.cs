using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Underdome.Server.Panel.Auth;

/// <summary>Validazione formato e hashing PBKDF2-SHA256 + pepper HMAC-SHA256 dei PIN operatore
/// (piano 016, par. 5.2; Q04, Q42, Q43).</summary>
// Req: SC-14, SC-13
public interface IPinHasher
{
    /// <summary>Vero se <paramref name="pin"/> contiene solo cifre ASCII <c>0..9</c> nella lunghezza configurata.</summary>
    bool IsValidPinFormat(string? pin);

    /// <summary>Calcola l'hash nel formato <c>v1$&lt;iterations&gt;$&lt;saltB64&gt;$&lt;hashB64&gt;</c>.</summary>
    string HashPin(string pin);

    /// <summary>Verifica in tempo costante un PIN rispetto all'hash salvato.</summary>
    bool VerifyPin(string pin, string storedHash);

    /// <summary>Esegue una derivazione fittizia a costo equivalente per evitare timing oracle su operatori inesistenti o disabilitati.</summary>
    void DummyVerify(string pin);
}

// Req: SC-14, SC-13
public sealed class PinHasher : IPinHasher
{
    public const string FormatVersion = "v1";
    public const int SaltSizeBytes = 16;
    public const int HashSizeBytes = 32;

    private static readonly byte[] DummySalt =
    [
        0x55, 0x6E, 0x64, 0x65, 0x72, 0x64, 0x6F, 0x6D,
        0x65, 0x44, 0x75, 0x6D, 0x6D, 0x79, 0x53, 0x31,
    ];

    private static readonly byte[] DummyHash = new byte[HashSizeBytes];

    private readonly IPinPepperProvider _pepper;
    private readonly IOptions<PanelAuthOptions> _options;

    public PinHasher(IPinPepperProvider pepper, IOptions<PanelAuthOptions> options)
    {
        ArgumentNullException.ThrowIfNull(pepper);
        ArgumentNullException.ThrowIfNull(options);
        _pepper = pepper;
        _options = options;
    }

    public bool IsValidPinFormat(string? pin)
    {
        if (string.IsNullOrEmpty(pin))
        {
            return false;
        }

        var opts = _options.Value;
        if (pin.Length < opts.MinPinLength || pin.Length > opts.MaxPinLength)
        {
            return false;
        }

        foreach (var ch in pin)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    public string HashPin(string pin)
    {
        if (!IsValidPinFormat(pin))
        {
            // Mai includere il valore del PIN nel messaggio d'eccezione.
            throw new ArgumentException("SC-14: formato PIN non valido.", nameof(pin));
        }

        var iterations = _options.Value.Pbkdf2Iterations;
        var salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        var derived = Derive(pin, salt, iterations);
        try
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatVersion}${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(derived)}");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(derived);
        }
    }

    public bool VerifyPin(string pin, string storedHash)
    {
        if (string.IsNullOrEmpty(pin) || string.IsNullOrEmpty(storedHash))
        {
            return false;
        }

        if (!TryParseHash(storedHash, out var iterations, out var salt, out var expected))
        {
            return false;
        }

        var actual = Derive(pin, salt, iterations);
        try
        {
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(actual);
            CryptographicOperations.ZeroMemory(expected);
        }
    }

    public void DummyVerify(string pin)
    {
        var input = string.IsNullOrEmpty(pin) ? "000000" : pin;
        var iterations = _options.Value.Pbkdf2Iterations;
        var actual = Derive(input, DummySalt, iterations);
        try
        {
            _ = CryptographicOperations.FixedTimeEquals(actual, DummyHash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(actual);
        }
    }

    private byte[] Derive(string pin, ReadOnlySpan<byte> salt, int iterations)
    {
        var pinBytes = Encoding.UTF8.GetBytes(pin);
        byte[]? prehash = null;
        try
        {
            prehash = _pepper.ComputePrehash(pinBytes);
            return Rfc2898DeriveBytes.Pbkdf2(prehash, salt, iterations, HashAlgorithmName.SHA256, HashSizeBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pinBytes);
            if (prehash is not null)
            {
                CryptographicOperations.ZeroMemory(prehash);
            }
        }
    }

    private static bool TryParseHash(string storedHash, out int iterations, out byte[] salt, out byte[] hash)
    {
        iterations = 0;
        salt = [];
        hash = [];

        var parts = storedHash.Split('$');
        if (parts.Length != 4 || !string.Equals(parts[0], FormatVersion, StringComparison.Ordinal))
        {
            return false;
        }

        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out iterations) || iterations < 1)
        {
            return false;
        }

        try
        {
            salt = Convert.FromBase64String(parts[2]);
            hash = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (salt.Length != SaltSizeBytes || hash.Length != HashSizeBytes)
        {
            CryptographicOperations.ZeroMemory(hash);
            return false;
        }

        return true;
    }
}
