using Underdome.Contracts.Agents;

namespace Underdome.Server.Persistence.Entities;

/// <summary>Voce del catalogo giochi/launcher/app gestita dal server (piano 019, par. 5.2; PN-10, FE-09, NF-09).</summary>
// Req: PN-10, FE-09, AG-07, AG-09, NF-09
public sealed class CatalogItem
{
    public Guid Id { get; set; }

    public required string Name { get; set; }

    public CatalogItemKind Kind { get; set; }

    public CatalogLauncher Launcher { get; set; }

    public required string LaunchCommand { get; set; }

    public string? LaunchArguments { get; set; }

    /// <summary>Array JSON di nomi eseguibile per il rilevamento del processo (AG-09, TR-03).</summary>
    public required string ExecutableMatchersJson { get; set; }

    public required string Description { get; set; }

    public Guid? CoverMediaId { get; set; }

    public Guid? LogoMediaId { get; set; }

    /// <summary>Riga dell'interfaccia postazione (<c>"games"</c> per <see cref="CatalogItemKind.Game"/>, <c>"apps"</c> altrimenti).</summary>
    public required string Row { get; set; }

    public int SortOrder { get; set; }

    public bool IsEnabled { get; set; } = true;

    public long Version { get; set; } = 1;
}
