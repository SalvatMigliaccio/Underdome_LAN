namespace Underdome.Server.Persistence.Entities;

/// <summary>Richiesta di accesso dalla postazione. Al massimo una <c>Pending</c> per postazione.</summary>
// Req: CV-03, PN-02
public sealed class AccessRequest
{
    public Guid Id { get; set; }

    public Guid StationId { get; set; }

    public DateTimeOffset RequestedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public AccessRequestStatus Status { get; set; }

    public Guid? HandledBy { get; set; }

    public DateTimeOffset? HandledAt { get; set; }

    public Guid? SessionId { get; set; }
}
