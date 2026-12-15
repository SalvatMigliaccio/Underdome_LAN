using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;

namespace Underdome.Agent.Tls;

/// <summary>
/// Fiducia verso il server della postazione registrata (piano 036, par. 5.6): crea una volta il
/// <see cref="ServerCertificateValidator"/> dalla configurazione, verificando l'impronta della CA (errore = codice 3).
/// </summary>
// Req: SC-13
internal sealed class ServerTrust : IDisposable
{
    private readonly AgentOptions _options;
    private readonly IHostEnvironment _environment;
    private ServerCertificateValidator? _validator;

    public ServerTrust(IOptions<AgentOptions> options, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _environment = environment;
    }

    /// <summary>Indirizzo del server, o <see langword="null"/> se la postazione non e' registrata.</summary>
    public Uri? ServerUri =>
        _options.IsEnrolled && AgentOptionsValidator.IsValidServerUrl(_options.Server.Url, out var uri) ? uri : null;

    /// <summary>Vero se si accetta il certificato di sviluppo (solo Development, loopback, senza CA).</summary>
    public bool UsesDevelopmentCertificate =>
        _options.Tls.TrustDevelopmentCertificate && _environment.IsDevelopment() && string.IsNullOrWhiteSpace(_options.Server.CaCertificateFile);

    /// <summary>Il validatore (dopo <see cref="Initialize"/>).</summary>
    public ServerCertificateValidator Validator =>
        _validator ?? throw new InvalidOperationException("ServerTrust non inizializzato.");

    /// <summary>Carica la CA e ne verifica l'impronta. Lancia <see cref="CaFingerprintMismatchException"/>, <see cref="IOException"/>
    /// o <see cref="System.Security.Cryptography.CryptographicException"/>.</summary>
    public void Initialize()
    {
        if (_validator is not null)
        {
            return;
        }

        var uri = ServerUri ?? throw new InvalidOperationException("Postazione non registrata.");
        _validator = ServerCertificateValidator.Create(
            uri,
            string.IsNullOrWhiteSpace(_options.Server.CaCertificateFile) ? null : _options.Server.ExpandedCaCertificateFile,
            _options.Server.CaSha256,
            UsesDevelopmentCertificate);
    }

    public void Dispose() => _validator?.Dispose();
}
