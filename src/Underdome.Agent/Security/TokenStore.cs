using System.Security.Cryptography;
using System.Text;
using Underdome.Agent.Configuration;
using Underdome.Agent.Storage;

namespace Underdome.Agent.Security;

/// <summary>Protezione dei segreti a riposo (piano 036, par. 5.4). Interfaccia per i test.</summary>
// Req: SC-13
internal interface ISecretProtector
{
    byte[] Protect(byte[] plaintext);

    byte[] Unprotect(byte[] protectedData);
}

/// <summary>
/// DPAPI con entropia fissa non segreta: <see cref="DataProtectionScope.LocalMachine"/> in <c>Wts</c> (il journal e'
/// leggibile solo da SYSTEM e Administrators), <see cref="DataProtectionScope.CurrentUser"/> in sviluppo.
/// </summary>
internal sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Underdome.Agent.Token.v1");

    private readonly DataProtectionScope _scope;

    public DpapiSecretProtector(DataProtectionScope scope)
    {
        _scope = scope;
    }

    public static DpapiSecretProtector ForMode(AgentSessionMode mode) =>
        new(mode == AgentSessionMode.Wts ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser);

    public byte[] Protect(byte[] plaintext) => ProtectedData.Protect(plaintext, Entropy, _scope);

    public byte[] Unprotect(byte[] protectedData) => ProtectedData.Unprotect(protectedData, Entropy, _scope);
}

/// <summary>
/// Token della postazione: cifrato nel journal, in chiaro solo in memoria per l'intestazione <c>Authorization</c>.
/// Mai in log, eccezioni, <c>ToString()</c> o output dei comandi (CLAUDE.md regola 5).
/// </summary>
// Req: SC-13
internal interface ITokenStore
{
    /// <summary>Il token in chiaro, o <see langword="null"/> se la postazione non e' registrata o il dato non e' decifrabile.</summary>
    Task<string?> TryLoadAsync(CancellationToken cancellationToken);
}

/// <inheritdoc cref="ITokenStore"/>
internal sealed class TokenStore : ITokenStore
{
    private readonly IAgentJournal _journal;
    private readonly ISecretProtector _protector;

    public TokenStore(IAgentJournal journal, ISecretProtector protector)
    {
        _journal = journal;
        _protector = protector;
    }

    /// <summary>Cifra il token per <see cref="IAgentJournal.ResetForEnrollmentAsync"/>; azzera la copia in chiaro dei byte.</summary>
    public byte[] Protect(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var plain = Encoding.UTF8.GetBytes(token);
        try
        {
            return _protector.Protect(plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public async Task<string?> TryLoadAsync(CancellationToken cancellationToken)
    {
        var protectedToken = await _journal.GetProtectedTokenAsync(cancellationToken).ConfigureAwait(false);
        if (protectedToken is null || protectedToken.Length == 0)
        {
            return null;
        }

        byte[] plain;
        try
        {
            plain = _protector.Unprotect(protectedToken);
        }
        catch (CryptographicException)
        {
            // Journal copiato da un altro PC o da un altro utente: serve una nuova registrazione.
            return null;
        }

        try
        {
            var token = Encoding.UTF8.GetString(plain);
            return string.IsNullOrWhiteSpace(token) ? null : token;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}
