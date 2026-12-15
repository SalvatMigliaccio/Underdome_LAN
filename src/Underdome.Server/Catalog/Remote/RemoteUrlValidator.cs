using System.Net;

namespace Underdome.Server.Catalog.Remote;

/// <summary>Esito di <see cref="RemoteUrlValidator.Validate(string?, Uri?, RemoteFetchOptions, EgressAddressPolicy?)"/>.
/// <see cref="Host"/> e <see cref="SafePath"/> sono valorizzati appena l'indirizzo si interpreta, anche se poi viene
/// rifiutato, per l'audit; non contengono mai query, frammento o credenziali.</summary>
// Req: D-35, SC-13, NF-06
public sealed record RemoteUrlCheck(
    Uri? Uri,
    RemoteFetchError? Error,
    string? Host,
    string? SafePath,
    IPAddress? BlockedAddress = null)
{
    public bool IsValid => Error is null && Uri is not null;
}

/// <summary>
/// Validazione testuale dell'indirizzo, iniziale e di ogni <c>Location</c> di redirect (piano 048, par. 5.2). Codice puro:
/// nessuna risoluzione DNS e nessuna connessione. Il controllo degli IP risolti avviene poi in
/// <see cref="GuardedConnectCallback"/>.
/// </summary>
// Req: D-35, SC-13, NF-09
public static class RemoteUrlValidator
{
    public const int MaxSafePathLength = 256;

    /// <summary>Valida <paramref name="raw"/>; per un redirect <paramref name="baseUri"/> e' l'indirizzo corrente e gli
    /// indirizzi relativi si risolvono rispetto a quello. Gli IP letterali si controllano con le sole reti costanti e
    /// <c>BlockedNetworks</c>.</summary>
    public static RemoteUrlCheck Validate(string? raw, Uri? baseUri, RemoteFetchOptions options)
        => Validate(raw, baseUri, options, policy: null);

    /// <param name="policy">Politica con le reti locali del server; se nulla si usano le sole reti costanti e configurate.</param>
    public static RemoteUrlCheck Validate(string? raw, Uri? baseUri, RemoteFetchOptions options, EgressAddressPolicy? policy)
    {
        ArgumentNullException.ThrowIfNull(options);

        // 1. Non vuoto, lunghezza, nessun carattere di controllo (anche codificato %00-%1F, %7F).
        var trimmed = raw?.Trim();
        if (string.IsNullOrEmpty(trimmed)
            || trimmed.Length > options.MaxUrlLength
            || trimmed.Any(char.IsControl)
            || ContainsEncodedControl(trimmed))
        {
            return Fail(RemoteFetchError.InvalidUrl);
        }

        // 2. Indirizzo assoluto (relativo solo per un redirect).
        Uri? uri;
        var created = baseUri is null
            ? Uri.TryCreate(trimmed, UriKind.Absolute, out uri)
            : Uri.TryCreate(baseUri, trimmed, out uri);
        if (!created || uri is null || !uri.IsAbsoluteUri)
        {
            return Fail(RemoteFetchError.InvalidUrl);
        }

        string host;
        string safePath;
        try
        {
            host = NormalizeHost(uri);
            safePath = TruncatePath(uri.AbsolutePath);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UriFormatException or ArgumentException)
        {
            return Fail(RemoteFetchError.InvalidUrl);
        }

        if (host.Length == 0)
        {
            return Fail(RemoteFetchError.InvalidUrl);
        }

        // 3. Solo https, anche dopo un redirect.
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal))
        {
            return new RemoteUrlCheck(null, RemoteFetchError.HttpsRequired, host, safePath);
        }

        // 4. Niente user:pass@.
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return new RemoteUrlCheck(null, RemoteFetchError.CredentialsInUrl, host, safePath);
        }

        // 5. Porta ammessa.
        if (!options.AllowedPorts.Contains(uri.Port))
        {
            return new RemoteUrlCheck(null, RemoteFetchError.PortNotAllowed, host, safePath);
        }

        // 6-7. Host: nome DNS con le regole dei suffissi, oppure IP letterale controllato subito.
        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
        {
            if (options.AllowedHostSuffixes.Count > 0)
            {
                return new RemoteUrlCheck(null, RemoteFetchError.HostNotAllowed, host, safePath);
            }

            if (!IPAddress.TryParse(host.Trim('[', ']'), out var literal))
            {
                return new RemoteUrlCheck(null, RemoteFetchError.InvalidUrl, host, safePath);
            }

            var effectivePolicy = policy ?? new EgressAddressPolicy(options, []);
            if (!effectivePolicy.IsAllowed(literal))
            {
                return new RemoteUrlCheck(null, RemoteFetchError.AddressNotAllowed, host, safePath, literal);
            }
        }
        else if (uri.HostNameType != UriHostNameType.Dns || !IsHostAllowed(host, options))
        {
            return new RemoteUrlCheck(null, RemoteFetchError.HostNotAllowed, host, safePath);
        }

        // 8. Il frammento si toglie; la query resta nella richiesta ma non va mai in log o audit.
        var withoutFragment = new Uri(uri.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped), UriKind.Absolute);
        return new RemoteUrlCheck(withoutFragment, null, host, safePath);
    }

    /// <summary>Host in minuscolo (Punycode) senza punto finale; per IPv6 senza parentesi.</summary>
    public static string NormalizeHost(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return uri.IdnHost.ToLowerInvariant().TrimEnd('.');
    }

    private static bool IsHostAllowed(string host, RemoteFetchOptions options)
    {
        if (string.Equals(host, "localhost", StringComparison.Ordinal) || !host.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        if (options.BlockedHostSuffixes.Any(s => MatchesSuffix(host, s)))
        {
            return false;
        }

        return options.AllowedHostSuffixes.Count == 0 || options.AllowedHostSuffixes.Any(s => MatchesSuffix(host, s));
    }

    private static bool MatchesSuffix(string host, string suffix)
        => !string.IsNullOrEmpty(suffix)
            && (string.Equals(host, suffix, StringComparison.Ordinal)
                || host.EndsWith("." + suffix, StringComparison.Ordinal));

    private static string TruncatePath(string path)
        => path.Length <= MaxSafePathLength ? path : path[..MaxSafePathLength];

    private static bool ContainsEncodedControl(string value)
    {
        for (var i = 0; i + 2 < value.Length; i++)
        {
            if (value[i] != '%')
            {
                continue;
            }

            var hi = HexValue(value[i + 1]);
            var lo = HexValue(value[i + 2]);
            if (hi < 0 || lo < 0)
            {
                continue;
            }

            var b = (hi * 16) + lo;
            if (b < 0x20 || b == 0x7F)
            {
                return true;
            }
        }

        return false;
    }

    private static int HexValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1,
    };

    private static RemoteUrlCheck Fail(RemoteFetchError error) => new(null, error, null, null);
}
