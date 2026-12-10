using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Underdome.Server.Tls;

/// <summary>
/// Generazione della CA locale e del certificato del server (piano 008, par. 5.2, Q14): ECDSA P-256,
/// SHA-256. La CA serve solo a firmare; il certificato del server dura al massimo 825 giorni ed e'
/// rinnovato dal server con la stessa CA. Nessun archivio di Windows: tutto in memoria.
/// </summary>
// Req: D-24, SC-13, D-32
public sealed class CertificateFactory
{
    /// <summary>OID dell'uso esteso "autenticazione del server" (TLS Web Server Authentication).</summary>
    public const string ServerAuthenticationOid = "1.3.6.1.5.5.7.3.1";

    private static readonly TimeSpan ClockSkew = TimeSpan.FromHours(1);

    private readonly TimeProvider _time;
    private readonly TlsOptions _options;

    public CertificateFactory(TimeProvider time, TlsOptions options)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(options);
        _time = time;
        _options = options;
    }

    /// <summary>CA locale: <c>CA=true</c>, <c>pathLen=0</c>, <c>KeyCertSign | CrlSign</c> (critiche),
    /// <c>NameConstraints</c> critica da <see cref="TlsOptions.PermittedSubnets"/> e
    /// <see cref="TlsOptions.PermittedDnsNames"/> se configurati (D-32), validita'
    /// <see cref="TlsOptions.RootValidityDays"/> da un'ora fa. Contiene la chiave privata.</summary>
    public X509Certificate2 CreateRoot(string commonName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commonName);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(Subject(commonName), key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(
            certificateAuthority: true, hasPathLengthConstraint: true, pathLengthConstraint: 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));

        // Req: D-32 - la CA firma solo per la subnet della sala e i nomi del tablet.
        var permitted = PermittedNames.FromOptions(_options);
        if (!permitted.IsEmpty)
        {
            request.CertificateExtensions.Add(permitted.ToExtension());
        }

        var notBefore = WholeSeconds(_time.GetUtcNow() - ClockSkew);
        var notAfter = notBefore.AddDays(_options.RootValidityDays);
        return request.CreateSelfSigned(notBefore, notAfter);
    }

    /// <summary>Certificato del server firmato da <paramref name="root"/>: <c>CA=false</c>,
    /// <c>DigitalSignature</c>, EKU <c>serverAuth</c>, SAN dalla configurazione, numero di serie
    /// casuale di 16 byte, validita' <see cref="TlsOptions.ServerValidityDays"/> (mai oltre la CA).
    /// Contiene la chiave privata.</summary>
    public X509Certificate2 CreateServer(X509Certificate2 root, SubjectAlternativeNames subjectAlternativeNames)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(subjectAlternativeNames);
        if (!root.HasPrivateKey)
        {
            throw new ArgumentException("La CA non contiene la chiave privata.", nameof(root));
        }

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(Subject(_options.CommonName), key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(
            certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid(ServerAuthenticationOid)], critical: false));

        var sans = new SubjectAlternativeNameBuilder();
        foreach (var ip in subjectAlternativeNames.IpAddresses)
        {
            sans.AddIpAddress(ip);
        }

        foreach (var name in subjectAlternativeNames.DnsNames)
        {
            sans.AddDnsName(name);
        }

        request.CertificateExtensions.Add(sans.Build(critical: false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(
            root, includeKeyIdentifier: true, includeIssuerAndSerial: false));

        var notBefore = WholeSeconds(_time.GetUtcNow() - ClockSkew);
        var notAfter = notBefore.AddDays(_options.ServerValidityDays);
        var rootNotAfter = new DateTimeOffset(root.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        if (notAfter > rootNotAfter)
        {
            notAfter = rootNotAfter;
        }

        using var unsigned = request.Create(root, notBefore, notAfter, RandomSerialNumber());
        return unsigned.CopyWithPrivateKey(key);
    }

    /// <summary>PFX senza password: la protezione e' DPAPI (<c>ISecretProtector</c>). Chi riceve il
    /// risultato lo azzera appena cifrato.</summary>
    public static byte[] ExportPfx(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return certificate.Export(X509ContentType.Pkcs12);
    }

    /// <summary>Carica un PFX senza password. Per il certificato usato da Kestrel servono i flag predefiniti:
    /// con SChannel una chiave <c>EphemeralKeySet</c> non funziona lato server (piano 008, par. 8).</summary>
    public static X509Certificate2 LoadPfx(byte[] pfx, X509KeyStorageFlags flags = X509KeyStorageFlags.DefaultKeySet)
        => X509CertificateLoader.LoadPkcs12(pfx, password: null, flags);

    /// <summary>Impronta SHA-256 in esadecimale maiuscolo, senza separatori: il valore da fissare negli agenti.</summary>
    public static string Sha256Thumbprint(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return certificate.GetCertHashString(HashAlgorithmName.SHA256);
    }

    private static X500DistinguishedName Subject(string commonName)
    {
        var builder = new X500DistinguishedNameBuilder();
        builder.AddCommonName(commonName);
        return builder.Build();
    }

    private static byte[] RandomSerialNumber()
    {
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F; // intero positivo in DER
        serial[0] |= 0x01; // nessuno zero iniziale: resta di 16 byte
        return serial;
    }

    private static DateTimeOffset WholeSeconds(DateTimeOffset value)
        => new(value.UtcTicks - (value.UtcTicks % TimeSpan.TicksPerSecond), TimeSpan.Zero);
}
