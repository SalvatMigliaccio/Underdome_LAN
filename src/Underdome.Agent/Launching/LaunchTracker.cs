using Microsoft.Extensions.Options;
using Underdome.Agent.Catalog;
using Underdome.Agent.Configuration;
using Underdome.Agent.Processes;
using Underdome.Agent.Shell;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Shell;

namespace Underdome.Agent.Launching;

/// <summary>
/// Avanzamento dell'avvio di una voce verso la shell (piano 044, par. 5.1 punto 6): <c>Requested</c>, <c>ProcessStarted</c>,
/// <c>LauncherDetected</c> (compare un processo del launcher della voce, <c>Agent:Launch:LauncherProcessNames</c>),
/// <c>GameDetected</c> (il monitor riconosce la voce), <c>TimedOut</c> dopo <c>Agent:Launch:TimeoutSeconds</c>, <c>Failed</c>.
/// Il riconoscimento dei processi resta attivo dopo <c>TimedOut</c>: il tempo parte comunque quando compare il gioco.
/// </summary>
// Req: AG-07, FE-04
internal sealed class LaunchTracker : IDisposable
{
    private readonly IShellNotifier _notifier;
    private readonly RunningProcessView _view;
    private readonly TimeProvider _time;
    private readonly TimeSpan _timeout;
    private readonly Dictionary<CatalogLauncher, HashSet<string>> _launcherNames = [];
    private readonly Dictionary<Guid, Pending> _pending = [];
    private readonly Lock _lock = new();

    public LaunchTracker(IShellNotifier notifier, RunningProcessView view, TimeProvider time, IOptions<AgentOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _notifier = notifier;
        _view = view;
        _time = time;
        var launch = options.Value.Launch;
        _timeout = TimeSpan.FromSeconds(launch.TimeoutSeconds);
        foreach (var (key, names) in launch.LauncherProcessNames)
        {
            if (Enum.TryParse<CatalogLauncher>(key, ignoreCase: true, out var launcher))
            {
                _launcherNames[launcher] = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            }
        }

        _view.Updated += OnScan;
    }

    /// <summary>Avvii in attesa del gioco (test).</summary>
    public int PendingCount
    {
        get
        {
            lock (_lock)
            {
                return _pending.Count;
            }
        }
    }

    public void Requested(CachedCatalogItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Send(item.Item.Id, LaunchStep.Requested, null);
    }

    public void ProcessStarted(CachedCatalogItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (_lock)
        {
            _pending[item.Item.Id] = new Pending(item.Item.Launcher, _time.GetTimestamp());
        }

        Send(item.Item.Id, LaunchStep.ProcessStarted, null);
    }

    public void Failed(Guid catalogItemId, string errorCode)
    {
        lock (_lock)
        {
            _pending.Remove(catalogItemId);
        }

        Send(catalogItemId, LaunchStep.Failed, errorCode);
    }

    public void Dispose() => _view.Updated -= OnScan;

    /// <summary>Dopo ogni giro del monitor: launcher comparso, gioco riconosciuto o tempo scaduto.</summary>
    internal void OnScan(object? sender, RunningProcessSnapshot snapshot)
    {
        var messages = new List<(Guid Id, LaunchStep Step)>();
        lock (_lock)
        {
            if (_pending.Count == 0)
            {
                return;
            }

            var now = _time.GetTimestamp();
            foreach (var (id, pending) in _pending.ToList())
            {
                if (snapshot.Running.Any(r => r.Item.Item.Id == id))
                {
                    messages.Add((id, LaunchStep.GameDetected));
                    _pending.Remove(id);
                    continue;
                }

                if (!pending.LauncherDetected
                    && _launcherNames.TryGetValue(pending.Launcher, out var names)
                    && snapshot.Processes.Values.Any(p => names.Contains(p.ImageName)))
                {
                    pending.LauncherDetected = true;
                    messages.Add((id, LaunchStep.LauncherDetected));
                }

                if (_time.GetElapsedTime(pending.StartedAt, now) >= _timeout)
                {
                    messages.Add((id, LaunchStep.TimedOut));
                    _pending.Remove(id);
                }
            }
        }

        foreach (var (id, step) in messages)
        {
            Send(id, step, null);
        }
    }

    private void Send(Guid catalogItemId, LaunchStep step, string? errorCode) =>
        _notifier.Send(new LaunchProgress(catalogItemId, step, errorCode));

    private sealed class Pending(CatalogLauncher launcher, long startedAt)
    {
        public CatalogLauncher Launcher { get; } = launcher;

        public long StartedAt { get; } = startedAt;

        public bool LauncherDetected { get; set; }
    }
}
