using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Underdome.Contracts.Agents;
using Underdome.Server.Persistence;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Agents;

// Req: AG-03, AG-04 - andata e ritorno JSON di tutti i payload polimorfici (elenco chiuso con discriminatore "kind");
// un discriminatore sconosciuto o mancante fallisce con JsonException (piano 010, par. 5.1; criterio 13).
public sealed class ContractsSerializationTests
{
    private static readonly JsonSerializerOptions SignalROptions = new(JsonSerializerDefaults.Web);

    public static TheoryData<CommandPayload> CommandPayloads =>
    [
        new GrantAccessPayload(Guid.NewGuid(), Guid.NewGuid()),
        new DenyAccessPayload(Guid.NewGuid(), AccessDenialReason.Rejected),
        new DenyAccessPayload(Guid.NewGuid(), AccessDenialReason.Expired),
        new SessionPayload(Guid.NewGuid()),
        new ShowMessagePayload("Chiudiamo tra 10 minuti"),
        new CloseAppPayload(Guid.NewGuid()),
        new RetryCleanupPayload(true),
    ];

    public static TheoryData<AgentEventPayload> EventPayloads =>
    [
        new StateChangedPayload(AgentStateTrigger.AgentStarted),
        new StateChangedPayload(AgentStateTrigger.AgentRestarted),
        new StateChangedPayload(AgentStateTrigger.BootCompletedSessionOpen),
        new SessionRefPayload(Guid.NewGuid()),
        new GamePayload(Guid.NewGuid(), Guid.NewGuid(), "valorant.exe"),
        new GamePayload(Guid.NewGuid(), null, "unknown.exe"),
        new GapPayload(Guid.NewGuid(), TestData.T0, TestData.T0.AddMinutes(7)),
        new CleanupFailedPayload("profile-locked"),
    ];

    [Theory]
    [Trait("Req", "AG-03")]
    [MemberData(nameof(CommandPayloads))]
    public void CommandPayload_RoundTripsPolymorphicallyWithKindDiscriminator(CommandPayload payload)
    {
        foreach (var options in new[] { JsonDefaults.Options, SignalROptions })
        {
            var json = JsonSerializer.Serialize<CommandPayload>(payload, options);
            Assert.Contains("\"kind\":", json, StringComparison.Ordinal);

            var restored = JsonSerializer.Deserialize<CommandPayload>(json, options);
            Assert.Equal(payload, restored);

            var envelope = new CommandEnvelope(Guid.NewGuid(), CommandType.GrantAccess, payload, TestData.T0, TestData.T0.AddSeconds(30));
            var envelopeJson = JsonSerializer.Serialize(envelope, options);
            var restoredEnvelope = JsonSerializer.Deserialize<CommandEnvelope>(envelopeJson, options);
            Assert.Equal(envelope, restoredEnvelope);
        }
    }

    [Theory]
    [Trait("Req", "AG-04")]
    [MemberData(nameof(EventPayloads))]
    public void AgentEventPayload_RoundTripsPolymorphicallyWithKindDiscriminator(AgentEventPayload payload)
    {
        foreach (var options in new[] { JsonDefaults.Options, SignalROptions })
        {
            var json = JsonSerializer.Serialize<AgentEventPayload>(payload, options);
            Assert.Contains("\"kind\":", json, StringComparison.Ordinal);

            var restored = JsonSerializer.Deserialize<AgentEventPayload>(json, options);
            Assert.Equal(payload, restored);

            var evt = new AgentEvent(Guid.NewGuid(), 7, AgentEventType.StateChanged, TestData.T0, payload);
            var evtJson = JsonSerializer.Serialize(evt, options);
            var restoredEvt = JsonSerializer.Deserialize<AgentEvent>(evtJson, options);
            Assert.Equal(evt, restoredEvt);
        }
    }

    [Fact]
    [Trait("Req", "AG-03")]
    [Trait("Req", "AG-04")]
    public void EnvelopesWithoutPayload_RoundTripWithNullPayload()
    {
        var command = new CommandEnvelope(Guid.NewGuid(), CommandType.Lock, null, TestData.T0, TestData.T0.AddSeconds(30));
        Assert.Equal(command, JsonSerializer.Deserialize<CommandEnvelope>(JsonSerializer.Serialize(command, SignalROptions), SignalROptions));

        var evt = new AgentEvent(Guid.NewGuid(), 1, AgentEventType.AccessRequested, TestData.T0, null);
        Assert.Equal(evt, JsonSerializer.Deserialize<AgentEvent>(JsonSerializer.Serialize(evt, SignalROptions), SignalROptions));
    }

