namespace Underdome.Contracts.Agents;

/// <summary>Categoria di una voce del catalogo applicazioni (piano 019, par. 5.1; PN-10, FE-09).</summary>
// Req: PN-10, FE-09, TR-03
public enum CatalogItemKind
{
    Game,
    Launcher,
    App,
}

/// <summary>Launcher associato a una voce del catalogo (piano 019, par. 5.1; AG-07).</summary>
// Req: AG-07, PN-10
public enum CatalogLauncher
{
    None,
    Steam,
    Epic,
    Riot,
    BattleNet,
}

/// <summary>Risposta di <c>GET /agent/catalog</c>: versione corrente e voci abilitate assegnate alla postazione (piano 019, par. 5.1).</summary>
// Req: FE-09, FE-11, SC-13
public sealed record AgentCatalogResponse(
    long CatalogVersion,
    IReadOnlyList<AgentCatalogItem> Items);

/// <summary>Singola voce del catalogo esposta all'agente della postazione (piano 019, par. 5.1).</summary>
// Req: FE-09, FE-11, AG-07, AG-09
public sealed record AgentCatalogItem(
    Guid Id,
    string Name,
    CatalogItemKind Kind,
    CatalogLauncher Launcher,
    string LaunchCommand,
    string? LaunchArguments,
    IReadOnlyList<string> ExecutableMatchers,
    string Description,
    string? CoverSha256,
    string? LogoSha256,
    string Row,
    int SortOrder);
