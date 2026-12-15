using System.Security.Principal;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;

namespace Underdome.Agent.Identity;

/// <summary>SID dell'utente cliente dal nome configurato (piano 039, par. 5.2; usato dall'ACL delle immagini e della pipe 041).</summary>
// Req: SC-01
internal interface IClientAccountResolver
{
    /// <summary>SID del cliente, o <see langword="null"/> se l'utente non esiste. Mai eccezioni.</summary>
    SecurityIdentifier? TryResolveClientSid();
}

/// <summary>
/// <c>Wts</c>: <c>Agent:ClientUserName</c> sul computer locale tradotto con <see cref="NTAccount.Translate(Type)"/> (API gestita,
/// nessun P/Invoke). <c>CurrentUser</c> (sviluppo): l'utente corrente.
/// </summary>
internal sealed class ClientAccountResolver : IClientAccountResolver
{
    private readonly AgentOptions _options;

    public ClientAccountResolver(IOptions<AgentOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
    }

    public SecurityIdentifier? TryResolveClientSid()
    {
        if (_options.SessionMode == AgentSessionMode.CurrentUser)
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User;
        }

        if (string.IsNullOrWhiteSpace(_options.ClientUserName))
        {
            return null;
        }

        try
        {
            var account = new NTAccount(Environment.MachineName, _options.ClientUserName.Trim());
            return (SecurityIdentifier)account.Translate(typeof(SecurityIdentifier));
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException)
        {
            return null;
        }
    }
}
