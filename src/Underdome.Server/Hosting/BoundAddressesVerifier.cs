using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Underdome.Server.Hosting;

/// <summary>
/// Seconda linea di difesa (piano 007, par. 5.2): dopo l'avvio controlla gli indirizzi realmente
/// aperti; se uno non e' HTTPS registra un Critical e ferma l'host con codice di uscita 3.
/// Con <c>TestServer</c> (nessun indirizzo) non fa nulla.
/// </summary>
// Req: SC-13, D-24
public sealed class BoundAddressesVerifier : IHostedLifecycleService
{
    private readonly IServer _server;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly HostExitState _exitState;
    private readonly ILogger<BoundAddressesVerifier> _logger;

    public BoundAddressesVerifier(
        IServer server,
        IHostApplicationLifetime lifetime,
        HostExitState exitState,
        ILogger<BoundAddressesVerifier> logger)
    {
        _server = server;
        _lifetime = lifetime;
        _exitState = exitState;
        _logger = logger;
    }

    public Task StartedAsync(CancellationToken cancellationToken)
    {
        var addresses = _server.Features.Get<IServerAddressesFeature>()?.Addresses;
        if (addresses is null || addresses.Count == 0)
        {
            return Task.CompletedTask;
        }

        var insecure = addresses.Where(a => !TransportSecurityRules.IsHttps(a)).ToList();
        if (insecure.Count > 0)
        {
            HostingLog.InsecureAddressBound(_logger, insecure);
            _exitState.Fail(HostExitCodes.InvalidConfiguration);
            _lifetime.StopApplication();
        }

        return Task.CompletedTask;
    }

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
