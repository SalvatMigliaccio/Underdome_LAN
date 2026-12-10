using Microsoft.Extensions.Options;

namespace Underdome.Server.Hosting;

/// <summary>
/// Marcatore senza proprieta': serve solo ad agganciare <see cref="TransportSecurityRules"/>
/// alla validazione all'avvio (<c>ValidateOnStart</c>), che scatta prima che Kestrel apra la porta.
/// </summary>
// Req: SC-13, D-24
public sealed class TransportSecurityOptions;

/// <summary>Applica <see cref="TransportSecurityRules"/> alla configurazione dell'host, in ogni ambiente.</summary>
// Req: SC-13 - nessun if (IsDevelopment()) intorno a queste regole.
public sealed class TransportSecurityOptionsValidator : IValidateOptions<TransportSecurityOptions>
{
    private readonly IConfiguration _configuration;

    public TransportSecurityOptionsValidator(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public ValidateOptionsResult Validate(string? name, TransportSecurityOptions options)
    {
        var errors = TransportSecurityRules.Validate(_configuration);
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
