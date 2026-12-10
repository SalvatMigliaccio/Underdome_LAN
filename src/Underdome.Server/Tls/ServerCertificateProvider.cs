using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Underdome.Server.Hosting;
using Underdome.Server.Security;

namespace Underdome.Server.Tls;

/// <summary>
/// Certificato HTTPS del server (piano 008, par. 5.2). Al primo uso:
/// 1. cartella senza file: genera CA e certificato del server e scrive i quattro file;
/// 2. CA valida ma certificato del server mancante, scaduto, in scadenza o con SAN diversi: rigenera
///    solo il certificato del server con la stessa CA (agenti e telefono non cambiano nulla);
/// 3. file presenti ma non decifrabili o non validi: <see cref="TlsCertificateException"/>, nessuna
///    rigenerazione e nessun file sovrascritto;
/// 4. registra impronte e scadenza (valori pubblici).
/// Prima di leggere o scrivere qualcosa verifica l'ACL della cartella e dei <c>.dpapi</c> (D-31) e, per una
/// CA esistente, che abbia i vincoli di nome configurati (D-32). Dopo il caricamento la chiave privata
/// della CA non resta in memoria: serve solo all'avvio per firmare il certificato del server.
/// </summary>
// Req: D-24, SC-13, MN-03, D-31, D-32
public sealed class ServerCertificateProvider : IDisposable
{
    public const string RootProtectedFileName = "root.pfx.dpapi";
    public const string ServerProtectedFileName = "server.pfx.dpapi";
    public const string RootCertificateFileName = "root.cer";
    public const string RootThumbprintFileName = "root.cer.sha256.txt";
    public const string RootPurpose = "tls-root";
    public const string ServerPurpose = "tls-server";

    private readonly TlsOptions _options;
    private readonly ISecretProtector _protector;
    private readonly TimeProvider _time;
    private readonly ILogger<ServerCertificateProvider> _logger;
    private readonly CertificateFactory _factory;
    private readonly CertificateAclPolicy _aclPolicy;
    private readonly Lock _gate = new();
    private X509Certificate2? _root;
    private X509Certificate2? _server;
    private bool _disposed;

    public ServerCertificateProvider(
        TlsOptions options,
        string certificateDirectory,
        ISecretProtector protector,
        TimeProvider time,
        ILogger<ServerCertificateProvider> logger,
        CertificateAclPolicy? aclPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(certificateDirectory);
        _options = options;
        CertificateDirectory = Path.GetFullPath(certificateDirectory);
        _protector = protector;
        _time = time;
        _logger = logger;
        _factory = new CertificateFactory(time, options);
        _aclPolicy = aclPolicy ?? CertificateAclPolicy.Strict;
    }

    public string CertificateDirectory { get; }

