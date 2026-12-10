namespace Underdome.Contracts.Agents;

/// <summary>Tipo di segnalazione dell'agente.</summary>
// Req: PN-05, AG-04
public enum AgentAlertType
{
    StaffCall = 0,
    CleanupFailed = 1,
    AgentError = 2,
}

/// <summary>Segnalazione dell'agente (metodo <c>ReportAlert</c>). Mai segreti in <c>Message</c>.</summary>
public sealed record AgentAlert(Guid AlertId, AgentAlertType Type, DateTimeOffset OccurredAt, string? Code, string? Message);
