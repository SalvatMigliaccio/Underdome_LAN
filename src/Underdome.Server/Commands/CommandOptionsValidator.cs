using System.Globalization;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;

namespace Underdome.Server.Commands;

/// <summary>Validazione all'avvio della sezione <c>Commands</c> (piano 011, par. 5.4; NF-09, D-30).</summary>
// Req: AG-03, NF-09
public sealed class CommandOptionsValidator : IValidateOptions<CommandOptions>
{
    public const int MaxExpirySeconds = 86400;
    public const int MaxSweepIntervalSeconds = 3600;

    public ValidateOptionsResult Validate(string? name, CommandOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (options.DefaultExpirySeconds is < 1 or > MaxExpirySeconds)
        {
            failures.Add($"NF-09: Commands:DefaultExpirySeconds deve essere compreso tra 1 e {MaxExpirySeconds}.");
        }

        if (options.SweepIntervalSeconds is < 1 or > MaxSweepIntervalSeconds)
        {
            failures.Add($"NF-09: Commands:SweepIntervalSeconds deve essere compreso tra 1 e {MaxSweepIntervalSeconds}.");
        }

        if (options.ForeignResultAuditLimit is not { PermitLimit: >= 1, WindowSeconds: >= 1 })
        {
            failures.Add("NF-09: Commands:ForeignResultAuditLimit:PermitLimit e WindowSeconds devono essere almeno 1.");
        }

        if (options.ExpiryOverridesSeconds is not null)
        {
            foreach (var (key, seconds) in options.ExpiryOverridesSeconds)
            {
                if (string.IsNullOrWhiteSpace(key)
                    || int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
                    || !Enum.TryParse<CommandType>(key, ignoreCase: true, out var parsed)
                    || !Enum.IsDefined(parsed))
                {
                    failures.Add($"NF-09: Commands:ExpiryOverridesSeconds contiene un tipo di comando sconosciuto '{key}'.");
                }
                else if (seconds is < 1 or > MaxExpirySeconds)
                {
                    failures.Add($"NF-09: Commands:ExpiryOverridesSeconds:{key} deve essere compreso tra 1 e {MaxExpirySeconds}.");
                }
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
