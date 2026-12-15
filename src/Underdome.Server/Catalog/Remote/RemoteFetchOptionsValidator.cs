using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Underdome.Server.Catalog.Remote;

/// <summary>Validatore all'avvio di <c>Catalog:RemoteFetch</c> (piano 048, par. 5.1): in caso di errore EventId 1002 e
/// codice di uscita 3 (D-30).</summary>
// Req: D-35, NF-09
public sealed partial class RemoteFetchOptionsValidator : IValidateOptions<RemoteFetchOptions>
{
    public ValidateOptionsResult Validate(string? name, RemoteFetchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        const string P = "NF-09: Catalog:RemoteFetch:";

        if (options.AllowedPorts is null || options.AllowedPorts.Count == 0)
        {
            failures.Add(P + "AllowedPorts non puo' essere vuota.");
        }
        else if (options.AllowedPorts.Any(p => p is < 1 or > 65535))
        {
            failures.Add(P + "AllowedPorts deve contenere solo porte tra 1 e 65535.");
        }

        if (options.MaxRedirects is < 0 or > 10)
        {
            failures.Add(P + "MaxRedirects deve essere compreso tra 0 e 10.");
        }

        if (options.ConnectTimeoutSeconds is < 1 or > 30)
        {
            failures.Add(P + "ConnectTimeoutSeconds deve essere compreso tra 1 e 30.");
        }

        if (options.TotalTimeoutSeconds < options.ConnectTimeoutSeconds || options.TotalTimeoutSeconds > 120 || options.TotalTimeoutSeconds < 1)
        {
            failures.Add(P + "TotalTimeoutSeconds deve essere compreso tra ConnectTimeoutSeconds e 120.");
        }

        if (options.MaxUrlLength is < 64 or > 8192)
        {
            failures.Add(P + "MaxUrlLength deve essere compreso tra 64 e 8192.");
        }

        if (options.MaxResponseHeadersKb is < 8 or > 256)
        {
            failures.Add(P + "MaxResponseHeadersKb deve essere compreso tra 8 e 256.");
        }

        if (!IsValidUserAgent(options.UserAgent))
        {
            failures.Add(P + "UserAgent e' obbligatorio, ASCII stampabile, al massimo 200 caratteri e senza a capo.");
        }

        foreach (var network in options.BlockedNetworks ?? [])
        {
            if (string.IsNullOrWhiteSpace(network) || !System.Net.IPNetwork.TryParse(network.Trim(), out _))
            {
                failures.Add(P + "BlockedNetworks contiene una voce non interpretabile come CIDR.");
                break;
            }
        }

        ValidateSuffixes(options.BlockedHostSuffixes, "BlockedHostSuffixes", failures);
        ValidateSuffixes(options.AllowedHostSuffixes, "AllowedHostSuffixes", failures);

        if (options.MaxConcurrentFetches is < 1 or > 10)
        {
            failures.Add(P + "MaxConcurrentFetches deve essere compreso tra 1 e 10.");
        }

        if (options.RateLimit is null || options.RateLimit.PermitLimit < 1 || options.RateLimit.WindowSeconds < 1)
        {
            failures.Add(P + "RateLimit richiede PermitLimit >= 1 e WindowSeconds >= 1.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    internal static bool IsValidHostSuffix(string? suffix)
        => !string.IsNullOrEmpty(suffix) && suffix.Length <= 253 && HostSuffixRegex().IsMatch(suffix);

    private static void ValidateSuffixes(List<string>? suffixes, string setting, List<string> failures)
    {
        foreach (var suffix in suffixes ?? [])
        {
            if (!IsValidHostSuffix(suffix))
            {
                failures.Add($"NF-09: Catalog:RemoteFetch:{setting} deve contenere hostname validi in minuscolo, senza punto iniziale.");
                return;
            }
        }
    }

    private static bool IsValidUserAgent(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent) || userAgent.Length > 200)
        {
            return false;
        }

        foreach (var ch in userAgent)
        {
            if (ch is < (char)0x20 or > (char)0x7E)
            {
                return false;
            }
        }

        return true;
    }

    [GeneratedRegex("^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*$", RegexOptions.CultureInvariant)]
    private static partial Regex HostSuffixRegex();
}
