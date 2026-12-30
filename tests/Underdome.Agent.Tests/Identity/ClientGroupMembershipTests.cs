using System.Security.Principal;
using Underdome.Agent.Identity;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Identity;

// Req: SC-01, SC-07 - piano 077, par. 5.2, criterio 4: gruppi dell'utente cliente da gruppi locali e token della sessione.
// Mai account, gruppi o token reali: lettori e traduttore finti.
public sealed class ClientGroupMembershipTests
{
    private static readonly SecurityIdentifier Client = new("S-1-5-21-1-2-3-1001");
    private static readonly SecurityIdentifier Users = new("S-1-5-32-545");
    private static readonly SecurityIdentifier Administrators = new("S-1-5-32-544");
    private static readonly SecurityIdentifier Clients = new("S-1-5-21-1-2-3-1010");
    private static readonly SecurityIdentifier Maintainers = new("S-1-5-21-1-2-3-1011");

    private sealed class FakeLocalGroups : ILocalGroupReader
    {
        public IReadOnlyList<string>? Names { get; set; } = ["Users", "UnderdomeClients"];

        public List<string> Requested { get; } = [];

        public IReadOnlyList<string>? GetLocalGroupNames(string userName)
        {
            Requested.Add(userName);
            return Names;
        }
    }

    private sealed class FakeTokens : ITokenGroupReader
    {
        public (SecurityIdentifier User, IReadOnlyList<SecurityIdentifier> Groups)? Token { get; set; }

        public List<int> Requested { get; } = [];

        public (SecurityIdentifier User, IReadOnlyList<SecurityIdentifier> Groups)? GetSessionTokenGroups(int sessionId)
        {
            Requested.Add(sessionId);
            return Token;
        }
    }

    private sealed class FakeTranslator : IGroupNameTranslator
    {
        public Dictionary<string, SecurityIdentifier> Map { get; } = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Users"] = Users,
            ["Utenti"] = Users,
            ["Administrators"] = Administrators,
            ["Administratori"] = Administrators,
            ["UnderdomeClients"] = Clients,
            ["UnderdomeMaintainers"] = Maintainers,
        };

