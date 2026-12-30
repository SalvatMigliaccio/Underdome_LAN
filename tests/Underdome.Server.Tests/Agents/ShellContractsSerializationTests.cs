using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;

namespace Underdome.Server.Tests.Agents;

// Req: AG-07, NF-09, AG-02, NF-04 - protocollo della pipe shell↔agente (piano 034, par. 5.1; criteri 1-4; piano 066, criterio 1).
// Le fixture d'oro in tests/fixtures/shell-protocol/ sono il formato di riferimento anche per agente (041),
// shell (042) e frontend (043): se il JSON cambia il test fallisce. Per rigenerarle di proposito:
// UNDERDOME_UPDATE_FIXTURES=1 dotnet test --filter ShellContractsSerializationTests
public sealed class ShellContractsSerializationTests
{
    private static readonly JsonSerializerOptions PipeOptions = new(JsonSerializerDefaults.Web);

    private static readonly Guid RequestId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ItemId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid SessionId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OperationId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset At = new(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);

    private static readonly SessionTick Tick = new(SessionId, TimeStarted: true, IsPaused: false, EffectiveSeconds: 2430, EstimatedAmountCents: 203, IsEstimate: true, AsOf: At);

    private static readonly ShellCatalogItem CatalogItem = new(
        ItemId, "Fortnite", CatalogItemKind.Game, CatalogLauncher.Epic, "Battle royale",
        "0f343b0931126a20f133d67c2b018a3b5b1f7e1f2a1d8f0b8d5c3b2a19181716.png", null, "Giochi", 1);

    /// <summary>Un esempio per ogni tipo di messaggio, indicizzato dal discriminatore atteso.</summary>
    private static readonly Dictionary<string, ShellMessage> Samples = new()
    {
        [ShellMessageTypes.ShellHello] = new ShellHello(RequestId, ShellProtocol.Version, "1.0.0"),
        [ShellMessageTypes.GetSnapshot] = new GetSnapshot(RequestId),
        [ShellMessageTypes.RequestAccess] = new RequestAccess(RequestId),
        [ShellMessageTypes.CancelAccessRequest] = new CancelAccessRequest(RequestId),
        [ShellMessageTypes.LaunchItem] = new LaunchItem(RequestId, ItemId),
        [ShellMessageTypes.CloseItem] = new CloseItem(RequestId, ItemId),
        [ShellMessageTypes.EndSession] = new EndSession(RequestId),
        [ShellMessageTypes.CallStaff] = new CallStaff(RequestId),
        [ShellMessageTypes.ForegroundReport] = new ForegroundReport(4242),
        [ShellMessageTypes.CloseWindowsDone] = new CloseWindowsDone(OperationId, 2),
        [ShellMessageTypes.Result] = new RequestResult(RequestId, ShellRequestOutcome.Rejected, ShellProtocol.ErrorCodes.NotAllowedInState),
        [ShellMessageTypes.Snapshot] = new SnapshotResult(RequestId, new StationSnapshot(
            StationNumber: 11,
            DisplayName: "Simulatore",
            State: StationState.InGame,
            ServerOnline: true,
            Session: Tick,
            RateCentsPerHour: 400,
            MinimumMinutes: 30,
            AccessRequest: AccessRequestStatus.Accepted,
            CatalogVersion: 7,
            Catalog: [CatalogItem],
            PendingMessage: new ShowMessage("Chiudiamo tra 10 minuti", At),
            ExcludedInputDevices: ["Fanatec"])),
        [ShellMessageTypes.StateChanged] = new StateChanged(StationState.SessionOpen, SessionId),
        [ShellMessageTypes.SessionTick] = new SessionTickNotification(Tick),
        [ShellMessageTypes.CatalogChanged] = new CatalogChangedNotification(8),
        [ShellMessageTypes.LaunchProgress] = new LaunchProgress(ItemId, LaunchStep.Failed, ShellProtocol.ErrorCodes.LaunchFailed),
        [ShellMessageTypes.ForegroundChanged] = new ForegroundChanged(ShellInForeground: false, GameInForeground: true, ItemId),
        [ShellMessageTypes.ShowMessage] = new ShowMessage("Chiudiamo tra 10 minuti", At),
        [ShellMessageTypes.AccessRequestChanged] = new AccessRequestChanged(AccessRequestStatus.Pending),
        [ShellMessageTypes.ConnectivityChanged] = new ConnectivityChanged(ServerOnline: false),
        [ShellMessageTypes.CloseWindows] = new CloseWindows(OperationId, [4242, 4343]),
        [ShellMessageTypes.ShellInfo] = new ShellInfo("https://underdome.local/media/", ShellProtocol.Version),
        [ShellMessageTypes.AgentLinkChanged] = new AgentLinkChanged(Connected: false),
    };

