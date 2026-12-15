using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Catalog;

/// <summary>Perché si ricontrollano le voci installate.</summary>
internal enum InstalledScanReason
{
    Startup,
    CatalogSynced,
    Interval,
    Hello,
}

/// <summary>
/// Rilevamento periodico delle voci installate (piano 039, par. 5.3): all'avvio, dopo ogni sincronizzazione del catalogo e
/// ogni <c>Agent:Installed:ScanIntervalMinutes</c>; <c>ReportInstalled</c> quando l'elenco cambia e dopo ogni <c>Hello</c>.
/// Solo le voci del catalogo, mai una scansione per scoprire giochi nuovi (D-33).
/// </summary>
// Req: FE-10, AG-04, D-33, NF-03
internal sealed class InstalledScanner : BackgroundService
{
    private readonly ICatalogStore _store;
    private readonly InstalledDetector _detector;
    private readonly IServerLink _link;
    private readonly IAgentClock _clock;
    private readonly TimeProvider _time;
    private readonly AgentOptions _options;
    private readonly ILogger<InstalledScanner> _logger;
    private readonly Channel<InstalledScanReason> _requests = Channel.CreateUnbounded<InstalledScanReason>();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _reportPending;

    public InstalledScanner(
        ICatalogStore store,
        InstalledDetector detector,
        IServerLink link,
        IAgentClock clock,
        TimeProvider time,
        IOptions<AgentOptions> options,
        ILogger<InstalledScanner> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _store = store;
        _detector = detector;
        _link = link;
        _clock = clock;
        _time = time;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Numero di <c>ReportInstalled</c> inviati (diagnostica e test).</summary>
    public int ReportCount { get; private set; }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _store.CatalogUpdated += OnCatalogUpdated;
        _link.HelloCompleted += OnHelloCompleted;
        return base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _store.CatalogUpdated -= OnCatalogUpdated;
        _link.HelloCompleted -= OnHelloCompleted;
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    public override void Dispose()
    {
        _gate.Dispose();
        base.Dispose();
    }

    /// <summary>Un controllo completo e, se serve, l'invio al server.</summary>
    public async Task ScanAsync(InstalledScanReason reason, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _store.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            var items = _store.Items;
            var result = new Dictionary<Guid, bool>(items.Count);
            foreach (var item in items)
            {
                var check = _detector.Evaluate(item.Item, item.Matchers);
                result[item.Item.Id] = check.IsInstalled;
                if (check.Basis == InstalledBasis.LauncherOnly)
                {
                    // Verifica parziale (Q66): con soli nomi di file si sa solo che il launcher c'è.
                    AgentLog.InstalledNotVerifiable(_logger, item.Item.Id, check.IsInstalled);
                }
            }

            var changed = await _store.SetInstalledAsync(result, _clock.UtcNow, cancellationToken).ConfigureAwait(false);
            if (changed || reason == InstalledScanReason.Hello || _reportPending)
            {
                await ReportAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            _requests.Writer.TryWrite(InstalledScanReason.Startup);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(_options.Installed.ScanIntervalMinutes), _time);
            var tick = TickAsync(timer, stoppingToken);
            await foreach (var reason in _requests.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await ScanAsync(reason, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
                {
                    AgentLog.InstalledScanFailed(_logger, ex.GetType().Name);
                }
            }

            await tick.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Arresto del servizio.
        }
    }

    private async Task TickAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                _requests.Writer.TryWrite(InstalledScanReason.Interval);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Arresto del servizio.
        }
    }

    private async Task ReportAsync(CancellationToken cancellationToken)
    {
        if (!_link.IsOnline)
        {
            _reportPending = true;
            return;
        }

        var items = _store.Items.Select(i => new InstalledItem(i.Item.Id, i.IsInstalled)).ToList();
        try
        {
            await _link.ReportInstalledAsync(new InstalledItems(items), cancellationToken).ConfigureAwait(false);
            _reportPending = false;
            ReportCount++;
            var installed = items.Count(i => i.IsInstalled);
            AgentLog.InstalledReported(_logger, items.Count, installed);
        }
        catch (Exception ex) when (ex is ServerOfflineException or InvalidOperationException or IOException
            or Microsoft.AspNetCore.SignalR.HubException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            _reportPending = true;
            AgentLog.InstalledReportFailed(_logger, ex.GetType().Name);
        }
    }

    private void OnCatalogUpdated(object? sender, CatalogChangeKind kind)
    {
        if (kind == CatalogChangeKind.Synced)
        {
            _requests.Writer.TryWrite(InstalledScanReason.CatalogSynced);
        }
    }

    private void OnHelloCompleted(object? sender, HelloResponse response) => _requests.Writer.TryWrite(InstalledScanReason.Hello);
}
