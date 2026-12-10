using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Underdome.Server.Tests.Support;

/// <summary>
/// La verifica che l'agente fara' in M4 (piano 008, par. 5.3): nessun archivio di Windows, catena con
/// <see cref="X509ChainTrustMode.CustomRootTrust"/> e la sola CA con l'impronta fissata, scadenza e
/// nome/IP del server (SAN) controllati; tutto il resto si rifiuta.
/// </summary>
public sealed class PinnedCaValidator
{
    private readonly X509Certificate2 _pinnedRoot;

    /// <param name="rootCertificate">La CA (per esempio letta da <c>root.cer</c>).</param>
    /// <param name="pinnedSha256">L'impronta configurata nell'agente: deve coincidere con quella della CA.</param>
    public PinnedCaValidator(X509Certificate2 rootCertificate, string pinnedSha256)
    {
        ArgumentNullException.ThrowIfNull(rootCertificate);
        if (!string.Equals(rootCertificate.GetCertHashString(HashAlgorithmName.SHA256), pinnedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("La CA non ha l'impronta fissata.", nameof(pinnedSha256));
        }

        _pinnedRoot = rootCertificate;
    }

    public bool Validate(X509Certificate2? certificate, SslPolicyErrors errors)
    {
        if (certificate is null || (errors & (SslPolicyErrors.RemoteCertificateNotAvailable | SslPolicyErrors.RemoteCertificateNameMismatch)) != 0)
        {
            return false;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(_pinnedRoot);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
        return chain.Build(certificate)
            && chain.ChainElements[^1].Certificate.RawDataMemory.Span.SequenceEqual(_pinnedRoot.RawDataMemory.Span);
    }
}
