using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Underdome.Server.Security;

/// <summary>
/// <see cref="ISecretProtector"/> con DPAPI, ambito <see cref="DataProtectionScope.LocalMachine"/>
/// (piano 008, par. 5.1, Q16): il servizio gira con un account virtuale e i dati restano legati al tablet.
/// L'entropia aggiuntiva e' <c>"Underdome.Server/" + purpose</c>, cosi' un segreto non si decifra con
/// uno scopo diverso. La protezione dagli altri utenti della macchina e' l'ACL della cartella dei dati.
/// </summary>
// Req: MN-03, SC-13
[SupportedOSPlatform("windows")]
public sealed class DpapiSecretProtector : ISecretProtector
{
    private const string EntropyPrefix = "Underdome.Server/";

    public byte[] Protect(ReadOnlySpan<byte> plaintext, string purpose)
    {
        var entropy = Entropy(purpose);
        return ProtectedData.Protect(plaintext, DataProtectionScope.LocalMachine, entropy);
    }

    public byte[] Unprotect(ReadOnlySpan<byte> protectedData, string purpose)
    {
        var entropy = Entropy(purpose);
        return ProtectedData.Unprotect(protectedData, DataProtectionScope.LocalMachine, entropy);
    }

    private static byte[] Entropy(string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        return Encoding.UTF8.GetBytes(EntropyPrefix + purpose);
    }
}
