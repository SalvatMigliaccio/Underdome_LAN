namespace Underdome.Contracts.Agents;

/// <summary>Elenco delle voci del catalogo installate (FE-10, metodo <c>ReportInstalled</c>, M3/M4).</summary>
public sealed record InstalledItems(IReadOnlyList<InstalledItem> Items);

/// <summary>Una voce del catalogo e se e' installata.</summary>
public sealed record InstalledItem(Guid CatalogItemId, bool IsInstalled);
