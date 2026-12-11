using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Domain.Sessions;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Tests.Support;
using Underdome.Server.Time;
using EntitySessionEvent = Underdome.Server.Persistence.Entities.SessionEvent;

namespace Underdome.Server.Tests.Panel;

// Req: PN-08, TR-02 - Export CSV UTF-8 con BOM, orari Europe/Rome, importi italiani 3,60 + centesimi, protezione CSV formula injection (piano 018, criterio 6).
public sealed class SessionCsvExporterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "PN-08")]
    [Trait("Req", "TR-02")]
    public void CsvExporter_NeutralizesFormulaInjection_AndFormatsItalianEuroAndRomeTime()
    {
        var tz = new ServerTimeZone(Options.Create(new ServerOptions { TimeZone = "Europe/Rome" }));
        var sessionId = Guid.NewGuid();
        // 2026-01-15T10:00:00Z -> 2026-01-15 11:00:00 in Europe/Rome (CET, +1).
        var opened = new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero);
        var closed = opened.AddMinutes(72); // 1h 12m -> 3,60 € (360 c)

        var row = new SessionCsvRow(
            SessionId: sessionId,
            StationNumber: 1,
            StationDisplayName: ";virgoletta\"test",
            OpenedAt: opened,
            TimeStartedAt: opened,
            ClosedAt: closed,
            EffectiveSeconds: 72 * 60,
            BilledSeconds: 72 * 60,
            MinimumApplied: false,
            PausedSeconds: 0,
            RateCentsPerHour: 300,
            AmountCents: 360,
            PaymentStatus: PaymentStatus.Paid,
            PaidAt: closed,
            HasAdjustments: true,
            AdjustmentNotes: "=CMD|' /C calc'!A0");

        var bytes = SessionCsvExporter.ExportToUtf8BomBytes([row], tz);

        // Verifica BOM UTF-8 (EF BB BF).
        Assert.True(bytes.Length >= 3);
        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);

        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Equal(SessionCsvExporter.HeaderLine, lines[0]);

        var dataLine = lines[1];
        Assert.Contains("\";virgoletta\"\"test\"", dataLine, StringComparison.Ordinal);
        Assert.Contains("2026-01-15 11:00:00", dataLine, StringComparison.Ordinal);
        Assert.Contains("2026-01-15 12:12:00", dataLine, StringComparison.Ordinal);
        Assert.Contains(";3,00;3,60;360;Paid;", dataLine, StringComparison.Ordinal);
        Assert.EndsWith(";Si;'=CMD|' /C calc'!A0", dataLine, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "PN-08")]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+SUM(A1:A2)", "'+SUM(A1:A2)")]
    [InlineData("-2+3", "'-2+3")]
    [InlineData("@SUM(1,2)", "'@SUM(1,2)")]
    [InlineData("  =1+1", "'  =1+1")]
    [InlineData("\t=1+1", "'\t=1+1")]
    [InlineData("\r=1+1", "\"'\r=1+1\"")]
    [InlineData("=1+1;\"x\"", "\"'=1+1;\"\"x\"\"\"")]
    public void EscapeText_NeutralizesAllFormulaTriggersAndAppliesRfc4180(string input, string expected)
    {
        Assert.Equal(expected, SessionCsvExporter.EscapeText(input));
    }

    [Fact]
    [Trait("Req", "PN-08")]
    [Trait("Req", "TR-02")]
    public async Task ExportCsvEndpoint_ReturnsUtf8BomCsvWithHeadersAndSanitizedFields()
    {
        var clock = new TimerTimeProvider(new DateTimeOffset(2026, 3, 10, 15, 0, 0, TimeSpan.Zero));
        await using var factory = PanelAuthTestHost.Create(clock);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "CsvOp", "123456", OperatorRole.Operator);
        var (http, _, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        await PanelAuthTestHost.WithDbAsync(factory, async db =>
        {
            var station = await db.Stations.OrderBy(s => s.Number).FirstAsync(Ct);
            station.DisplayName = ";virgoletta\"test";

            var opened = new DateTimeOffset(2026, 3, 10, 10, 0, 0, TimeSpan.Zero); // 11:00 Rome
            var closed = opened.AddMinutes(72); // 1h 12m -> 3,60 € (360 c)
            var sessionId = DailyReportTests.SeedClosedSession(db, station.Id, opened, closed, 300, PaymentStatus.Paid, 360);

            // Aggiungi evento Adjusted con formula malevola (senza override, cambia solo NewEnd identico per preservare 360 c).
            db.SessionEvents.Add(new EntitySessionEvent
            {
                Id = Guid.CreateVersion7(closed.AddSeconds(1)),
                SessionId = sessionId,
                StationId = station.Id,
                Type = SessionEventType.Adjusted,
                OccurredAt = closed.AddSeconds(1),
                Source = SessionEventSource.Server,
                ActorId = op.Id,
                PayloadJson = JsonDefaults.Serialize(new AdjustedData("=CMD|' /C calc'!A0", null, closed, null)),
                RecordedAt = closed.AddSeconds(1),
            });

            await db.SaveChangesAsync(Ct);
        });

        using (var res = await http.GetAsync("/api/sessions/export.csv?from=2026-03-10&to=2026-03-10", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("text/csv", res.Content.Headers.ContentType?.MediaType);
            Assert.Equal("utf-8", res.Content.Headers.ContentType?.CharSet);
            Assert.True(res.Headers.CacheControl?.NoStore);
            Assert.Equal("attachment", res.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Equal("underdome-sessioni-2026-03-10-2026-03-10.csv", res.Content.Headers.ContentDisposition?.FileName?.Trim('"'));

            var bytes = await res.Content.ReadAsByteArrayAsync(Ct);
            Assert.Equal(0xEF, bytes[0]);
            Assert.Equal(0xBB, bytes[1]);
            Assert.Equal(0xBF, bytes[2]);

            var csv = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            Assert.Contains("\";virgoletta\"\"test\"", csv, StringComparison.Ordinal);
            Assert.Contains(";3,00;3,60;360;Paid;", csv, StringComparison.Ordinal);
            Assert.Contains("'=CMD|' /C calc'!A0", csv, StringComparison.Ordinal);
            Assert.Contains("2026-03-10 11:00:00", csv, StringComparison.Ordinal);
        }

        // Intervallo > 366 giorni -> 400 BadRequest.
        using var tooWide = await http.GetAsync("/api/sessions/export.csv?from=2025-01-01&to=2026-03-10", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, tooWide.StatusCode);
    }
}
