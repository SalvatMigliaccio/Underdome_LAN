using System.Collections.Concurrent;
using System.Security.Principal;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Underdome.Agent.Cleanup;
using Underdome.Agent.Configuration;
using Underdome.Agent.Identity;
using Underdome.Agent.Launching;
using Underdome.Server.Tests.Support;

namespace Underdome.Agent.Tests.Support;

/// <summary>Sessioni WTS finte (piano 071): mai sessioni reali. Il logout toglie la sessione, salvo quelle in <see cref="Stuck"/>.</summary>
internal sealed class FakeWtsSessions : IWtsSessions
{
    private readonly ConcurrentDictionary<int, (string User, string Domain, WtsSessionState State)> _sessions = new();

    public ConcurrentQueue<int> Logoffs { get; } = new();

    public HashSet<int> Stuck { get; } = [];

    public int Calls { get; private set; }

    public void Add(int id, string user, WtsSessionState state, string? domain = null) =>
        _sessions[id] = (user, domain ?? Environment.MachineName, state);

    public void Remove(int id) => _sessions.TryRemove(id, out _);

    public IReadOnlyList<int> Ids => [.. _sessions.Keys.Order()];

    public IReadOnlyList<WtsSessionEntry> EnumerateSessions()
    {
        Calls++;
        return [.. _sessions.Select(p => new WtsSessionEntry(p.Key, p.Value.State)).OrderBy(e => e.SessionId)];
    }

    public (string User, string Domain)? QuerySessionUser(int sessionId)
    {
        Calls++;
        return _sessions.TryGetValue(sessionId, out var s) ? (s.User, s.Domain) : null;
    }

    public int Logoff(int sessionId)
    {
        Calls++;
        Logoffs.Enqueue(sessionId);
        if (!Stuck.Contains(sessionId))
        {
            _sessions.TryRemove(sessionId, out _);
        }

        return 0;
    }
}

/// <summary>Gruppi del cliente finti (piano 077): esito scelto dal test, chiamate registrate (SID e sessione).</summary>
internal sealed class FakeClientGroupMembership : IClientGroupMembership
{
    public Func<SecurityIdentifier, int?, ClientGroupCheck> Result { get; set; } = (_, _) => ClientGroupCheck.Allowed;

    public List<(SecurityIdentifier Sid, int? SessionId)> Calls { get; } = [];

    public ClientGroupCheck Check(SecurityIdentifier clientSid, int? sessionId)
    {
        Calls.Add((clientSid, sessionId));
        return Result(clientSid, sessionId);
    }
}

/// <summary><c>DeleteProfileW</c> finto: codici scelti dal test per tentativo, azione eseguita al successo (es. cancella la cartella).</summary>
internal sealed class FakeProfileApi : IProfileApi
{
    public List<(string Sid, string Path)> Calls { get; } = [];

    /// <summary>Codice restituito al tentativo n (1, 2, ...); predefinito 0.</summary>
    public Func<int, int> Result { get; set; } = _ => 0;

    public Action<string, string>? OnSuccess { get; set; }

    public int DeleteProfile(string sid, string profilePath)
    {
        Calls.Add((sid, profilePath));
        var result = Result(Calls.Count);
        if (result == 0)
        {
            OnSuccess?.Invoke(sid, profilePath);
        }

        return result;
    }
}

/// <summary><c>ProfileList</c> finto: sottochiavi presenti in <see cref="Keys"/> (mai il registro reale).</summary>
internal sealed class FakeProfileListReader : IProfileListReader
{
    public HashSet<string> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int Calls { get; private set; }

    public string? ReadProfileImagePath(string sid) => null;

    public int? ReadState(string sid) => null;

    public string? ReadProfilesDirectory() => null;

    public string? ReadPublic() => null;

    public bool HasProfileKey(string keyName)
    {
        Calls++;
        return Keys.Contains(keyName);
    }
}

/// <summary>Hive dell'utente finto: <see langword="null"/> = non caricato.</summary>
internal sealed class FakeUserHiveReader : IUserHiveReader
{
    public List<UserHiveValue>? Values { get; set; } = [];

    public int Calls { get; private set; }

    public IReadOnlyList<UserHiveValue>? ReadRedirectionValues(string sid)
    {
        Calls++;
        return Values;
    }
}

/// <summary>Dominio della macchina finto: ogni SID del dominio <see cref="Domain"/> e' locale.</summary>
internal sealed class FakeMachineDomain(SecurityIdentifier domain) : IMachineAccountDomain
{
    public SecurityIdentifier Domain { get; } = domain;

    public SecurityIdentifier? TryGetMachineDomain(SecurityIdentifier candidate) =>
        candidate.AccountDomainSid == Domain ? Domain : null;
}

/// <summary>Localizzatore finto che conta le chiamate (passi del 071).</summary>
internal sealed class CountingProfileLocator : IClientProfileLocator
{
    public Func<ClientProfile?> Profile { get; set; } = () => null;

    public int Calls { get; private set; }

    public ClientProfile? TryGetProfile(SecurityIdentifier sid)
    {
        Calls++;
        return Profile();
    }
}