    public static TheoryData<string> MessageTypes => [.. Samples.Keys.Order(StringComparer.Ordinal)];

    [Theory]
    [Trait("Req", "AG-07")]
    [MemberData(nameof(MessageTypes))]
    public void Message_SerializesWithTypeAndMatchesGoldenFixture(string type)
    {
        var message = Samples[type];

        var json = JsonSerializer.Serialize(message, PipeOptions);

        using (var doc = JsonDocument.Parse(json))
        {
            Assert.Equal(type, doc.RootElement.GetProperty("type").GetString());
        }

        var fixturePath = Path.Combine(FixtureDirectory(), type + ".json");
        if (Environment.GetEnvironmentVariable("UNDERDOME_UPDATE_FIXTURES") == "1")
        {
            File.WriteAllText(fixturePath, json);
        }

        Assert.True(File.Exists(fixturePath), $"Fixture mancante: {fixturePath}");
        Assert.Equal(File.ReadAllText(fixturePath).Trim(), json);
    }

    [Theory]
    [Trait("Req", "AG-07")]
    [MemberData(nameof(MessageTypes))]
    public void Message_DeserializesToSameTypeAndValue(string type)
    {
        var message = Samples[type];
        var json = File.ReadAllText(Path.Combine(FixtureDirectory(), type + ".json"));

        var restored = JsonSerializer.Deserialize<ShellMessage>(json, PipeOptions);

        Assert.NotNull(restored);
        Assert.IsType(message.GetType(), restored);
        // Record con liste: si confronta la riserializzazione (l'uguaglianza dei record non guarda dentro le liste).
        Assert.Equal(JsonSerializer.Serialize(message, PipeOptions), JsonSerializer.Serialize(restored, PipeOptions));
    }

