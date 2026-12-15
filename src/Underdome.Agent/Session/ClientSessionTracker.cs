using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Interop;

namespace Underdome.Agent.Session;

/// <summary>Sessione Windows del cliente (piano 040, par. 5.1).</summary>
// Req: AG-06, SC-01
internal sealed record ClientSession(int SessionId, string UserSid, string UserName);

/// <summary>Sessione del cliente vista dall'agente: <see cref="Current"/> e cambi.</summary>
internal interface IClientSessionTracker
{
    ClientSession? Current { get; }

    event EventHandler<ClientSession?>? Changed;

    /// <summary>Rilegge subito la sessione (es. prima di riavviare la shell, per non farlo durante un logout).</summary>
    ClientSession? Refresh();
}

/// <summary>Accesso alle sessioni WTS (finto nei test).</summary>
// Req: AG-12
internal interface IWtsApi
{
    int? GetActiveConsoleSessionId();

    (string User, string Domain)? QuerySessionUser(int sessionId);

    string? QuerySessionUserSid(int sessionId);
}

/// <summary>Implementazione con le API WTS di Windows (servono i privilegi di SYSTEM per il token).</summary>
internal sealed class WindowsWtsApi : IWtsApi
{
    public int? GetActiveConsoleSessionId() => NativeSessions.GetActiveConsoleSessionId();

    public (string User, string Domain)? QuerySessionUser(int sessionId) => NativeSessions.QuerySessionUser(sessionId);

    public string? QuerySessionUserSid(int sessionId) => NativeSessions.QuerySessionUserSid(sessionId);
}

/// <summary>
/// Riconosce la sessione del cliente (piano 040, par. 5.1):
/// <list type="bullet">
/// <item><c>Wts</c>: ogni <c>Agent:Session:PollIntervalMilliseconds</c> legge la sessione della console e il suo utente; e'
///   la sessione del cliente solo se l'utente e' <c>Agent:ClientUserName</c> sul computer locale (dominio = nome del computer).
///   Un amministratore alla console non e' il cliente: niente shell.</item>
/// <item><c>CurrentUser</c> (sviluppo): la sessione del processo dell'agente e l'utente corrente.</item>
/// </list>
/// </summary>
// Req: AG-06, SC-01, NF-03
internal sealed class ClientSessionTracker : BackgroundService, IClientSessionTracker
{
    private readonly IWtsApi _wts;
    private readonly TimeProvider _time;
    private readonly AgentOptions _options;
    private readonly ILogger<ClientSessionTracker> _logger;
    private readonly Lock _lock = new();
    private ClientSession? _current;

    public ClientSessionTracker(IWtsApi wts, TimeProvider time, IOptions<AgentOptions> options, ILogger<ClientSessionTracker> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _wts = wts;
        _time = time;
        _options = options.Value;
        _logger = logger;
    }

    public event EventHandler<ClientSession?>? Changed;

    public ClientSession? Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    public ClientSession? Refresh()
    {
        var session = _options.SessionMode == AgentSessionMode.CurrentUser ? ReadCurrentUser() : ReadWts();
        ClientSession? previous;
        lock (_lock)
        {
            previous = _current;
            _current = session;
        }

        if (previous != session)
        {
            AgentLog.ClientSessionChanged(_logger, session?.SessionId, session?.UserName);
            Changed?.Invoke(this, session);
        }

        return session;
    }

    /// <summary>Lettura in modalita' <c>Wts</c>: solo l'utente cliente configurato sul computer locale.</summary>
    internal ClientSession? ReadWts()
    {
        if (_wts.GetActiveConsoleSessionId() is not { } sessionId || _wts.QuerySessionUser(sessionId) is not { } user)
        {
            return null;
        }

        if (!string.Equals(user.User, _options.ClientUserName, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(user.Domain, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        lock (_lock)
        {
            if (_current is { } known && known.SessionId == sessionId && string.Equals(known.UserName, user.User, StringComparison.OrdinalIgnoreCase))
            {
                return known;
            }
        }

        var sid = _wts.QuerySessionUserSid(sessionId);
        return sid is null ? null : new ClientSession(sessionId, sid, user.User);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Refresh();
        if (_options.SessionMode == AgentSessionMode.CurrentUser)
        {
            return;
        }

        var interval = TimeSpan.FromMilliseconds(_options.Session.PollIntervalMilliseconds);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(interval, _time, stoppingToken).ConfigureAwait(false);
                Refresh();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Arresto del servizio.
        }
    }

    private static ClientSession? ReadCurrentUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        return identity.User is { } sid ? new ClientSession(process.SessionId, sid.Value, Environment.UserName) : null;
    }
}
