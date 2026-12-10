using Underdome.Contracts.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Tests.Support;

/// <summary>Righe minime per i test di persistenza: valori di prova, non configurazione.</summary>
public static class TestData
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 10, 18, 0, 0, TimeSpan.Zero);

    /// <summary>Crea un profilo e una postazione e restituisce l'Id della postazione.</summary>
    public static async Task<Guid> AddStationAsync(UnderdomeDbContext db, int number)
    {
        ArgumentNullException.ThrowIfNull(db);
        var profile = new StationProfile
        {
            Id = Guid.CreateVersion7(),
            Name = "Profilo-" + Guid.NewGuid().ToString("N"),
            OverlayCombo = "Select+Start",
            ExcludedInputDevicesJson = "[]",
        };
        var station = new Station
        {
            Id = Guid.CreateVersion7(),
            Number = number,
            DisplayName = "Test " + number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ProfileId = profile.Id,
            IsEnabled = true,
            CurrentState = StationState.Off,
        };
        db.StationProfiles.Add(profile);
        db.Stations.Add(station);
        await db.SaveChangesAsync();
        return station.Id;
    }

    public static Session OpenSession(Guid stationId) => new()
    {
        Id = Guid.CreateVersion7(),
        StationId = stationId,
        OpenedAt = T0,
        OpenedVia = SessionOpenedVia.Panel,
        RateCentsPerHourSnapshot = 123,
        MinimumMinutesSnapshot = 7,
        Status = SessionStatus.Open,
        PaymentStatus = PaymentStatus.Unpaid,
    };

    public static SessionEvent Event(Guid sessionId, Guid stationId, DateTimeOffset occurredAt, long? sequence = null) => new()
    {
        Id = Guid.CreateVersion7(),
        SessionId = sessionId,
        StationId = stationId,
        Type = Domain.Sessions.SessionEventType.Opened,
        OccurredAt = occurredAt,
        Source = sequence is null ? SessionEventSource.Server : SessionEventSource.Agent,
        AgentSequence = sequence,
        RecordedAt = occurredAt,
    };
}