    [Theory]
    [Trait("Req", "AG-07")]
    [InlineData("{\"type\":\"launchItemX\",\"requestId\":\"11111111-1111-1111-1111-111111111111\"}")]
    [InlineData("{\"type\":\"LaunchItem\",\"requestId\":\"11111111-1111-1111-1111-111111111111\"}")]
    public void Message_UnknownType_ThrowsJsonException(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ShellMessage>(json, PipeOptions));
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public void Message_MissingType_FailsDeserialization()
    {
        var ex = Record.Exception(() => JsonSerializer.Deserialize<ShellMessage>(
            "{\"requestId\":\"11111111-1111-1111-1111-111111111111\",\"catalogItemId\":\"22222222-2222-2222-2222-222222222222\"}",
            PipeOptions));

        Assert.True(ex is NotSupportedException or JsonException, $"Eccezione inattesa: {ex?.GetType()}");
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void PipeEnums_AreSerializedAsStrings()
    {
        var result = JsonSerializer.Serialize<ShellMessage>(new RequestResult(RequestId, ShellRequestOutcome.Rejected, null), PipeOptions);
        Assert.Contains("\"outcome\":\"Rejected\"", result, StringComparison.Ordinal);

        var state = JsonSerializer.Serialize<ShellMessage>(new StateChanged(StationState.InGame, null), PipeOptions);
        Assert.Contains("\"state\":\"InGame\"", state, StringComparison.Ordinal);

        var snapshot = JsonSerializer.Serialize(Samples[ShellMessageTypes.Snapshot], PipeOptions);
        Assert.Contains("\"kind\":\"Game\"", snapshot, StringComparison.Ordinal);
        Assert.Contains("\"launcher\":\"Epic\"", snapshot, StringComparison.Ordinal);
        Assert.Contains("\"accessRequest\":\"Accepted\"", snapshot, StringComparison.Ordinal);

        var progress = JsonSerializer.Serialize(Samples[ShellMessageTypes.LaunchProgress], PipeOptions);
        Assert.Contains("\"step\":\"Failed\"", progress, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "AG-07")]
    [InlineData(typeof(ShellCatalogItem))]
    [InlineData(typeof(StationSnapshot))]
    public void ShellViews_HaveNoLaunchCommandArgumentsMatchersOrPaths(Type type)
    {
        string[] forbidden = ["LaunchCommand", "LaunchArguments", "ExecutableMatchers", "Path"];
        var names = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).ToList();

        foreach (var name in names)
        {
            Assert.DoesNotContain(forbidden, f => name.Contains(f, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public void RoutingLists_AreDisjointAndCoverAllDerivedTypes()
    {
        var derived = typeof(ShellMessage).GetCustomAttributes<JsonDerivedTypeAttribute>()
            .Select(a => (string)a.TypeDiscriminator!)
            .ToList();
        var assemblyDerived = typeof(ShellMessage).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && t.IsAssignableTo(typeof(ShellMessage)))
            .ToHashSet();
        var attributedTypes = typeof(ShellMessage).GetCustomAttributes<JsonDerivedTypeAttribute>()
            .Select(a => a.DerivedType)
            .ToHashSet();

        Assert.Equal(assemblyDerived, attributedTypes);
        Assert.Equal(derived.Count, derived.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(derived.Order(StringComparer.Ordinal), Samples.Keys.Order(StringComparer.Ordinal));

        var toAgent = ShellMessageRouting.FrontendToAgentTypes;
        var toFrontend = ShellMessageRouting.AgentToFrontendTypes;
        var shellOnly = ShellMessageRouting.ShellOnlyTypes;

        Assert.Equal(7, toAgent.Count);
        Assert.Equal(10, toFrontend.Count);
        Assert.Empty(toAgent.Intersect(toFrontend, StringComparer.Ordinal));
        Assert.Empty(toAgent.Intersect(shellOnly, StringComparer.Ordinal));
        Assert.Empty(toFrontend.Intersect(shellOnly, StringComparer.Ordinal));
        Assert.Equal(
            derived.Order(StringComparer.Ordinal),
            toAgent.Concat(toFrontend).Concat(shellOnly).Order(StringComparer.Ordinal));
        Assert.Contains(ShellMessageTypes.ForegroundReport, shellOnly);
        Assert.Contains(ShellMessageTypes.CloseWindows, shellOnly);
        Assert.Contains(ShellMessageTypes.CloseWindowsDone, shellOnly);
    }

    [Fact]
    [Trait("Req", "AG-02")]
    public void HubEnums_StayNumericOnTheAgentHub()
    {
        var hubOptions = PipeOptions; // stesse impostazioni Web di SignalR

        var status = JsonSerializer.Serialize(new StationStatus(StationState.InGame, null, null, 0m, 0), hubOptions);
        Assert.Contains("\"state\":6", status, StringComparison.Ordinal);

        var item = new AgentCatalogItem(ItemId, "Epic", CatalogItemKind.Launcher, CatalogLauncher.Epic, "x", null, [], "", null, null, "Launcher", 0);
        var itemJson = JsonSerializer.Serialize(item, hubOptions);
        Assert.Contains("\"kind\":1", itemJson, StringComparison.Ordinal);
        Assert.Contains("\"launcher\":2", itemJson, StringComparison.Ordinal);

        Assert.Empty(typeof(StationState).GetCustomAttributes<JsonConverterAttribute>());
        Assert.Empty(typeof(CatalogItemKind).GetCustomAttributes<JsonConverterAttribute>());
        Assert.Empty(typeof(CatalogLauncher).GetCustomAttributes<JsonConverterAttribute>());
    }

    [Fact]
    [Trait("Req", "TR-07")]
    [Trait("Req", "AG-02")]
    public void HelloResponseAndSessionView_CarryNewFieldsAtTheEnd()
    {
        var helloParams = typeof(HelloResponse).GetConstructors().Single().GetParameters();
        Assert.Equal(["ServerState", "OpenSession"], helloParams[^2..].Select(p => p.Name));

        var viewParams = typeof(SessionView).GetConstructors().Single().GetParameters();
        Assert.Equal(["RateCentsPerHourSnapshot", "MinimumMinutesSnapshot"], viewParams[^2..].Select(p => p.Name));

        var view = new SessionView(SessionId, SessionStatusView.Open, At, At, false, 60, 150, PaymentStatusView.Unpaid, At, 300, 30);
        var json = JsonSerializer.Serialize(view, PipeOptions);
        Assert.Contains("\"rateCentsPerHourSnapshot\":300", json, StringComparison.Ordinal);
        Assert.Contains("\"minimumMinutesSnapshot\":30", json, StringComparison.Ordinal);
    }

    private static string FixtureDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Underdome.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var path = Path.Combine(dir.FullName, "tests", "fixtures", "shell-protocol");
        Directory.CreateDirectory(path);
        return path;
    }
}
