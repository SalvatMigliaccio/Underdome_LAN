using System.Security.Cryptography;

namespace Underdome.Server.Security;

/// <summary>
/// Unico punto del server per cifrare e decifrare segreti a riposo (piano 008, par. 5.1).
/// Oggi: chiavi dei certificati TLS. In futuro: credenziali degli account di sala (Fase 2) e
/// chiavi dei cookie del pannello (M3).
/// </summary>
// Req: MN-03, regola 5 di CLAUDE.md - i segreti stanno cifrati con DPAPI, mai in chiaro su disco.
public interface ISecretProtector
{
    /// <summary>Cifra <paramref name="plaintext"/> legandolo a <paramref name="purpose"/>.</summary>
    byte[] Protect(ReadOnlySpan<byte> plaintext, string purpose);

    /// <summary>Decifra dati prodotti da <see cref="Protect"/> con lo stesso <paramref name="purpose"/>.</summary>
    /// <exception cref="CryptographicException">Dati manomessi, cifrati su un'altra macchina o con un altro scopo.</exception>
    byte[] Unprotect(ReadOnlySpan<byte> protectedData, string purpose);
}
