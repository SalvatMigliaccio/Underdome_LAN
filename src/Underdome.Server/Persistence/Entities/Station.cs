using Underdome.Contracts.Stations;

namespace Underdome.Server.Persistence.Entities;

/// <summary>Postazione della sala. Numero e quantita' delle postazioni sono dati (D-01, NF-09).</summary>
// Req: D-01, WL-01, SC-13, CV-01
public sealed class Station
{
    public Guid Id { get; set; }

    public int Number { get; set; }

    public required string DisplayName { get; set; }

    public Guid ProfileId { get; set; }

    public string? MacAddress { get; set; }

    public string? LastIp { get; set; }

    /// <summary>Hash SHA-256 del token dell'agente: il token in chiaro non si salva mai (SC-13).</summary>
    public string? AgentTokenHash { get; set; }

    public DateTimeOffset? TokenIssuedAt { get; set; }

    /// <summary>Hash del codice di registrazione monouso (piano 010).</summary>
    public string? EnrollmentCodeHash { get; set; }

    public DateTimeOffset? EnrollmentCodeExpiresAt { get; set; }

    /// <summary>Ultimo numero di sequenza dell'agente applicato (TR-04).</summary>
    public long LastAgentSequence { get; set; }

    /// <summary>Epoca di registrazione della postazione: si incrementa a ogni nuova registrazione per isolare le sequenze (SC-13, TR-04).</summary>
    public int EnrollmentEpoch { get; set; }

    public bool IsEnabled { get; set; }

    public StationState CurrentState { get; set; }

    /// <summary>Token di concorrenza: chi cambia lo stato lo incrementa.</summary>
    public long StateVersion { get; set; }

    public DateTimeOffset? LastSeenAt { get; set; }

    public string? AgentVersion { get; set; }

    /// <summary>Se vero, all'arrivo di <c>CleanupSucceeded</c> il server emette automaticamente <c>Shutdown</c> (D-20, piano 017).</summary>
    public bool PendingShutdownAfterCleanup { get; set; }
}
