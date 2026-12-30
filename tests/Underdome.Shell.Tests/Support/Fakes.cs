using System.IO.Pipes;
using Underdome.Contracts.Shell;
using Underdome.Shell.Bridge;
using Underdome.Shell.Foreground;
using Underdome.Shell.Pipes;

namespace Underdome.Shell.Tests.Support;

/// <summary>Finestra finta per <see cref="FakeWindowSystem"/>.</summary>
internal sealed record FakeWindow(IntPtr Handle, int ProcessId, bool Visible);

/// <summary>Sistema di finestre finto: registra le richieste di chiusura.</summary>
internal sealed class FakeWindowSystem : IWindowSystem
{
    public List<FakeWindow> Windows { get; } = [];

    public Dictionary<int, int?> Sessions { get; } = [];

    public Queue<int?> ForegroundSequence { get; } = new();

    public List<IntPtr> Closed { get; } = [];

    public int? GetForegroundProcessId() => ForegroundSequence.Dequeue();

    public IReadOnlyList<IntPtr> EnumerateTopLevelWindows() => Windows.Select(w => w.Handle).ToList();

    public bool IsVisible(IntPtr window) => Windows.Single(w => w.Handle == window).Visible;

    public int? GetProcessId(IntPtr window) => Windows.Single(w => w.Handle == window).ProcessId;

    public int? GetSessionId(int processId) => Sessions.TryGetValue(processId, out var s) ? s : null;

    public bool RequestClose(IntPtr window)
    {
        Closed.Add(window);
        return true;
    }
}

/// <summary>Identita' del server della pipe finta.</summary>
internal sealed class FakePipeServerIdentity : IPipeServerIdentity
{
    public int? ServerProcessId { get; set; } = 4242;

    public int? Session { get; set; }

    public string? ImagePath { get; set; }

    public int? GetServerProcessId(NamedPipeClientStream pipe) => ServerProcessId;

    public int? GetSessionId(int processId) => Session;

    public string? GetImagePath(int processId) => ImagePath;
}

/// <summary>Collegamento all'agente finto: registra i messaggi inviati.</summary>
internal sealed class FakeAgentLink : IAgentLink
{
    public bool IsConnected { get; set; } = true;

    public bool SendSucceeds { get; set; } = true;

    public List<ShellMessage> Sent { get; } = [];

    public event EventHandler<ShellMessage>? MessageReceived;

    public event EventHandler<bool>? ConnectionChanged;

    public Task<bool> SendAsync(ShellMessage message, CancellationToken cancellationToken)
    {
        if (!IsConnected || !SendSucceeds)
        {
            return Task.FromResult(false);
        }

        Sent.Add(message);
        return Task.FromResult(true);
    }

    public void Raise(ShellMessage message) => MessageReceived?.Invoke(this, message);

    public void RaiseConnection(bool connected) => ConnectionChanged?.Invoke(this, connected);
}

/// <summary>Frontend finto: registra il JSON ricevuto.</summary>
internal sealed class FakeFrontendPort : IFrontendPort
{
    public List<string> Posted { get; } = [];

    public void Post(ShellMessage message) => Posted.Add(ShellMessageCodec.EncodeToString(message));
}

/// <summary>Frontend finto sicuro fra thread: tiene l'ultimo agentLinkChanged ricevuto.</summary>
internal sealed class ConcurrentFrontendPort : IFrontendPort
{
    private readonly Lock _gate = new();
    private AgentLinkChanged? _lastLink;

    public void Post(ShellMessage message)
    {
        if (message is AgentLinkChanged link)
        {
            lock (_gate)
            {
                _lastLink = link;
            }
        }
    }

    public AgentLinkChanged? LastLink()
    {
        lock (_gate)
        {
            return _lastLink;
        }
    }
}