        public SecurityIdentifier? Translate(string groupName) => Map.GetValueOrDefault(groupName);
    }

    private static (ClientGroupMembership Membership, FakeLocalGroups Local, FakeTokens Tokens, FakeTranslator Translator) Create()
    {
        var local = new FakeLocalGroups();
        var tokens = new FakeTokens();
        var translator = new FakeTranslator();
        var options = AgentUnit.Options(o =>
        {
            o.SessionMode = Underdome.Agent.Configuration.AgentSessionMode.Wts;
            o.ClientUserName = " Cliente ";
            o.ClientGroups.Required = "UnderdomeClients";
            o.ClientGroups.Forbidden.Add("UnderdomeMaintainers");
        });
        return (new ClientGroupMembership(options, local, tokens, translator), local, tokens, translator);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Check_UsersAndClients_Allowed_ByUserName()
    {
        var (membership, local, tokens, _) = Create();

        Assert.Equal(ClientGroupCheck.Allowed, membership.Check(Client, null));
        Assert.Equal(["Cliente"], local.Requested);
        Assert.Empty(tokens.Requested);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Check_AlsoMaintainers_ForbiddenGroup()
    {
        var (membership, local, _, _) = Create();
        local.Names = ["Users", "UnderdomeClients", "UnderdomeMaintainers"];

        Assert.Equal(ClientGroupCheck.ForbiddenGroup, membership.Check(Client, null));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Check_OnlyUsers_NotInRequiredGroup()
    {
        var (membership, local, _, _) = Create();
        local.Names = ["Users"];

        Assert.Equal(ClientGroupCheck.NotInRequiredGroup, membership.Check(Client, null));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Check_RequiredGroupDoesNotExist_NotInRequiredGroup()
    {
        // Prima del lockdown 072: UnderdomeClients non esiste ancora (Q130 = A).
        var (membership, local, _, translator) = Create();
        local.Names = ["Users"];
        translator.Map.Remove("UnderdomeClients");

        Assert.Equal(ClientGroupCheck.NotInRequiredGroup, membership.Check(Client, null));
    }

    [Theory]
    [Trait("Req", "SC-01")]
    [InlineData("Administrators")]
    [InlineData("Administratori")]
    public void Check_LocalAdministrators_ByLocalizedName_Administrator(string name)
    {
        var (membership, local, _, _) = Create();
        local.Names = ["Users", "UnderdomeClients", name];

        Assert.Equal(ClientGroupCheck.Administrator, membership.Check(Client, null));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Check_TokenWithDenyOnlyAdministrators_CleanLocalGroups_Administrator()
    {
        // Token filtrato da UAC: Administrators presente solo come deny-only; il lettore restituisce ogni gruppo, qualunque attributo.
        var (membership, _, tokens, _) = Create();
        tokens.Token = (Client, [Users, Clients, Administrators]);

        Assert.Equal(ClientGroupCheck.Administrator, membership.Check(Client, 5));
        Assert.Equal([5], tokens.Requested);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Check_TokenWithMaintainers_ForbiddenGroup()
    {
        var (membership, _, tokens, _) = Create();
        tokens.Token = (Client, [Users, Clients, Maintainers]);

        Assert.Equal(ClientGroupCheck.ForbiddenGroup, membership.Check(Client, 5));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Check_CleanToken_Allowed()
    {
        var (membership, _, tokens, _) = Create();
        tokens.Token = (Client, [Users, Clients]);

        Assert.Equal(ClientGroupCheck.Allowed, membership.Check(Client, 5));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Check_LocalGroupsApiError_Unknown()
    {
        var (membership, local, _, _) = Create();
        local.Names = null;

        Assert.Equal(ClientGroupCheck.Unknown, membership.Check(Client, null));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Check_LocalGroupsApiError_ButAdministratorInToken_Administrator()
    {
        var (membership, local, tokens, _) = Create();
        local.Names = null;
        tokens.Token = (Client, [Administrators]);

        Assert.Equal(ClientGroupCheck.Administrator, membership.Check(Client, 5));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Check_TokenUnreadableOrOfAnotherUser_Unknown()
    {
        var (membership, _, tokens, _) = Create();
        tokens.Token = null;
        Assert.Equal(ClientGroupCheck.Unknown, membership.Check(Client, 5));

        tokens.Token = (new SecurityIdentifier("S-1-5-21-1-2-3-1002"), [Users, Clients]);
        Assert.Equal(ClientGroupCheck.Unknown, membership.Check(Client, 5));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Check_UntranslatableLocalGroup_Unknown()
    {
        var (membership, local, _, _) = Create();
        local.Names = ["Users", "UnderdomeClients", "GruppoSconosciuto"];

        Assert.Equal(ClientGroupCheck.Unknown, membership.Check(Client, null));
    }

    [Theory]
    [Trait("Req", "SC-01")]
    [InlineData(ClientGroupCheckValue.Administrator, ClientGroupCheckValue.ForbiddenGroup, ClientGroupCheckValue.Administrator)]
    [InlineData(ClientGroupCheckValue.ForbiddenGroup, ClientGroupCheckValue.Unknown, ClientGroupCheckValue.ForbiddenGroup)]
    [InlineData(ClientGroupCheckValue.NotInRequiredGroup, ClientGroupCheckValue.Unknown, ClientGroupCheckValue.Unknown)]
    [InlineData(ClientGroupCheckValue.Allowed, ClientGroupCheckValue.NotInRequiredGroup, ClientGroupCheckValue.NotInRequiredGroup)]
    [InlineData(ClientGroupCheckValue.Allowed, ClientGroupCheckValue.Allowed, ClientGroupCheckValue.Allowed)]
    public void Worst_FollowsPlanPriority(int a, int b, int expected)
    {
        Assert.Equal((ClientGroupCheck)expected, ClientGroupChecks.Worst((ClientGroupCheck)a, (ClientGroupCheck)b));
        Assert.Equal((ClientGroupCheck)expected, ClientGroupChecks.Worst((ClientGroupCheck)b, (ClientGroupCheck)a));
    }

    [Fact]
    [Trait("Req", "Q70")]
    public void CurrentUser_AlwaysAllowed()
    {
        Assert.Equal(ClientGroupCheck.Allowed, new AllowAllClientGroupMembership().Check(Client, 1));
    }

    /// <summary>Valori di <see cref="ClientGroupCheck"/> per le teorie (il tipo e' interno).</summary>
    public static class ClientGroupCheckValue
    {
        public const int Allowed = 0;
        public const int Administrator = 1;
        public const int ForbiddenGroup = 2;
        public const int NotInRequiredGroup = 3;
        public const int Unknown = 4;
    }
}
