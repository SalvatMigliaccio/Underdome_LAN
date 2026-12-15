using Microsoft.Data.Sqlite;
using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Storage;

// Req: TR-04, NF-04, AG-03 - piano 036, criteri 3 e 4.
public sealed class AgentJournalTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task AppendEvent_AfterReopen_SequenceContinuesAndAcknowledgeNeverGoesBack()
    {
        using var temp = new TempDirectory("journal");
        var path = temp.Combine("agent.db");
        var ct = TestContext.Current.CancellationToken;

        await using (var journal = new AgentJournal(path, 500, TimeProvider.System))
        {
            await journal.InitializeAsync(ct);
            for (var i = 0; i < 3; i++)
            {
                await journal.AppendEventAsync(AgentEventType.CloseRequested, null, T0.AddSeconds(i), ct);
            }
        }

        await using (var journal = new AgentJournal(path, 500, TimeProvider.System))
        {
            await journal.InitializeAsync(ct);
            var fourth = await journal.AppendEventAsync(AgentEventType.CloseRequested, null, T0.AddSeconds(3), ct);
            var fifth = await journal.AppendEventAsync(AgentEventType.CloseRequested, null, T0.AddSeconds(4), ct);
            Assert.Equal(4, fourth.Sequence);
            Assert.Equal(5, fifth.Sequence);

            var all = await journal.GetPendingEventsAsync(0, 100, ct);
            Assert.Equal([1L, 2, 3, 4, 5], all.Select(e => e.Sequence));

            await journal.AcknowledgeAsync(4, ct);
            await journal.AcknowledgeAsync(2, ct);

            var sequences = await journal.GetSequencesAsync(ct);
            Assert.Equal(4, sequences.LastAckedSequence);
            var pending = await journal.GetPendingEventsAsync(0, 100, ct);
            Assert.Equal([5L], pending.Select(e => e.Sequence));
        }
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task AppendEvent_PayloadRoundTripsWithDiscriminator()
    {
        using var temp = new TempDirectory("journal-payload");
        var ct = TestContext.Current.CancellationToken;
        await using var journal = new AgentJournal(temp.Combine("agent.db"), 500, TimeProvider.System);
        await journal.InitializeAsync(ct);
        var session = Guid.NewGuid();

        await journal.AppendEventAsync(AgentEventType.GapDetected, new GapPayload(session, T0, T0.AddMinutes(10)), T0.AddMinutes(10), ct);
        await journal.AppendEventAsync(AgentEventType.StateChanged, new StateChangedPayload(AgentStateTrigger.AgentRestarted), T0, ct);

        var events = await journal.GetPendingEventsAsync(0, 10, ct);
        var gap = Assert.IsType<GapPayload>(events[0].Payload);
        Assert.Equal(session, gap.SessionId);
        Assert.Equal(T0, gap.From);
        Assert.Equal(AgentStateTrigger.AgentRestarted, Assert.IsType<StateChangedPayload>(events[1].Payload).Trigger);
    }

    [Fact]
    [Trait("Req", "NF-04")]
    public async Task AppendEvent_FaultBeforeCommit_NothingWrittenAndSequenceUnchanged()
    {
        using var temp = new TempDirectory("journal-fault");
        var path = temp.Combine("agent.db");
        var ct = TestContext.Current.CancellationToken;
        var faults = new ThrowingFaultInjector(nameof(AgentJournal.AppendEventAsync)) { Armed = false };
        await using var journal = new AgentJournal(path, 500, TimeProvider.System, faults);
        await journal.InitializeAsync(ct);
        await journal.AppendEventAsync(AgentEventType.CloseRequested, null, T0, ct);

        faults.Armed = true;
        var sessionEvent = new SessionRefPayload(Guid.NewGuid());
        await Assert.ThrowsAsync<IOException>(() => journal.AppendEventAsync(AgentEventType.CloseRequested, sessionEvent, T0, ct));

        var sequences = await journal.GetSequencesAsync(ct);
        Assert.Equal(2, sequences.NextSequence);
        Assert.Equal(1, sequences.PendingEvents);
        Assert.Equal(0, await CountAsync(path, "LocalSessionEvents"));

        faults.Armed = false;
        var next = await journal.AppendEventAsync(AgentEventType.CloseRequested, sessionEvent, T0, ct);
        Assert.Equal(2, next.Sequence);
        Assert.Equal(1, await CountAsync(path, "LocalSessionEvents"));
    }

    [Fact]
    [Trait("Req", "AG-03")]
    public async Task RecordCommandOutcome_BeyondRetention_OldestPrunedLatestKept()
    {
        using var temp = new TempDirectory("journal-commands");
        var ct = TestContext.Current.CancellationToken;
        await using var journal = new AgentJournal(temp.Combine("agent.db"), 500, TimeProvider.System);
        await journal.InitializeAsync(ct);

        var ids = Enumerable.Range(0, 501).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids)
        {
            await journal.RecordCommandOutcomeAsync(new CommandOutcomeRecord(id, CommandType.Lock, CommandOutcome.Succeeded, null, T0), ct);
        }

        Assert.Null(await journal.TryGetCommandOutcomeAsync(ids[0], ct));
        var last = await journal.TryGetCommandOutcomeAsync(ids[^1], ct);
        Assert.NotNull(last);
        Assert.Equal(CommandOutcome.Succeeded, last.Outcome);
        Assert.Equal(ids[^1], await journal.GetLastExecutedCommandIdAsync(ct));
    }

    [Fact]
    [Trait("Req", "AG-03")]
    public async Task RecordCommandOutcome_SameCommandTwice_FirstOutcomeWins()
    {
        using var temp = new TempDirectory("journal-idempotent");
        var ct = TestContext.Current.CancellationToken;
        await using var journal = new AgentJournal(temp.Combine("agent.db"), 500, TimeProvider.System);
        await journal.InitializeAsync(ct);
        var id = Guid.NewGuid();

        await journal.RecordCommandOutcomeAsync(new CommandOutcomeRecord(id, CommandType.Lock, CommandOutcome.Failed, "x", T0), ct);
        await journal.RecordCommandOutcomeAsync(new CommandOutcomeRecord(id, CommandType.Lock, CommandOutcome.Succeeded, null, T0), ct);

        var outcome = await journal.TryGetCommandOutcomeAsync(id, ct);
        Assert.Equal(CommandOutcome.Failed, outcome!.Outcome);
        Assert.Equal("x", outcome.ErrorCode);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task ResetForEnrollment_ClearsQueueAndSequences()
    {
        using var temp = new TempDirectory("journal-reset");
        var ct = TestContext.Current.CancellationToken;
        await using var journal = new AgentJournal(temp.Combine("agent.db"), 500, TimeProvider.System);
        await journal.InitializeAsync(ct);
        await journal.AppendEventAsync(AgentEventType.CloseRequested, new SessionRefPayload(Guid.NewGuid()), T0, ct);
        await journal.SaveStateAsync(LocalStationState.Initial(T0) with { State = StationState.InGame }, ct);

        await journal.ResetForEnrollmentAsync(Guid.NewGuid(), 4, [1, 2, 3], T0, ct);

        var sequences = await journal.GetSequencesAsync(ct);
        Assert.Equal(new JournalSequences(1, 0, 0), sequences);
        Assert.Equal(StationState.Off, (await journal.GetStateAsync(ct)).State);
        Assert.Equal("4", await journal.GetMetaAsync(JournalMetaKeys.StationNumber, ct));
        Assert.Equal([1, 2, 3], await journal.GetProtectedTokenAsync(ct));
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task Acknowledge_BeyondLocalNumbering_NextSequenceMovesPastServer()
    {
        using var temp = new TempDirectory("journal-ack-ahead");
        var ct = TestContext.Current.CancellationToken;
        await using var journal = new AgentJournal(temp.Combine("agent.db"), 500, TimeProvider.System);
        await journal.InitializeAsync(ct);

        await journal.AcknowledgeAsync(7, ct);
        var next = await journal.AppendEventAsync(AgentEventType.CloseRequested, null, T0, ct);

        Assert.Equal(8, next.Sequence);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task State_SavedAndReadBack()
    {
        using var temp = new TempDirectory("journal-state");
        var ct = TestContext.Current.CancellationToken;
        await using var journal = new AgentJournal(temp.Combine("agent.db"), 500, TimeProvider.System);
        await journal.InitializeAsync(ct);
        var state = new LocalStationState(StationState.InGame, Guid.NewGuid(), T0, T0.AddMinutes(1), true, true, false, LocalAccessRequestStatus.Pending, T0.AddMinutes(2));

        await journal.SaveStateAsync(state, ct);

        Assert.Equal(state, await journal.GetStateAsync(ct));
    }

    private static async Task<long> CountAsync(string path, string table)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Nome di tabella fisso dei test.
        command.CommandText = "SELECT COUNT(*) FROM " + table + ";";
#pragma warning restore CA2100
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
