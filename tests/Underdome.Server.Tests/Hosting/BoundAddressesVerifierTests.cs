using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Server.Hosting;

namespace Underdome.Server.Tests.Hosting;

// Req: SC-13 - seconda linea di difesa sugli indirizzi realmente aperti (piano 007, par. 5.2).
public sealed class BoundAddressesVerifierTests
{
    [Theory]
    [InlineData(new[] { "http://127.0.0.1:5000" }, true)]
    [InlineData(new[] { "https://127.0.0.1:5443", "http://[::1]:5000" }, true)]
    [InlineData(new[] { "https://0.0.0.0:5443" }, false)]
    [InlineData(new[] { "HTTPS://localhost:5443" }, false)]
    [InlineData(new string[0], false)]
    [Trait("Req", "SC-13")]
    public async Task StartedAsync_Addresses_StopsOnlyWhenNotHttps(string[] addresses, bool expectStop)
    {
        var logs = new FakeLogCollector();
        var lifetime = new FakeLifetime();
        var exitState = new HostExitState();
        var verifier = new BoundAddressesVerifier(new FakeServer(addresses), lifetime, exitState, new FakeLogger<BoundAddressesVerifier>(logs));

        await verifier.StartedAsync(TestContext.Current.CancellationToken);

        Assert.Equal(expectStop, lifetime.StopRequested);
        Assert.Equal(expectStop ? HostExitCodes.InvalidConfiguration : HostExitCodes.Success, exitState.ExitCode);
        Assert.Equal(expectStop, logs.GetSnapshot().Any(r => r.Id.Id == 1003 && r.Level == LogLevel.Critical));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task StartedAsync_NoAddressesFeature_DoesNothing()
    {
        var lifetime = new FakeLifetime();
        var verifier = new BoundAddressesVerifier(new FakeServer(null), lifetime, new HostExitState(), new FakeLogger<BoundAddressesVerifier>());

        await verifier.StartedAsync(TestContext.Current.CancellationToken);

        Assert.False(lifetime.StopRequested);
    }

    private sealed class FakeServer : IServer
    {
        public FakeServer(string[]? addresses)
        {
            if (addresses is not null)
            {
                var feature = new ServerAddressesFeature();
                foreach (var a in addresses)
                {
                    feature.Addresses.Add(a);
                }

                Features.Set<IServerAddressesFeature>(feature);
            }
        }

        public IFeatureCollection Features { get; } = new FeatureCollection();

        public void Dispose()
        {
        }

        public Task StartAsync<TContext>(IHttpApplication<TContext> application, CancellationToken cancellationToken)
            where TContext : notnull
            => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeLifetime : IHostApplicationLifetime
    {
        public bool StopRequested { get; private set; }

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => StopRequested = true;
    }
}
