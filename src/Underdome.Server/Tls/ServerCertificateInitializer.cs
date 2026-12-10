using Microsoft.Extensions.Options;
using Underdome.Server.Hosting;

namespace Underdome.Server.Tls;

/// <summary>
/// Carica o genera i certificati in <c>StartingAsync</c> (piano 008, par. 5.2): dopo la validazione delle
/// opzioni e la creazione della cartella dei dati, prima che Kestrel apra la porta. Se i file non sono
/// utilizzabili il server non parte (D-30): log Critical con un EventId proprio (1034 file non utilizzabili,
/// 1037 ACL troppo aperta, 1039 CA con vincoli diversi), codice 3 in <see cref="HostExitState"/> e
/// <see cref="StartupAbortedException"/>. Mai 1002: non e' un errore di configurazione.
/// </summary>
// Req: SC-13, D-24, D-30, D-31, D-32
internal sealed class ServerCertificateInitializer : IHostedLifecycleService
{
    private readonly IOptions<TlsOptions> _options;
    private readonly ServerCertificateProvider _provider;
    private readonly HostExitState _exitState;
    private readonly ILogger<ServerCertificateInitializer> _logger;

    public ServerCertificateInitializer(
        IOptions<TlsOptions> options,
        ServerCertificateProvider provider,
        HostExitState exitState,
        ILogger<ServerCertificateInitializer> logger)
    {
        _options = options;
        _provider = provider;
        _exitState = exitState;
        _logger = logger;
    }

    public Task StartingAsync(CancellationToken cancellationToken)
    {
        if (_options.Value.Mode != TlsMode.SelfSigned)
        {
            return Task.CompletedTask;
        }

        try
        {
            _ = _provider.GetServerCertificate();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Solo il tipo e il messaggio: nessuna eccezione con dati dei PFX nei log.
            var reason = ex is TlsCertificateException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
            var problem = (ex as TlsCertificateException)?.Problem ?? TlsCertificateProblem.Unusable;
            switch (problem)
            {
                case TlsCertificateProblem.AclTooOpen:
                    var paths = ex.Data[ServerCertificateProvider.OpenPathsKey] as IReadOnlyList<string> ?? [_provider.CertificateDirectory];
                    TlsLog.CertificateAclRejected(_logger, paths);
                    break;
                case TlsCertificateProblem.RootConstraintsMismatch:
                    TlsLog.RootConstraintsMismatch(_logger, _provider.CertificateDirectory, reason);
                    break;
                default:
                    TlsLog.CertificatesUnusable(_logger, _provider.CertificateDirectory, reason);
                    break;
            }

            _exitState.Fail(HostExitCodes.InvalidConfiguration);
            throw new StartupAbortedException($"SC-13: certificati TLS non utilizzabili ({problem})");
        }

        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
