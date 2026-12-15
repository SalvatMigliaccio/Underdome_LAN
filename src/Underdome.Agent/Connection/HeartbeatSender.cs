using System.Diagnostics;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Connection;

/// <summary>App in primo piano e voce del catalogo in esecuzione per l'heartbeat (implementato da <c>Processes.ForegroundTracker</c>, piano 044).</summary>
// Req: AG-04, AG-09
internal interface IRuntimeStatusProvider
{
    string? ForegroundApp { get; }

    Guid? RunningCatalogItemId { get; }
}

/// <summary>Nessuna informazione sui processi (solo test).</summary>
internal sealed class NullRuntimeStatusProvider : IRuntimeStatusProvider
{
    public string? ForegroundApp => null;

    public Guid? RunningCatalogItemId => null;
}

/// <summary>Uso di risorse del solo processo dell'agente (mai altri processi). Interfaccia per i test.</summary>
internal interface IProcessMetrics
{
    /// <summary>Tempo di CPU totale del processo dell'agente, in tick.</summary>
    long TotalProcessorTicks { get; }

    long WorkingSetBytes { get; }

    int ProcessorCount { get; }
}

/// <summary><see cref="Process.GetCurrentProcess"/> del solo agente.</summary>
internal sealed class CurrentProcessMetrics : IProcessMetrics, IDisposable
{
    private readonly Process _process = Process.GetCurrentProcess();

    public long TotalProcessorTicks
    {
        get
        {
            _process.Refresh();
            return _process.TotalProcessorTime.Ticks;
        }
    }

    public long WorkingSetBytes
    {
        get
        {
            _process.Refresh();
            return _process.WorkingSet64;
        }
    }

    public int ProcessorCount => Environment.ProcessorCount;

    public void Dispose() => _process.Dispose();
}

/// <summary>
/// Heartbeat ogni <c>StationConfig.HeartbeatIntervalSeconds</c> (piano 037, par. 5.7): stato locale, app in primo piano,
/// CPU dell'agente in <c>decimal</c> (differenza dei tick di CPU / (tick trascorsi x processori) x 100, 2 decimali) e
/// memoria. Nessun <c>double</c> nel calcolo.
/// </summary>
// Req: AG-04, NF-03
internal sealed class HeartbeatSender : BackgroundService
{
    private readonly IServerLink _link;
    private readonly ServerDataStore _serverData;
    private readonly ILocalStateStore _state;
    private readonly IRuntimeStatusProvider _runtime;
    private readonly IProcessMetrics _metrics;
    private readonly TimeProvider _time;
    private readonly ILogger<HeartbeatSender> _logger;
    private readonly WakeSignal _online = new();
    private long _lastCpuTicks;
    private long _lastTimestamp;

    public HeartbeatSender(
        IServerLink link,
        ServerDataStore serverData,
        ILocalStateStore state,
        IRuntimeStatusProvider runtime,
        IProcessMetrics metrics,
        TimeProvider time,
        ILogger<HeartbeatSender> logger)
    {
        _link = link;
        _serverData = serverData;
        _state = state;
        _runtime = runtime;
        _metrics = metrics;
        _time = time;
        _logger = logger;
        _link.HelloCompleted += (_, _) => _online.Set();
    }

    /// <summary>Percentuale di CPU tra due misure, in <c>decimal</c> con 2 decimali, tra 0 e 100.</summary>
    public static decimal CpuPercent(long cpuTicksDelta, long elapsedTicks, int processorCount)
    {
        if (cpuTicksDelta <= 0 || elapsedTicks <= 0 || processorCount <= 0)
        {
            return 0m;
        }

        var percent = (decimal)cpuTicksDelta * 100m / ((decimal)elapsedTicks * processorCount);
        return Math.Round(Math.Min(percent, 100m), 2, MidpointRounding.AwayFromZero);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _lastCpuTicks = _metrics.TotalProcessorTicks;
        _lastTimestamp = _time.GetTimestamp();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!_link.IsOnline || _serverData.Config is null)
                {
                    await _online.WaitAsync(Timeout.InfiniteTimeSpan, _time, stoppingToken).ConfigureAwait(false);
                    continue;
                }

                var interval = TimeSpan.FromSeconds(Math.Max(1, _serverData.Config.HeartbeatIntervalSeconds));
                await Task.Delay(interval, _time, stoppingToken).ConfigureAwait(false);
                if (_link.IsOnline)
                {
                    await SendAsync(stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    internal async Task SendAsync(CancellationToken cancellationToken)
    {
        var cpuTicks = _metrics.TotalProcessorTicks;
        var timestamp = _time.GetTimestamp();
        var elapsed = _time.GetElapsedTime(_lastTimestamp, timestamp).Ticks;
        var cpu = CpuPercent(cpuTicks - _lastCpuTicks, elapsed, _metrics.ProcessorCount);
        _lastCpuTicks = cpuTicks;
        _lastTimestamp = timestamp;

        var state = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
        var status = new StationStatus(state.State, _runtime.ForegroundApp, _runtime.RunningCatalogItemId, cpu, _metrics.WorkingSetBytes);
        try
        {
            await _link.SendHeartbeatAsync(status, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ServerOfflineException or HubException or InvalidOperationException or IOException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            var kind = ex.GetType().Name;
            AgentLog.HeartbeatFailed(_logger, kind);
        }
    }
}
