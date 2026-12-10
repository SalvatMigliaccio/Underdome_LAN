namespace Underdome.Contracts.Agents;

/// <summary>Richiesta di <c>POST /agent/enroll</c>: codice monouso, MAC e versione dell'agente.</summary>
// Req: SC-13, WL-01
public sealed record EnrollRequest(string Code, string MacAddress, string AgentVersion);

/// <summary>Risposta alla registrazione: il token (256 bit, Base64url) si consegna una sola volta.</summary>
// Req: SC-13
public sealed record EnrollResponse(Guid StationId, int StationNumber, string Token);
