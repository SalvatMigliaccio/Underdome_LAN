using Underdome.Contracts.Shell;

namespace Underdome.Agent.Catalog;

/// <summary>Elenco delle voci per la shell (piano 039, par. 5.4; usato dall'istantanea del 041).</summary>
// Req: FE-10, AG-07, FE-11
internal interface IShellCatalogBuilder
{
    IReadOnlyList<ShellCatalogItem> Build();
}

/// <summary>
/// Solo voci installate, ordinate per riga (prima <c>games</c>, poi le altre in ordine alfabetico) e <c>SortOrder</c>; immagini
/// solo se il file è in cache. <see cref="ShellCatalogItem"/> non ha comando, argomenti né matcher (AG-07).
/// </summary>
internal sealed class ShellCatalogBuilder : IShellCatalogBuilder
{
    /// <summary>Riga dei giochi, sempre per prima.</summary>
    public const string GamesRow = "games";

    private readonly ICatalogStore _store;
    private readonly IMediaCache _media;

    public ShellCatalogBuilder(ICatalogStore store, IMediaCache media)
    {
        _store = store;
        _media = media;
    }

    public IReadOnlyList<ShellCatalogItem> Build() =>
        [.. _store.Items
            .Where(i => i.IsInstalled)
            .OrderBy(i => string.Equals(i.Item.Row, GamesRow, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(i => i.Item.Row, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Item.SortOrder)
            .ThenBy(i => i.Item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Item.Id)
            .Select(i => new ShellCatalogItem(
                i.Item.Id,
                i.Item.Name,
                i.Item.Kind,
                i.Item.Launcher,
                i.Item.Description,
                _media.TryGetFileName(i.Item.CoverSha256),
                _media.TryGetFileName(i.Item.LogoSha256),
                i.Item.Row,
                i.Item.SortOrder))];
}