    /// <summary>Il certificato del server con la chiave privata, caricato una volta sola.</summary>
    /// <exception cref="TlsCertificateException">File esistenti ma non utilizzabili.</exception>
    public X509Certificate2 GetServerCertificate()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_server is null)
            {
                LoadOrCreate();
            }

            return _server!;
        }
    }

    /// <summary>La parte pubblica della CA (senza chiave privata: correzione 5 della revisione del piano 008).</summary>
    public X509Certificate2 GetRootCertificate()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_root is null)
            {
                LoadOrCreate();
            }

            return _root!;
        }
    }

    private string PathOf(string fileName) => Path.Combine(CertificateDirectory, fileName);

    private void LoadOrCreate()
    {
        EnsureDirectoryWithRestrictedAcl();
        var sans = SubjectAlternativeNames.FromConfiguration(_options.SubjectAlternativeNames);

        var (root, server) = LoadOrCreateCore(sans);

        // Req: SC-13 - la chiave privata della CA serve solo qui: in memoria resta la parte pubblica.
        X509Certificate2 publicRoot;
        try
        {
            publicRoot = X509CertificateLoader.LoadCertificate(root.RawData);
        }
        finally
        {
            root.Dispose();
        }

        _root = publicRoot;
        _server = server;
        var rootThumbprint = CertificateFactory.Sha256Thumbprint(publicRoot);
        var serverThumbprint = CertificateFactory.Sha256Thumbprint(server);
        var notAfter = Utc(server.NotAfter);
        TlsLog.CertificatesReady(_logger, rootThumbprint, serverThumbprint, notAfter);
    }

    // Req: SC-13, D-31 - cartella creata con l'ACL ristretta; cartella e .dpapi verificati a ogni avvio,
    // prima di decifrare o scrivere chiavi. Vale anche per un Tls:CertificateDirectory assoluto.
    private void EnsureDirectoryWithRestrictedAcl()
    {
        if (!Directory.Exists(CertificateDirectory))
        {
            if (_aclPolicy.RestrictAcl && OperatingSystem.IsWindows())
            {
                DataDirectoryAcl.CreateRestricted(CertificateDirectory);
            }
            else
            {
                Directory.CreateDirectory(CertificateDirectory);
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var open = new List<string>();
        foreach (var path in Directory.EnumerateFiles(CertificateDirectory, "*.dpapi").Prepend(CertificateDirectory))
        {
            if (DataDirectoryAcl.GrantsReadToBroadGroups(path))
            {
                open.Add(path);
            }
        }

        if (open.Count == 0)
        {
            return;
        }

        if (_aclPolicy.EnforceAcl)
        {
            throw new TlsCertificateException(
                $"leggibili da gruppi ampi: {string.Join(", ", open)}", TlsCertificateProblem.AclTooOpen)
            {
                Data = { [OpenPathsKey] = open },
            };
        }

        TlsLog.CertificateAclTooOpen(_logger, open);
    }

    /// <summary>Chiave di <see cref="Exception.Data"/> con i percorsi troppo aperti (per il log 1037).</summary>
    public const string OpenPathsKey = "Underdome.OpenPaths";

    private (X509Certificate2 Root, X509Certificate2 Server) LoadOrCreateCore(SubjectAlternativeNames sans)
    {
        if (!File.Exists(PathOf(RootProtectedFileName)))
        {
            var leftovers = new[] { ServerProtectedFileName, RootCertificateFileName, RootThumbprintFileName }
                .Where(f => File.Exists(PathOf(f)))
                .ToList();
            if (leftovers.Count > 0)
            {
                throw new TlsCertificateException(
                    $"{RootProtectedFileName} manca ma la cartella contiene {string.Join(", ", leftovers)}");
            }

            var newRoot = CreateAndStoreRoot();
            try
            {
                var newServer = CreateAndStoreServer(newRoot, sans);
                var rootThumbprint = CertificateFactory.Sha256Thumbprint(newRoot);
                TlsLog.RootGenerated(_logger, CertificateDirectory, rootThumbprint);
                return (newRoot, newServer);
            }
            catch
            {
                newRoot.Dispose();
                throw;
            }
        }

        var root = LoadRoot();
        try
        {
            EnsurePublicRootFiles(root);
            var server = LoadServerOrNull(root) is { } existing
                ? RenewIfNeeded(root, existing, sans)
                : CreateAndStoreServer(root, sans, "mancante");
            return (root, server);
        }
        catch
        {
            root.Dispose();
            throw;
        }
    }

    private X509Certificate2 CreateAndStoreRoot()
    {
        using var generated = _factory.CreateRoot(_options.CommonName + " CA");
        var pfx = CertificateFactory.ExportPfx(generated);
        try
        {
            SecretFile.WriteProtected(PathOf(RootProtectedFileName), pfx, RootPurpose, _protector);
            var root = CertificateFactory.LoadPfx(pfx, X509KeyStorageFlags.EphemeralKeySet);
            WritePublicRootFiles(root);
            return root;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }

    private X509Certificate2 CreateAndStoreServer(X509Certificate2 root, SubjectAlternativeNames sans, string? reason = null)
    {
        using var generated = _factory.CreateServer(root, sans);
        var pfx = CertificateFactory.ExportPfx(generated);
        try
        {
            SecretFile.WriteProtected(PathOf(ServerProtectedFileName), pfx, ServerPurpose, _protector);

            // Flag predefiniti: SChannel non usa chiavi effimere lato server (par. 8).
            var server = CertificateFactory.LoadPfx(pfx);
            if (reason is not null)
            {
                var thumbprint = CertificateFactory.Sha256Thumbprint(server);
                var notAfter = Utc(server.NotAfter);
                TlsLog.ServerCertificateRenewed(_logger, reason, thumbprint, notAfter);
            }

            return server;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }

    private X509Certificate2 LoadRoot()
    {
        X509Certificate2 root;
        try
        {
            root = LoadProtected(RootProtectedFileName, RootPurpose, X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (CryptographicException ex)
        {
            throw new TlsCertificateException($"{RootProtectedFileName} non decifrabile su questa macchina o non valido", ex);
        }

        var now = _time.GetUtcNow();
        var basic = root.Extensions.OfType<X509BasicConstraintsExtension>().FirstOrDefault();
        string? problem = null;
        if (!root.HasPrivateKey)
        {
            problem = "senza chiave privata";
        }
        else if (basic is not { CertificateAuthority: true })
        {
            problem = "non e' una CA";
        }
        else if (now < Utc(root.NotBefore) || now >= Utc(root.NotAfter))
        {
            problem = $"fuori dal periodo di validita' ({Utc(root.NotBefore):O} - {Utc(root.NotAfter):O})";
        }

        if (problem is not null)
        {
            root.Dispose();
            throw new TlsCertificateException($"{RootProtectedFileName}: CA {problem}");
        }

        // Req: D-32 - i vincoli si fissano alla creazione della CA: se la configurazione e' diversa serve una
        // nuova CA, decisa dall'utente (niente rigenerazione silenziosa: l'impronta negli agenti cambierebbe).
        var configured = PermittedNames.FromOptions(_options);
        string? mismatch;
        try
        {
            var actual = PermittedNames.Read(root);
            mismatch = actual.SetEquals(configured) ? null : $"CA: {actual}; configurazione: {configured}";
        }
        catch (FormatException ex)
        {
            mismatch = $"CA: vincoli non riconosciuti ({ex.Message}); configurazione: {configured}";
        }

        if (mismatch is not null)
        {
            root.Dispose();
            throw new TlsCertificateException(mismatch, TlsCertificateProblem.RootConstraintsMismatch);
        }

        return root;
    }

    private X509Certificate2? LoadServerOrNull(X509Certificate2 root)
    {
        if (!File.Exists(PathOf(ServerProtectedFileName)))
        {
            return null;
        }

        X509Certificate2 server;
        try
        {
            server = LoadProtected(ServerProtectedFileName, ServerPurpose, X509KeyStorageFlags.DefaultKeySet);
        }
        catch (CryptographicException ex)
        {
            throw new TlsCertificateException($"{ServerProtectedFileName} non decifrabile su questa macchina o non valido", ex);
        }

        if (!server.HasPrivateKey || !IsIssuedBy(server, root))
        {
            server.Dispose();
            throw new TlsCertificateException($"{ServerProtectedFileName} non e' firmato dalla CA di {RootProtectedFileName} o non ha la chiave privata");
        }

        return server;
    }

    private X509Certificate2 RenewIfNeeded(X509Certificate2 root, X509Certificate2 server, SubjectAlternativeNames sans)
    {
        var reason = RenewalReason(root, server, sans);
        if (reason is null)
        {
            return server;
        }

        server.Dispose();
        return CreateAndStoreServer(root, sans, reason);
    }

    private string? RenewalReason(X509Certificate2 root, X509Certificate2 server, SubjectAlternativeNames sans)
    {
        var now = _time.GetUtcNow();
        var notAfter = Utc(server.NotAfter);
        if (now >= notAfter)
        {
            return "scaduto";
        }

        if (now < Utc(server.NotBefore))
        {
            return "non ancora valido";
        }

        // Un certificato gia' limitato alla scadenza della CA non si rinnova: il nuovo scadrebbe allo stesso
        // istante (correzione 4). Avvisa CertificateExpiryMonitor, con la scadenza della CA.
        if (notAfter - now <= TimeSpan.FromDays(_options.RenewBeforeDays) && notAfter < Utc(root.NotAfter))
        {
            return $"in scadenza entro {_options.RenewBeforeDays} giorni";
        }

        if (!ReadSubjectAlternativeNames(server).SetEquals(sans))
        {
            return "SAN diversi dalla configurazione";
        }

        return null;
    }

    /// <summary>I SAN di un certificato (IP e nomi DNS).</summary>
    public static SubjectAlternativeNames ReadSubjectAlternativeNames(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        var extension = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        var ips = new HashSet<System.Net.IPAddress>(extension?.EnumerateIPAddresses() ?? []);
        var names = new HashSet<string>(extension?.EnumerateDnsNames() ?? [], StringComparer.OrdinalIgnoreCase);
        return new SubjectAlternativeNames(ips, names);
    }

    /// <summary>Firma di <paramref name="certificate"/> verificata con <paramref name="root"/> come unica radice
    /// (le date si controllano a parte: un certificato scaduto si rinnova, non si rifiuta).</summary>
    private static bool IsIssuedBy(X509Certificate2 certificate, X509Certificate2 root)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(root);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        return chain.Build(certificate)
            && chain.ChainElements.Count == 2
            && chain.ChainElements[^1].Certificate.RawDataMemory.Span.SequenceEqual(root.RawDataMemory.Span);
    }

    private X509Certificate2 LoadProtected(string fileName, string purpose, X509KeyStorageFlags flags)
    {
        var pfx = SecretFile.ReadProtected(PathOf(fileName), purpose, _protector);
        try
        {
            return CertificateFactory.LoadPfx(pfx, flags);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }

    private void WritePublicRootFiles(X509Certificate2 root)
    {
        SecretFile.WriteAllBytesAtomic(PathOf(RootCertificateFileName), root.RawData);
        SecretFile.WriteAllBytesAtomic(PathOf(RootThumbprintFileName), Encoding.ASCII.GetBytes(CertificateFactory.Sha256Thumbprint(root)));
    }

    /// <summary><c>root.cer</c> e la sua impronta sono derivati dalla CA cifrata: se mancano o non
    /// corrispondono si riscrivono (sono pubblici) con un Warning.</summary>
    private void EnsurePublicRootFiles(X509Certificate2 root)
    {
        var thumbprint = CertificateFactory.Sha256Thumbprint(root);
        var cerPath = PathOf(RootCertificateFileName);
        var shaPath = PathOf(RootThumbprintFileName);

        if (!File.Exists(cerPath) || !File.ReadAllBytes(cerPath).AsSpan().SequenceEqual(root.RawData))
        {
            SecretFile.WriteAllBytesAtomic(cerPath, root.RawData);
            TlsLog.PublicRootRewritten(_logger, RootCertificateFileName, thumbprint);
        }

        if (!File.Exists(shaPath) || !string.Equals(File.ReadAllText(shaPath).Trim(), thumbprint, StringComparison.OrdinalIgnoreCase))
        {
            SecretFile.WriteAllBytesAtomic(shaPath, Encoding.ASCII.GetBytes(thumbprint));
            TlsLog.PublicRootRewritten(_logger, RootThumbprintFileName, thumbprint);
        }
    }

    private static DateTimeOffset Utc(DateTime value) => new(value.ToUniversalTime(), TimeSpan.Zero);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _server?.Dispose();
            _root?.Dispose();
        }
    }
}

/// <summary>Politica delle ACL per la cartella dei certificati (D-31): <paramref name="RestrictAcl"/> crea la
/// cartella con l'ACL ristretta; <paramref name="EnforceAcl"/> (fuori da Development) rifiuta l'avvio se
/// cartella o <c>.dpapi</c> sono leggibili da gruppi ampi, altrimenti solo un Warning.</summary>
public sealed record CertificateAclPolicy(bool RestrictAcl, bool EnforceAcl)
{
    /// <summary>Come in produzione: cartella ristretta, avvio rifiutato con ACL aperta.</summary>
    public static CertificateAclPolicy Strict { get; } = new(RestrictAcl: true, EnforceAcl: true);
}
