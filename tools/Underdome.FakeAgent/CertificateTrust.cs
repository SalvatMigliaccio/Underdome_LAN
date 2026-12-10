using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Underdome.Tools.FakeAgent;

/// <summary>Validazione del certificato del server: standard, sola CA indicata o certificato di sviluppo su loopback.</summary>
internal sealed class CertificateTrust : IDisposable
{
    private const string ServerAuthOid = "1.3.6.1.5.5.7.3.1";

    private readonly X509Certificate2? _ca;
    private readonly bool _trustDevelopmentCertificate;

    private CertificateTrust(X509Certificate2? ca, bool trustDevelopmentCertificate)
    {
        _ca = ca;
        _trustDevelopmentCertificate = trustDevelopmentCertificate;
    }

    public static CertificateTrust Create(FakeAgentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var ca = options.CaFile is null ? null : X509CertificateLoader.LoadCertificateFromFile(options.CaFile);
        if (options.TrustDevelopmentCertificate)
        {
            Console.WriteLine("ATTENZIONE: certificato di sviluppo accettato senza verifica della catena (solo localhost, mai in produzione).");
        }

        return new CertificateTrust(ca, options.TrustDevelopmentCertificate);
    }

    public bool Validate(System.Security.Cryptography.X509Certificates.X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (_ca is not null)
        {
            // Con --ca la radice fissata deve essere sempre l'unica radice accettata, anche se Windows
            // fiderebbe del certificato per un'altra CA (errors == None). Nome/IP devono sempre combaciare.
            if (certificate is null
                || (errors & (SslPolicyErrors.RemoteCertificateNotAvailable | SslPolicyErrors.RemoteCertificateNameMismatch)) != 0)
            {
                return false;
            }

            using var custom = new X509Chain();
            custom.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            custom.ChainPolicy.CustomTrustStore.Add(_ca);
            custom.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            custom.ChainPolicy.DisableCertificateDownloads = true;
            custom.ChainPolicy.ApplicationPolicy.Add(new Oid(ServerAuthOid));
            if (chain is not null)
            {
                foreach (var element in chain.ChainElements)
                {
                    custom.ChainPolicy.ExtraStore.Add(element.Certificate);
                }
            }

            using var leaf = new X509Certificate2(certificate);
            return custom.Build(leaf)
                && custom.ChainElements.Count > 0
                && custom.ChainElements[^1].Certificate.RawDataMemory.Span.SequenceEqual(_ca.RawDataMemory.Span);
        }

        if (_trustDevelopmentCertificate)
        {
            return errors == SslPolicyErrors.None
                || (certificate is not null && errors == SslPolicyErrors.RemoteCertificateChainErrors);
        }

        return errors == SslPolicyErrors.None;
    }

    public void Dispose() => _ca?.Dispose();
}
