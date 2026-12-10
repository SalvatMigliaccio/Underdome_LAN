namespace Underdome.Server.Persistence;

/// <summary>Nomi delle chiavi di <c>Settings</c> (solo i nomi: i valori stanno nel database, NF-09).</summary>
// Req: NF-09
public static class SettingKeys
{
    public const string BillingMinimumMinutes = "Billing.MinimumMinutes";
    public const string AccessRequestTimeoutSeconds = "AccessRequest.TimeoutSeconds";
    public const string PanelInactivityMinutes = "Panel.InactivityMinutes";
    public const string AlertsSessionHourly = "Alerts.SessionHourly";
    public const string WakeTimeoutSeconds = "Wake.TimeoutSeconds";
    public const string CatalogVersion = "CatalogVersion";

    /// <summary>Chiavi intere non negative: il seed le deve contenere.</summary>
    public static IReadOnlyList<string> IntegerKeys { get; } =
    [
        BillingMinimumMinutes,
        AccessRequestTimeoutSeconds,
        PanelInactivityMinutes,
        WakeTimeoutSeconds,
        CatalogVersion,
    ];

    /// <summary>Chiavi booleane: il seed le deve contenere.</summary>
    public static IReadOnlyList<string> BooleanKeys { get; } = [AlertsSessionHourly];

    /// <summary>Tutte le chiavi obbligatorie.</summary>
    public static IReadOnlyList<string> Required { get; } = [.. IntegerKeys, .. BooleanKeys];
}
