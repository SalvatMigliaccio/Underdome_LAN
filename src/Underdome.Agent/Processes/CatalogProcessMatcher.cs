using Underdome.Agent.Catalog;
using Underdome.Contracts.Agents;
using Underdome.Domain.Catalog;

namespace Underdome.Agent.Processes;

/// <summary>
/// Associazione processo → voce del catalogo (piano 044, par. 5.2): funzione pura sopra <see cref="ExecutableMatcher"/>, costruita
/// una volta per versione del catalogo. Ordine: voci <c>Game</c> per nome del file, poi (solo se serve) per percorso; poi voci
/// <c>Launcher</c>/<c>App</c> per nome e per percorso. Il percorso si chiede al chiamante solo quando un matcher di percorso
/// potrebbe decidere (D-34: anche cartelle radice di unità; un <c>.exe</c> sotto la cartella di un gioco conta come gioco).
/// </summary>
// Req: AG-09, TR-03, D-07, D-34
internal sealed class CatalogProcessMatcher
{
    private readonly Dictionary<string, CachedCatalogItem> _gameNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CachedCatalogItem> _otherNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(ExecutableMatcher Matcher, CachedCatalogItem Item)> _gamePaths = [];
    private readonly List<(ExecutableMatcher Matcher, CachedCatalogItem Item)> _otherPaths = [];

    public CatalogProcessMatcher(IEnumerable<CachedCatalogItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        foreach (var item in items)
        {
            var isGame = item.Item.Kind == CatalogItemKind.Game;
            foreach (var matcher in item.Matchers)
            {
                if (matcher.RequiresPath)
                {
                    (isGame ? _gamePaths : _otherPaths).Add((matcher, item));
                }
                else
                {
                    // A parità di nome vince la prima voce nell'ordine del catalogo.
                    (isGame ? _gameNames : _otherNames).TryAdd(matcher.Value, item);
                }
            }
        }
    }

    /// <summary>Catalogo vuoto.</summary>
    public static CatalogProcessMatcher Empty { get; } = new([]);

    /// <summary>Vero se almeno una voce ha un matcher di percorso o cartella (serve aprire i processi non riconosciuti per nome).</summary>
    public bool UsesPaths => _gamePaths.Count > 0 || _otherPaths.Count > 0;

    /// <summary>
    /// Voce del processo, o <see langword="null"/>. <paramref name="pathProvider"/> è chiamato al più una volta e solo se un
    /// matcher di percorso può decidere; restituisce <see langword="null"/> se il percorso non è leggibile.
    /// </summary>
    public CachedCatalogItem? Match(string imageName, Func<string?> pathProvider)
    {
        ArgumentNullException.ThrowIfNull(pathProvider);
        if (string.IsNullOrEmpty(imageName))
        {
            return null;
        }

        if (_gameNames.TryGetValue(imageName, out var game))
        {
            return game;
        }

        string? path = null;
        var pathRead = false;
        if (_gamePaths.Count > 0)
        {
            path = pathProvider();
            pathRead = true;
            if (FirstByPath(_gamePaths, imageName, path) is { } byPath)
            {
                return byPath;
            }
        }

        if (_otherNames.TryGetValue(imageName, out var other))
        {
            return other;
        }

        if (_otherPaths.Count > 0)
        {
            if (!pathRead)
            {
                path = pathProvider();
            }

            return FirstByPath(_otherPaths, imageName, path);
        }

        return null;
    }

    private static CachedCatalogItem? FirstByPath(List<(ExecutableMatcher Matcher, CachedCatalogItem Item)> matchers, string imageName, string? path)
    {
        if (path is null)
        {
            return null;
        }

        foreach (var (matcher, item) in matchers)
        {
            if (matcher.Matches(imageName, path))
            {
                return item;
            }
        }

        return null;
    }
}
