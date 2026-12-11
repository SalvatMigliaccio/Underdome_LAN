using Microsoft.Extensions.Options;

namespace Underdome.Server.Sessions;

/// <summary>Validazione all'avvio della sezione <c>AccessRequests</c> (piano 012, par. 5.1; NF-09, D-30).</summary>
// Req: CV-03, NF-09
public sealed class SessionOptionsValidator : IValidateOptions<SessionOptions>
{
    public const int MaxSweepIntervalSeconds = 3600;

    public ValidateOptionsResult Validate(string? name, SessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.SweepIntervalSeconds is < 1 or > MaxSweepIntervalSeconds)
        {
            return ValidateOptionsResult.Fail(
                $"NF-09: AccessRequests:SweepIntervalSeconds deve essere compreso tra 1 e {MaxSweepIntervalSeconds}.");
        }

        return ValidateOptionsResult.Success;
    }
}