    [Fact]
    [Trait("Req", "AG-03")]
    [Trait("Req", "AG-04")]
    public void AllDerivedPayloadsInAssembly_AreRegisteredAndCoveredByTests()
    {
        AssertAllDerivedTypesCovered<CommandPayload>(CommandPayloads.Select(r => r.Data.GetType()).ToHashSet());
        AssertAllDerivedTypesCovered<AgentEventPayload>(EventPayloads.Select(r => r.Data.GetType()).ToHashSet());
    }

    // Req: AG-03, SC-06 - piano 076, criterio 1: RetryCleanupPayload viaggia con kind = "RetryCleanup"; un kind sconosciuto resta errore.
    [Fact]
    [Trait("Req", "AG-03")]
    [Trait("Req", "SC-06")]
    public void RetryCleanupPayload_EnvelopeRoundTripsWithRetryCleanupKind()
    {
        foreach (var options in new[] { JsonDefaults.Options, SignalROptions })
        {
            var envelope = new CommandEnvelope(Guid.NewGuid(), CommandType.RetryCleanup, new RetryCleanupPayload(true), TestData.T0, TestData.T0.AddSeconds(30));
            var json = JsonSerializer.Serialize(envelope, options);
            Assert.Contains("\"kind\":\"RetryCleanup\"", json, StringComparison.Ordinal);
            Assert.Contains("\"skipRedirectionCheck\":true", json, StringComparison.OrdinalIgnoreCase);

            var restored = JsonSerializer.Deserialize<CommandEnvelope>(json, options);
            Assert.Equal(envelope, restored);
            Assert.Equal(new RetryCleanupPayload(true), restored!.Payload);

            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CommandPayload>("{\"kind\":\"Boh\",\"skipRedirectionCheck\":true}", options));
        }
    }

    [Theory]
    [Trait("Req", "AG-03")]
    [InlineData("{\"kind\":\"Unknown\"}")]
    [InlineData("{\"kind\":\"Unknown\",\"text\":\"x\"}")]
    public void CommandPayload_UnknownKind_ThrowsJsonException(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CommandPayload>(json, JsonDefaults.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CommandPayload>(json, SignalROptions));
    }

    [Theory]
    [Trait("Req", "AG-04")]
    [InlineData("{\"kind\":\"Unknown\"}")]
    [InlineData("{\"kind\":\"Unknown\",\"trigger\":0}")]
    public void AgentEventPayload_UnknownKind_ThrowsJsonException(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AgentEventPayload>(json, JsonDefaults.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AgentEventPayload>(json, SignalROptions));
    }

    [Fact]
    [Trait("Req", "AG-03")]
    [Trait("Req", "AG-04")]
    public void PolymorphicPayloads_MissingKind_FailDeserialization()
    {
        Assert.Throws<NotSupportedException>(() => JsonSerializer.Deserialize<CommandPayload>("{}", JsonDefaults.Options));
        Assert.Throws<NotSupportedException>(() => JsonSerializer.Deserialize<CommandPayload>("{}", SignalROptions));
        Assert.Throws<NotSupportedException>(() => JsonSerializer.Deserialize<AgentEventPayload>("{}", JsonDefaults.Options));
        Assert.Throws<NotSupportedException>(() => JsonSerializer.Deserialize<AgentEventPayload>("{}", SignalROptions));
    }

    private static void AssertAllDerivedTypesCovered<TBase>(HashSet<Type> testedTypes)
    {
        var baseType = typeof(TBase);
        var assemblyDerived = baseType.Assembly.GetTypes()
            .Where(t => !t.IsAbstract && t.IsAssignableTo(baseType))
            .ToHashSet();
        var attributed = baseType.GetCustomAttributes<JsonDerivedTypeAttribute>()
            .Select(a => a.DerivedType)
            .ToHashSet();

        Assert.NotEmpty(assemblyDerived);
        Assert.Equal(assemblyDerived, attributed);
        Assert.Equal(assemblyDerived, testedTypes);
    }
}
