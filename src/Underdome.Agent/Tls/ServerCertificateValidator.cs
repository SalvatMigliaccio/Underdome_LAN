using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Underdome.Agent.Configuration;

namespace Underdome.Agent.Tls;

/// <summary>
/// Verifica del certificato del server (piano 036, par. 5.6; docs/04 par. 4 "Verifica dell'agente"), adattata da
/// <c>tools/Underdome.FakeAgent/CertificateTrust.cs</c>: nessun archivio di Windows, catena con
/// <see cref="X509ChainTrustMode.CustomRootTrust"/> e la sola CA fissata, radice costruita uguale a quella CA, uso
/// <c>serverAuth</c>, nome/IP del server nel certificato, nessun download e nessuna revoca online.
/// Il certificato di sviluppo si accetta solo in <c>Development</c> e verso un host di loopback.
/// </summary>
// Req: SC-13
internal sealed class ServerCertificateValidator : IDisposable
{
    private const string ServerAuthOid = "1.3.6.1.5.5.7.3.1";

    private readonly X509Certificate2? _pinnedCa;
    private readonly string _expectedHost;
    private readonly bool _trustDevelopmentCertificate;

    /// <param name="pinnedCa">La CA della sala (obbligatoria se non si accetta il certificato di sviluppo).</param>
    /// <param name="expectedHost">Host dell'URL del server: il certificato deve riportarlo (SAN).</param>
    /// <param name="trustDevelopmentCertificate">Gia' verificato da <see cref="AgentOptionsValidator"/>: solo Development e loopback.</param>
    public ServerCertificateValidator(X509Certificate2? pinnedCa, string expectedHost, bool trustDevelopmentCertificate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedHost);
        if (pinnedCa is null && !trustDevelopmentCertificate)
        {
            throw new ArgumentNullException(nameof(pinnedCa), "Serve la CA fissata.");
        }

        _pinnedCa = pinnedCa;
        _expectedHost = expectedHost;

        // Il certificato di sviluppo vale solo verso un host di loopback: altrimenti si rifiuta sempre.
        _trustDevelopmentCertificate = trustDevelopmentCertificate
            && AgentOptionsValidator.IsLoopbackHost(new UriBuilder(Uri.UriSchemeHttps, expectedHost).Uri);
    }

    /// <summary>Host atteso nel certificato.</summary>
    public string ExpectedHost => _expectedHost;

    /// <summary>Carica la CA, ne verifica l'impronta e crea il validatore. Lancia <see cref="CaFingerprintMismatchException"/>
    /// se l'impronta non coincide.</summary>
    public static ServerCertificateValidator Create(Uri server, string? caFile, string? caSha256, bool trustDevelopmentCertificate)
    {
        ArgumentNullException.ThrowIfNull(server);
        X509Certificate2? ca = null;
        if (!string.IsNullOrWhiteSpace(caFile))
        {
            ca = LoadPinnedCa(caFile, caSha256);
        }

        return new ServerCertificateValidator(ca, server.IdnHost, trustDevelopmentCertificate && ca is null);
    }

    /// <summary>Carica la CA dal file e verifica che lo SHA-256 del DER sia <paramref name="expectedSha256"/>.</summary>
    public static X509Certificate2 LoadPinnedCa(string caFile, string? expectedSha256)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caFile);
        var expected = AgentOptionsValidator.NormalizeSha256(expectedSha256)
            ?? throw new CaFingerprintMismatchException();
        var certificate = X509CertificateLoader.LoadCertificateFromFile(caFile);
        if (!string.Equals(Sha256Hex(certificate), expected, StringComparison.Ordinal))
        {
            certificate.Dispose();
            throw new CaFingerprintMismatchException();
        }

        return certificate;
    }

    /// <summary>Impronta SHA-256 del certificato (DER), esadecimale maiuscola come <c>root.cer.sha256.txt</c>.</summary>
    public static string Sha256Hex(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return Convert.ToHexString(SHA256.HashData(certificate.RawDataMemory.Span));
    }

    /// <summary>Callback per <c>SslStream</c>, <c>SocketsHttpHandler</c> e <c>ClientWebSocket</c>.</summary>
    public bool Validate(object? sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors) =>
        Validate(certificate, chain, errors);

    public bool Validate(X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null
            || (errors & (SslPolicyErrors.RemoteCertificateNotAvailable | SslPolicyErrors.RemoteCertificateNameMismatch)) != 0)
        {
            return false;
        }

        using var leaf = new X509Certificate2(certificate);

        // Difesa in profondita': il nome si verifica anche qui, non solo da SslStream.
        if (!leaf.MatchesHostname(_expectedHost, allowWildcards: false, allowCommonName: false))
        {
            return false;
        }

        if (_pinnedCa is not null)
        {
            using var custom = new X509Chain();
            custom.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            custom.ChainPolicy.CustomTrustStore.Add(_pinnedCa);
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

            return custom.Build(leaf)
                && custom.ChainElements.Count > 0
                && custom.ChainElements[^1].Certificate.RawDataMemory.Span.SequenceEqual(_pinnedCa.RawDataMemory.Span);
        }

        // Solo Development + loopback (verificato nel costruttore): certificato di sviluppo di ASP.NET.
        return _trustDevelopmentCertificate
            && (errors == SslPolicyErrors.None || errors == SslPolicyErrors.RemoteCertificateChainErrors);
    }

    public void Dispose() => _pinnedCa?.Dispose();
}

/// <summary>Il file della CA non ha l'impronta configurata (codice di uscita 3).</summary>
internal sealed class CaFingerprintMismatchException : Exception
{
    public CaFingerprintMismatchException()
        : base("L'impronta SHA-256 della CA non coincide con quella configurata.")
    {
    }

    public CaFingerprintMismatchException(string message)
        : base(message)
    {
    }

    public CaFingerprintMismatchException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
