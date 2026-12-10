using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Tls;

/// <summary>
/// Ogni 24 ore controlla la scadenza del certificato del server (piano 008, par. 5.2): se scade entro
/// <see cref="TlsOptions.RenewBeforeDays"/> registra un Warning e un avviso <see cref="AlertType.CertificateExpiring"/>
/// per il pannello. Il rinnovo avviene al riavvio successivo del servizio. Avvisa anche quando alla CA
/// restano meno di <see cref="TlsOptions.RootExpiryWarningDays"/> giorni (la CA non si rinnova da sola).
/// </summary>
// Req: D-24, SC-13
public sealed class CertificateExpiryMonitor : BackgroundService
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    private readonly IOptions<TlsOptions> _options;
    private readonly ServerCertificateProvider _provider;
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;
    private readonly ILogger<CertificateExpiryMonitor> _logger;

    public CertificateExpiryMonitor(
        IOptions<TlsOptions> options,
        ServerCertificateProvider provider,
        IServiceScopeFactory scopes,
        TimeProvider time,
        ILogger<CertificateExpiryMonitor> logger)
    {
        _options = options;
        _provider = provider;
        _scopes = scopes;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.Value.Mode != TlsMode.SelfSigned)
        {
            return;
        }

        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            await CheckAsync(stoppingToken).ConfigureAwait(false);
            try
            {
                await Task.Delay(CheckInterval, _time, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Un controllo. Vero se ha registrato almeno un avviso: certificato del server in scadenza entro
    /// <see cref="TlsOptions.RenewBeforeDays"/> (solo se un rinnovo al riavvio lo allungherebbe) oppure CA in
    /// scadenza entro <see cref="TlsOptions.RootExpiryWarningDays"/>. Gli errori si registrano e non fermano il server.</summary>
    // Req: D-24, SC-13 - correzione 4 della revisione del piano 008.
    public async Task<bool> CheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            var options = _options.Value;
            var now = _time.GetUtcNow();
            var server = _provider.GetServerCertificate();
            var root = _provider.GetRootCertificate();
            var serverNotAfter = Utc(server.NotAfter);
            var rootNotAfter = Utc(root.NotAfter);
            var raised = false;

            // Un certificato gia' limitato alla scadenza della CA non si rinnova riavviando: lo copre l'avviso della CA.
            if (serverNotAfter < rootNotAfter && serverNotAfter - now <= TimeSpan.FromDays(options.RenewBeforeDays))
            {
                TlsLog.ServerCertificateExpiring(_logger, serverNotAfter, options.RenewBeforeDays);
                await RaiseAsync("server", server, serverNotAfter, cancellationToken).ConfigureAwait(false);
                raised = true;
            }

            if (rootNotAfter - now <= TimeSpan.FromDays(options.RootExpiryWarningDays))
            {
                TlsLog.RootExpiring(_logger, rootNotAfter, options.RootExpiryWarningDays);
                await RaiseAsync("root", root, rootNotAfter, cancellationToken).ConfigureAwait(false);
                raised = true;
            }

            return raised;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Il controllo e' accessorio: un errore non deve fermare il server.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            TlsLog.ExpiryCheckFailed(_logger, ex);
            return false;
        }
    }

    private async Task RaiseAsync(string certificate, X509Certificate2 value, DateTimeOffset notAfter, CancellationToken cancellationToken)
    {
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            if (scope.ServiceProvider.GetService<IAlertWriter>() is { } alerts)
            {
                await alerts.RaiseAsync(
                    AlertType.CertificateExpiring,
                    details: new { Certificate = certificate, NotAfter = notAfter, Thumbprint = CertificateFactory.Sha256Thumbprint(value) },
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static DateTimeOffset Utc(DateTime value) => new(value.ToUniversalTime(), TimeSpan.Zero);
}
