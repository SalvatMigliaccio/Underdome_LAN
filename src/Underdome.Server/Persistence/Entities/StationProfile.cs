namespace Underdome.Server.Persistence.Entities;

/// <summary>Profilo di postazione (Normale, Simulatore).</summary>
// Req: PN-13, FE-07, FE-08
public sealed class StationProfile
{
    public Guid Id { get; set; }

    public required string Name { get; set; }

    public required string OverlayCombo { get; set; }

    /// <summary>Elenco JSON dei dispositivi di input esclusi dalla navigazione.</summary>
    public required string ExcludedInputDevicesJson { get; set; }
}