/// <summary>
/// Passi del piano 071 con interfacce finte e orologio finto. SID del cliente <c>S-1-5-21-1-2-3-1001</c>, dominio della macchina
/// <c>S-1-5-21-1-2-3</c>. Cartelle dei test solo in <c>%TEMP%</c>.
/// </summary>
internal sealed class CleanupStepKit : IDisposable
{
    public static readonly SecurityIdentifier MachineDomain = new("S-1-5-21-1-2-3");

    public static readonly SecurityIdentifier ClientSid = new("S-1-5-21-1-2-3-1001");

    public CleanupStepKit(Action<AgentOptions>? configure = null, AgentSessionMode mode = AgentSessionMode.Wts)
    {
        Temp = new TempDirectory("cleanup-071");
        Options = AgentUnit.Options(o =>
        {
            o.SessionMode = mode;
            o.ClientUserName = "Cliente";
            o.Cleanup.StepTimeouts["LogoffClientSession"] = 60;
            o.Cleanup.StepTimeouts["DeleteClientProfile"] = 120;
            o.Cleanup.StepTimeouts["AwaitFreshClientSession"] = 300;
            configure?.Invoke(o);
        });
        Folders = new SystemFolders(Temp.Combine("ProgramData"), Temp.Combine("Windows"), Temp.Combine("Program Files"), Temp.Combine("Program Files (x86)"), Temp.Combine("Users"));
        Guard = NewGuard(Accounts);
    }

    public TempDirectory Temp { get; }

    public IOptions<AgentOptions> Options { get; }

    public SystemFolders Folders { get; }

    public TimerTimeProvider Time { get; } = new(AgentUnit.T0);

    public FakeAccounts Accounts { get; set; } = new(ClientSid);

    public FakeLogger<ClientSidGuard> GuardLogger { get; } = new();

    public ClientSidGuard Guard { get; private set; }

    public FakeWtsSessions Wts { get; } = new();

    public FakeProfileApi ProfileApi { get; } = new();

    public FakeProfileListReader ProfileList { get; } = new();

    public FakeUserHiveReader Hive { get; } = new();

    public CountingProfileLocator Locator { get; } = new();

    public CleanupRunState RunState { get; } = new();

    public FakeLogCollector Logs { get; } = new();

    /// <summary>Piano 077: gruppi del cliente finti (predefinito: ammesso).</summary>
    public FakeClientGroupMembership Groups { get; } = new();

    public void UseAccounts(SecurityIdentifier? sid) => Guard = NewGuard(new FakeAccounts(sid));

    private ClientSidGuard NewGuard(IClientAccountResolver accounts) =>
        new(accounts, new FakeMachineDomain(MachineDomain), Groups, Wts, Options, GuardLogger);

    /// <summary>Passo 2; <paramref name="runState"/>: stato della pulizia condiviso con un percorso (predefinito: <see cref="RunState"/>).</summary>
    public InspectProfileRedirectionsStep Inspect(CleanupRunState? runState = null) => new(
        Guard, Hive, Locator, new TrustedEnvironment(new Dictionary<string, string?> { ["SystemRoot"] = Folders.Windows }), Folders,
        runState ?? RunState, Options, new FakeLogger<InspectProfileRedirectionsStep>(Logs));

    public LogoffClientSessionStep Logoff() => new(Wts, Guard, Time, Options, new FakeLogger<LogoffClientSessionStep>(Logs));

    public DeleteClientProfileStep Delete() => new(Guard, Locator, ProfileList, ProfileApi, RunState, Time, Options, new FakeLogger<DeleteClientProfileStep>(Logs));

    public CleanLauncherDataStep Launchers() => new(new LauncherDataCleaner(Time, Folders, new FakeLogger<LauncherDataCleaner>(Logs)), Wts, Options,new FakeLogger<CleanLauncherDataStep>(Logs));

    public AwaitFreshClientSessionStep AwaitFresh() => new(Guard, Wts, Locator, RunState, Time, Options, new FakeLogger<AwaitFreshClientSessionStep>(Logs));

    /// <summary>I sei passi nell'ordine canonico (il primo e' un passo finto riuscito al posto della chiusura delle applicazioni).</summary>
    public ICleanupStep[] AllSteps() =>
    [
        new FakeCleanupStep(CleanupStepNames.CloseClientApplications, _ => Task.FromResult(CleanupStepResult.Success)),
        Inspect(),
        Logoff(),
        Delete(),
        Launchers(),
        AwaitFresh(),
    ];

    /// <summary>Numero totale di chiamate alle interfacce finte di sessioni, profilo, registro e hive.</summary>
    public int PlatformCalls => Wts.Calls + ProfileApi.Calls.Count + ProfileList.Calls + Hive.Calls + Locator.Calls;

    /// <summary>Fa avanzare l'orologio finto a passi di <paramref name="increment"/> finche' il compito non finisce (max 10 s reali).</summary>
    public async Task<T> DriveAsync<T>(Task<T> task, TimeSpan increment)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Passo non terminato.");
            }

            await Task.Delay(2, TestContext.Current.CancellationToken);
            Time.Advance(increment);
        }

        return await task;
    }

    public void Dispose() => Temp.Dispose();

    /// <summary>Profilo finto in <paramref name="directory"/> creato all'istante indicato.</summary>
    public static ClientProfile Profile(string directory, DateTimeOffset? created, bool temporary = false) =>
        new(directory, null, temporary, created);
}
