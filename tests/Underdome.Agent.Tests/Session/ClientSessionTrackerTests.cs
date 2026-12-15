using Microsoft.Extensions.Logging.Abstractions;
using Underdome.Agent.Configuration;
using Underdome.Agent.Session;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Session;

// Req: AG-06, SC-01 - piano 040, criterio 1.
public sealed class ClientSessionTrackerTests
{
    private sealed class FakeWts(int? console, string? user, string? domain) : IWtsApi
    {
        public int SidQueries { get; private set; }

        public int? GetActiveConsoleSessionId() => console;

        public (string User, string Domain)? QuerySessionUser(int sessionId) => user is null ? null : (user, domain ?? string.Empty);

        public string? QuerySessionUserSid(int sessionId)
        {
            SidQueries++;
            return "S-1-5-21-1-2-3-1001";
        }
    }

    private static ClientSessionTracker Tracker(IWtsApi wts, AgentSessionMode mode = AgentSessionMode.Wts) =>
        new(wts, TimeProvider.System, AgentUnit.Options(o =>
        {
            o.SessionMode = mode;
            o.ClientUserName = "Cliente";
        }), NullLogger<ClientSessionTracker>.Instance);

    [Fact]
    [Trait("Req", "AG-06")]
    public void Wts_ClientUserOnLocalMachine_IsClientSession()
    {
        var tracker = Tracker(new FakeWts(2, "cliente", Environment.MachineName));

        var session = tracker.Refresh();

        Assert.Equal(new ClientSession(2, "S-1-5-21-1-2-3-1001", "cliente"), session);
        Assert.Equal(session, tracker.Current);
    }

    [Theory]
    [Trait("Req", "AG-06")]
    [Trait("Req", "SC-01")]
    [InlineData("Admin", null)]
    [InlineData("Cliente", "ALTRODOMINIO")]
    public void Wts_OtherUserOrDomain_NoClientSession(string user, string? domain)
    {
        var tracker = Tracker(new FakeWts(2, user, domain ?? Environment.MachineName));

        Assert.Null(tracker.Refresh());
    }

    [Fact]
    [Trait("Req", "AG-06")]
    public void Wts_NoConsoleSession_Null()
    {
        Assert.Null(Tracker(new FakeWts(null, null, null)).Refresh());
        Assert.Null(Tracker(new FakeWts(1, null, null)).Refresh());
    }

    [Fact]
    [Trait("Req", "AG-06")]
    public void Wts_SameSession_SidReadOnceAndChangedRaisedOnce()
    {
        var wts = new FakeWts(2, "Cliente", Environment.MachineName);
        var tracker = Tracker(wts);
        var changes = 0;
        tracker.Changed += (_, _) => changes++;

        tracker.Refresh();
        tracker.Refresh();

        Assert.Equal(1, wts.SidQueries);
        Assert.Equal(1, changes);
    }

    [Fact]
    [Trait("Req", "AG-06")]
    public void CurrentUser_IsCurrentProcessSession()
    {
        var session = Tracker(new FakeWts(null, null, null), AgentSessionMode.CurrentUser).Refresh();

        Assert.NotNull(session);
        Assert.Equal(System.Diagnostics.Process.GetCurrentProcess().SessionId, session.SessionId);
        Assert.Equal(Environment.UserName, session.UserName);
        Assert.Equal(System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value, session.UserSid);
    }
}
