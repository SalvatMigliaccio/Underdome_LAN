using Microsoft.Extensions.Options;

namespace Underdome.Server.Panel.Auth;

/// <summary>Validazione all'avvio della sezione <c>Panel:Auth</c> (piano 016, par. 5.5; NF-09, SC-14).
/// Un valore non valido impedisce l'avvio dentro <c>HostRunner</c> (EventId 1002, codice 3).</summary>
// Req: SC-14, NF-09
public sealed class PanelAuthOptionsValidator : IValidateOptions<PanelAuthOptions>
{
    public ValidateOptionsResult Validate(string? name, PanelAuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.KeysDirectory))
        {
            failures.Add("NF-09: Panel:Auth:KeysDirectory e' obbligatorio.");
        }

        if (options.MinPinLength < PanelAuthOptions.AbsoluteMinimumPinLength
            || options.MinPinLength > PanelAuthOptions.AbsoluteMaximumPinLength)
        {
            failures.Add($"SC-14: Panel:Auth:MinPinLength deve essere compreso tra {PanelAuthOptions.AbsoluteMinimumPinLength} e {PanelAuthOptions.AbsoluteMaximumPinLength}.");
        }

        if (options.MaxPinLength < options.MinPinLength
            || options.MaxPinLength > PanelAuthOptions.AbsoluteMaximumPinLength)
        {
            failures.Add($"SC-14: Panel:Auth:MaxPinLength deve essere almeno Panel:Auth:MinPinLength e al massimo {PanelAuthOptions.AbsoluteMaximumPinLength}.");
        }

        if (options.Pbkdf2Iterations < PanelAuthOptions.MinimumPbkdf2Iterations)
        {
            failures.Add($"SC-14: Panel:Auth:Pbkdf2Iterations deve essere almeno {PanelAuthOptions.MinimumPbkdf2Iterations} (Q04).");
        }

        if (options.MaxFailedAttempts is < 1 or > 100)
        {
            failures.Add("SC-14: Panel:Auth:MaxFailedAttempts deve essere compreso tra 1 e 100.");
        }

        if (options.LockoutMinutesSteps is null || options.LockoutMinutesSteps.Count == 0)
        {
            failures.Add("SC-14: Panel:Auth:LockoutMinutesSteps deve contenere almeno un passo in minuti.");
        }
        else if (options.LockoutMinutesSteps.Any(step => step is < 1 or > 1440))
        {
            failures.Add("SC-14: ogni valore di Panel:Auth:LockoutMinutesSteps deve essere compreso tra 1 e 1440 minuti.");
        }

        if (options.LoginRateLimit is null
            || options.LoginRateLimit.PermitLimit < 1
            || options.LoginRateLimit.WindowSeconds < 1
            || options.LoginRateLimit.GlobalPermitLimit < options.LoginRateLimit.PermitLimit)
        {
            failures.Add("NF-09: Panel:Auth:LoginRateLimit richiede PermitLimit >= 1, GlobalPermitLimit >= PermitLimit e WindowSeconds >= 1.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
