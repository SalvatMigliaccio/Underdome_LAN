using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Agents;
using Underdome.Domain.Catalog;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Catalog;

/// <summary>Risposta di <c>GET /api/catalog</c> per il pannello (piano 019, par. 5.5; PN-10).</summary>
public sealed record PanelCatalogResponse(
    long CatalogVersion,
    IReadOnlyList<PanelCatalogItemView> Items);

/// <summary>Vista di una voce del catalogo per il pannello (piano 019, par. 5.5; PN-10, FE-10).</summary>
public sealed record PanelCatalogItemView(
    Guid Id,
    string Name,
    CatalogItemKind Kind,
    CatalogLauncher Launcher,
    string LaunchCommand,
    string? LaunchArguments,
    IReadOnlyList<string> ExecutableMatchers,
    string Description,
    Guid? CoverMediaId,
    string? CoverSha256,
    Guid? LogoMediaId,
    string? LogoSha256,
    string Row,
    int SortOrder,
    long Version,
    IReadOnlyList<Guid> StationIds,
    int InstalledCount);

/// <summary>Input per creazione o aggiornamento di una voce del catalogo.</summary>
public sealed record CatalogItemInput(
    string? Name,
    CatalogItemKind Kind,
    CatalogLauncher Launcher,
    string? LaunchCommand,
    string? LaunchArguments,
    IReadOnlyList<string>? ExecutableMatchers,
    string? Description,
    Guid? CoverMediaId,
    Guid? LogoMediaId,
    string? Row,
    int? SortOrder,
    IReadOnlyList<Guid>? StationIds);

/// <summary>Esito di un'operazione del servizio catalogo.</summary>
public enum CatalogResultStatus
{
    Ok,
    ValidationError,
    NotFound,
}

public sealed record CatalogServiceResult<T>(CatalogResultStatus Status, T? Value, string? Error);

public static class CatalogServiceResult
{
    public static CatalogServiceResult<T> Ok<T>(T value) => new(CatalogResultStatus.Ok, value, null);

    public static CatalogServiceResult<T> Invalid<T>(string error) => new(CatalogResultStatus.ValidationError, default, error);

    public static CatalogServiceResult<T> NotFound<T>(string error) => new(CatalogResultStatus.NotFound, default, error);
}

/// <summary>Servizio applicativo per CRUD catalogo, ordinamento, assegnazioni, sync agenti e stato installato (piano 019, par. 5.4–5.5).</summary>
// Req: PN-10, FE-09, FE-10, FE-11, AG-07, AG-09, TR-03, SC-13, NF-06, NF-09
public interface ICatalogService
{
    Task<PanelCatalogResponse> ListForPanelAsync(CancellationToken cancellationToken = default);

    Task<AgentCatalogResponse> GetForAgentAsync(Guid stationId, CancellationToken cancellationToken = default);

    Task<CatalogServiceResult<PanelCatalogItemView>> CreateAsync(CatalogItemInput input, Guid operatorId, CancellationToken cancellationToken = default);

    Task<CatalogServiceResult<PanelCatalogItemView>> UpdateAsync(Guid id, CatalogItemInput input, Guid operatorId, CancellationToken cancellationToken = default);

    Task<CatalogServiceResult<long>> DeleteAsync(Guid id, Guid operatorId, CancellationToken cancellationToken = default);

    Task<CatalogServiceResult<long>> ReorderAsync(IReadOnlyList<Guid> orderedIds, Guid operatorId, CancellationToken cancellationToken = default);

    Task<CatalogServiceResult<PanelCatalogItemView>> SetAssignmentsAsync(Guid id, IReadOnlyList<Guid> stationIds, Guid operatorId, CancellationToken cancellationToken = default);

    Task ReportInstalledAsync(Guid stationId, IReadOnlyList<InstalledItem> items, CancellationToken cancellationToken = default);
}

/// <summary>Implementazione di <see cref="ICatalogService"/>.</summary>
// Req: PN-10, FE-09, FE-10, FE-11, AG-07, AG-09, TR-03, SC-13, NF-06, NF-09
public sealed class CatalogService : ICatalogService
{
    public const int MaxNameLength = 100;
    public const int MaxLaunchCommandLength = 512;
    public const int MaxLaunchArgumentsLength = 512;
    public const int MaxDescriptionLength = 200;
    public const int MaxRowLength = 32;
    public const int MaxMatchersCount = 10;
    public const int MaxMatcherLength = ExecutableMatcher.MaxLength;

    /// <summary>Errore dei matcher fuori dalle tre forme ammesse (piano 035, par. 5.4; Q65).</summary>
    public const string InvalidMatcherMessage =
        "executableMatcher non valido. Forme ammesse, senza caratteri jolly: nome del file (es. 'gioco.exe'), "
        + "percorso completo locale (es. 'D:\\Giochi\\Gioco\\gioco.exe') oppure cartella terminata da '\\' (es. 'D:\\Giochi\\Gioco\\').";
    public const int MaxReportedInstalledItems = 500;

    private static readonly string[] AllowedProtocolPrefixes =
    [
        "steam://",
        "com.epicgames.launcher://",
        "battlenet://",
        "riotclient://",
    ];

    private static readonly HashSet<string> ForbiddenExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "cmd.exe",
        "powershell", "powershell.exe",
        "pwsh", "pwsh.exe",
        "mshta", "mshta.exe",
        "wscript", "wscript.exe",
        "cscript", "cscript.exe",
        "regsvr32", "regsvr32.exe",
        "rundll32", "rundll32.exe",
        "certutil", "certutil.exe",
        "bitsadmin", "bitsadmin.exe",
        "msiexec", "msiexec.exe",
        "wmic", "wmic.exe",
        "schtasks", "schtasks.exe",
        "conhost", "conhost.exe",
        "explorer", "explorer.exe",
        "forfiles", "forfiles.exe",
    };

    private static readonly SearchValues<char> AllowedUriRemainderChars =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789._~:/?#@!()*+,=%-");

    private static readonly SearchValues<char> InvalidLocalPathChars =
        SearchValues.Create([.. Path.GetInvalidPathChars(), '/', '"', '?', '*', '|', '&', ';', '`', '>', '<']);

    private static readonly SearchValues<char> InvalidFileNameChars =
        SearchValues.Create(Path.GetInvalidFileNameChars());

    private readonly UnderdomeDbContext _db;
    private readonly IAuditWriter _audit;
    private readonly IHubContext<AgentHub, IAgentClient> _agentHub;
    private readonly IPanelNotifier _panelNotifier;
    private readonly TimeProvider _time;
    private readonly ILogger<CatalogService> _logger;

    public CatalogService(
        UnderdomeDbContext db,
        IAuditWriter audit,
        IHubContext<AgentHub, IAgentClient> agentHub,
        IPanelNotifier panelNotifier,
        TimeProvider time,
        ILogger<CatalogService> logger)
    {
        _db = db;
        _audit = audit;
        _agentHub = agentHub;
        _panelNotifier = panelNotifier;
        _time = time;
        _logger = logger;
    }

    public async Task<PanelCatalogResponse> ListForPanelAsync(CancellationToken cancellationToken = default)
    {
        var version = await ReadCatalogVersionAsync(cancellationToken).ConfigureAwait(false);
        var items = await _db.CatalogItems.AsNoTracking()
            .Where(c => c.IsEnabled)
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Name)
            .ThenBy(c => c.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (items.Count == 0)
        {
            return new PanelCatalogResponse(version, []);
        }

        var views = await BuildPanelViewsAsync(items, cancellationToken).ConfigureAwait(false);
        return new PanelCatalogResponse(version, views);
    }

    public async Task<AgentCatalogResponse> GetForAgentAsync(Guid stationId, CancellationToken cancellationToken = default)
    {
        var version = await ReadCatalogVersionAsync(cancellationToken).ConfigureAwait(false);

        var items = await (
            from assignment in _db.CatalogAssignments.AsNoTracking()
            join item in _db.CatalogItems.AsNoTracking() on assignment.CatalogItemId equals item.Id
            where assignment.StationId == stationId && item.IsEnabled
            orderby item.SortOrder, item.Name, item.Id
            select item)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (items.Count == 0)
        {
            return new AgentCatalogResponse(version, []);
        }

        var mediaHashes = await LoadMediaHashesAsync(items, cancellationToken).ConfigureAwait(false);
        var result = items.Select(item => new AgentCatalogItem(
            item.Id,
            item.Name,
            item.Kind,
            item.Launcher,
            item.LaunchCommand,
            item.LaunchArguments,
            DeserializeMatchers(item.ExecutableMatchersJson),
            item.Description,
            item.CoverMediaId is { } coverId && mediaHashes.TryGetValue(coverId, out var coverSha) ? coverSha : null,
            item.LogoMediaId is { } logoId && mediaHashes.TryGetValue(logoId, out var logoSha) ? logoSha : null,
            item.Row,
            item.SortOrder)).ToList();

        return new AgentCatalogResponse(version, result);
    }

    public async Task<CatalogServiceResult<PanelCatalogItemView>> CreateAsync(
        CatalogItemInput input,
        Guid operatorId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = ValidateInput(input);
        if (!validation.IsValid)
        {
            return CatalogServiceResult.Invalid<PanelCatalogItemView>(validation.Error!);
        }

        var mediaError = await ValidateMediaReferencesAsync(input.CoverMediaId, input.LogoMediaId, cancellationToken).ConfigureAwait(false);
        if (mediaError is not null)
        {
            return CatalogServiceResult.Invalid<PanelCatalogItemView>(mediaError);
        }

        var stationIds = DeduplicateIds(input.StationIds);
        var stationsError = await ValidateStationsExistAsync(stationIds, cancellationToken).ConfigureAwait(false);
        if (stationsError is not null)
        {
            return CatalogServiceResult.Invalid<PanelCatalogItemView>(stationsError);
        }

        int sortOrder;
        if (input.SortOrder.HasValue)
        {
            sortOrder = input.SortOrder.Value;
        }
        else
        {
            var maxOrder = await _db.CatalogItems.AsNoTracking()
                .Where(c => c.IsEnabled)
                .Select(c => (int?)c.SortOrder)
                .MaxAsync(cancellationToken)
                .ConfigureAwait(false);
            sortOrder = maxOrder.HasValue ? maxOrder.Value + 1 : 0;
        }

        var item = new CatalogItem
        {
            Id = Guid.NewGuid(),
            Name = validation.Name!,
            Kind = input.Kind,
            Launcher = input.Launcher,
            LaunchCommand = validation.LaunchCommand!,
            LaunchArguments = validation.LaunchArguments,
            ExecutableMatchersJson = JsonSerializer.Serialize(validation.Matchers!, JsonDefaults.Options),
            Description = validation.Description!,
            CoverMediaId = input.CoverMediaId,
            LogoMediaId = input.LogoMediaId,
            Row = validation.Row!,
            SortOrder = sortOrder,
            IsEnabled = true,
            Version = 1,
        };

        _db.CatalogItems.Add(item);
        foreach (var stationId in stationIds)
        {
            _db.CatalogAssignments.Add(new CatalogAssignment
            {
                CatalogItemId = item.Id,
                StationId = stationId,
            });
        }

        var newVersion = await IncrementCatalogVersionTrackedAsync(cancellationToken).ConfigureAwait(false);
        await _audit.WriteAsync(
            Actor.Operator(operatorId),
            AuditActions.CatalogItemCreated,
            "CatalogItem",
            item.Id.ToString(),
            new
            {
                name = item.Name,
                kind = item.Kind.ToString(),
                launcher = item.Launcher.ToString(),
                stationCount = stationIds.Count,
                catalogVersion = newVersion,
            },
            cancellationToken).ConfigureAwait(false);

        await NotifyCatalogChangedAsync(newVersion, cancellationToken).ConfigureAwait(false);

        var view = (await BuildPanelViewsAsync([item], cancellationToken).ConfigureAwait(false))[0];
        return CatalogServiceResult.Ok(view);
    }

    public async Task<CatalogServiceResult<PanelCatalogItemView>> UpdateAsync(
        Guid id,
        CatalogItemInput input,
        Guid operatorId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = ValidateInput(input);
        if (!validation.IsValid)
        {
            return CatalogServiceResult.Invalid<PanelCatalogItemView>(validation.Error!);
        }

        var item = await _db.CatalogItems
            .SingleOrDefaultAsync(c => c.Id == id && c.IsEnabled, cancellationToken)
            .ConfigureAwait(false);
        if (item is null)
        {
            return CatalogServiceResult.NotFound<PanelCatalogItemView>("Voce catalogo non trovata.");
        }

        var mediaError = await ValidateMediaReferencesAsync(input.CoverMediaId, input.LogoMediaId, cancellationToken).ConfigureAwait(false);
        if (mediaError is not null)
        {
            return CatalogServiceResult.Invalid<PanelCatalogItemView>(mediaError);
        }

        List<Guid>? newStationIds = null;
        if (input.StationIds is not null)
        {
            newStationIds = DeduplicateIds(input.StationIds);
            var stationsError = await ValidateStationsExistAsync(newStationIds, cancellationToken).ConfigureAwait(false);
            if (stationsError is not null)
            {
                return CatalogServiceResult.Invalid<PanelCatalogItemView>(stationsError);
            }
        }

        item.Name = validation.Name!;
        item.Kind = input.Kind;
        item.Launcher = input.Launcher;
        item.LaunchCommand = validation.LaunchCommand!;
        item.LaunchArguments = validation.LaunchArguments;
        item.ExecutableMatchersJson = JsonSerializer.Serialize(validation.Matchers!, JsonDefaults.Options);
        item.Description = validation.Description!;
        item.CoverMediaId = input.CoverMediaId;
        item.LogoMediaId = input.LogoMediaId;
        item.Row = validation.Row!;
        if (input.SortOrder.HasValue)
        {
            item.SortOrder = input.SortOrder.Value;
        }

        item.Version++;

        if (newStationIds is not null)
        {
            var existingAssignments = await _db.CatalogAssignments
                .Where(a => a.CatalogItemId == id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            _db.CatalogAssignments.RemoveRange(existingAssignments);
            foreach (var stationId in newStationIds)
            {
                _db.CatalogAssignments.Add(new CatalogAssignment
                {
                    CatalogItemId = id,
                    StationId = stationId,
                });
            }
        }

        var newVersion = await IncrementCatalogVersionTrackedAsync(cancellationToken).ConfigureAwait(false);
        await _audit.WriteAsync(
            Actor.Operator(operatorId),
            AuditActions.CatalogItemUpdated,
            "CatalogItem",
            item.Id.ToString(),
            new
            {
                name = item.Name,
                kind = item.Kind.ToString(),
                itemVersion = item.Version,
                catalogVersion = newVersion,
            },
            cancellationToken).ConfigureAwait(false);

        await NotifyCatalogChangedAsync(newVersion, cancellationToken).ConfigureAwait(false);

        var view = (await BuildPanelViewsAsync([item], cancellationToken).ConfigureAwait(false))[0];
        return CatalogServiceResult.Ok(view);
    }

    public async Task<CatalogServiceResult<long>> DeleteAsync(
        Guid id,
        Guid operatorId,
        CancellationToken cancellationToken = default)
    {
        var item = await _db.CatalogItems
            .SingleOrDefaultAsync(c => c.Id == id && c.IsEnabled, cancellationToken)
            .ConfigureAwait(false);
        if (item is null)
        {
            return CatalogServiceResult.NotFound<long>("Voce catalogo non trovata.");
        }

        // Q50: soft-delete + rimozione assegnazioni + incremento CatalogVersion.
        item.IsEnabled = false;
        item.Version++;

        var assignments = await _db.CatalogAssignments
            .Where(a => a.CatalogItemId == id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        _db.CatalogAssignments.RemoveRange(assignments);

        var newVersion = await IncrementCatalogVersionTrackedAsync(cancellationToken).ConfigureAwait(false);
        await _audit.WriteAsync(
            Actor.Operator(operatorId),
            AuditActions.CatalogItemDeleted,
            "CatalogItem",
            item.Id.ToString(),
            new
            {
                name = item.Name,
                removedAssignments = assignments.Count,
                catalogVersion = newVersion,
            },
            cancellationToken).ConfigureAwait(false);

        await NotifyCatalogChangedAsync(newVersion, cancellationToken).ConfigureAwait(false);
        return CatalogServiceResult.Ok(newVersion);
    }

    public async Task<CatalogServiceResult<long>> ReorderAsync(
        IReadOnlyList<Guid> orderedIds,
        Guid operatorId,
        CancellationToken cancellationToken = default)
    {
        if (orderedIds is null || orderedIds.Count == 0)
        {
            return CatalogServiceResult.Invalid<long>("L'elenco 'orderedIds' non puo' essere vuoto.");
        }

        var distinct = new HashSet<Guid>();
        foreach (var id in orderedIds)
        {
            if (id == Guid.Empty || !distinct.Add(id))
            {
                return CatalogServiceResult.Invalid<long>("L'elenco 'orderedIds' contiene identificativi vuoti o duplicati.");
            }
        }

        var items = await _db.CatalogItems
            .Where(c => distinct.Contains(c.Id) && c.IsEnabled)
            .ToDictionaryAsync(c => c.Id, cancellationToken)
            .ConfigureAwait(false);

        if (items.Count != distinct.Count)
        {
            return CatalogServiceResult.Invalid<long>("Una o piu' voci del catalogo non esistono o sono disabilitate.");
        }

        for (var i = 0; i < orderedIds.Count; i++)
        {
            var item = items[orderedIds[i]];
            item.SortOrder = i;
            item.Version++;
        }

        var newVersion = await IncrementCatalogVersionTrackedAsync(cancellationToken).ConfigureAwait(false);
        await _audit.WriteAsync(
            Actor.Operator(operatorId),
            AuditActions.CatalogOrderUpdated,
            "Catalog",
            "order",
            new
            {
                count = orderedIds.Count,
                catalogVersion = newVersion,
            },
            cancellationToken).ConfigureAwait(false);

        await NotifyCatalogChangedAsync(newVersion, cancellationToken).ConfigureAwait(false);
        return CatalogServiceResult.Ok(newVersion);
    }

    public async Task<CatalogServiceResult<PanelCatalogItemView>> SetAssignmentsAsync(
        Guid id,
        IReadOnlyList<Guid> stationIds,
        Guid operatorId,
        CancellationToken cancellationToken = default)
    {
        if (stationIds is null)
        {
            return CatalogServiceResult.Invalid<PanelCatalogItemView>("L'elenco 'stationIds' e' obbligatorio.");
        }

        var item = await _db.CatalogItems
            .SingleOrDefaultAsync(c => c.Id == id && c.IsEnabled, cancellationToken)
            .ConfigureAwait(false);
        if (item is null)
        {
            return CatalogServiceResult.NotFound<PanelCatalogItemView>("Voce catalogo non trovata.");
        }

        var distinctStationIds = DeduplicateIds(stationIds);
        var stationsError = await ValidateStationsExistAsync(distinctStationIds, cancellationToken).ConfigureAwait(false);
        if (stationsError is not null)
        {
            return CatalogServiceResult.Invalid<PanelCatalogItemView>(stationsError);
        }

        var existing = await _db.CatalogAssignments
            .Where(a => a.CatalogItemId == id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        _db.CatalogAssignments.RemoveRange(existing);

        foreach (var stationId in distinctStationIds)
        {
            _db.CatalogAssignments.Add(new CatalogAssignment
            {
                CatalogItemId = id,
                StationId = stationId,
            });
        }

        item.Version++;
        var newVersion = await IncrementCatalogVersionTrackedAsync(cancellationToken).ConfigureAwait(false);
        await _audit.WriteAsync(
            Actor.Operator(operatorId),
            AuditActions.CatalogAssignmentsUpdated,
            "CatalogItem",
            item.Id.ToString(),
            new
            {
                stationCount = distinctStationIds.Count,
                catalogVersion = newVersion,
            },
            cancellationToken).ConfigureAwait(false);

        await NotifyCatalogChangedAsync(newVersion, cancellationToken).ConfigureAwait(false);

        var view = (await BuildPanelViewsAsync([item], cancellationToken).ConfigureAwait(false))[0];
        return CatalogServiceResult.Ok(view);
    }

    public async Task ReportInstalledAsync(
        Guid stationId,
        IReadOnlyList<InstalledItem> items,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);

        var reported = new Dictionary<Guid, bool>();
        foreach (var entry in items)
        {
            if (entry is not null && entry.CatalogItemId != Guid.Empty)
            {
                reported[entry.CatalogItemId] = entry.IsInstalled;
            }
        }

        if (reported.Count == 0)
        {
            return;
        }

        var reportedIds = reported.Keys.ToList();
        var validItemIds = await (
            from assignment in _db.CatalogAssignments.AsNoTracking()
            join item in _db.CatalogItems.AsNoTracking() on assignment.CatalogItemId equals item.Id
            where assignment.StationId == stationId
                && item.IsEnabled
                && reportedIds.Contains(item.Id)
            select item.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (validItemIds.Count == 0)
        {
            return;
        }

        var existing = await _db.StationInstalledItems
            .Where(i => i.StationId == stationId && validItemIds.Contains(i.CatalogItemId))
            .ToDictionaryAsync(i => i.CatalogItemId, cancellationToken)
            .ConfigureAwait(false);

        var now = _time.GetUtcNow();
        var changed = false;

        foreach (var catalogItemId in validItemIds)
        {
            var isInstalled = reported[catalogItemId];
            if (existing.TryGetValue(catalogItemId, out var row))
            {
                if (row.IsInstalled != isInstalled)
                {
                    row.IsInstalled = isInstalled;
                    changed = true;
                }

                row.CheckedAt = now;
            }
            else
            {
                _db.StationInstalledItems.Add(new StationInstalledItem
                {
                    StationId = stationId,
                    CatalogItemId = catalogItemId,
                    IsInstalled = isInstalled,
                    CheckedAt = now,
                });
                changed = true;
            }
        }

        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        if (changed)
        {
            var version = await ReadCatalogVersionAsync(cancellationToken).ConfigureAwait(false);
            await _panelNotifier.NotifyCatalogUpdatedAsync(version, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Valida il comando di avvio contro schemi pericolosi, percorsi non locali, ADS, argomenti inline ed eseguibili vietati (AG-07, SC-03).</summary>
    public static bool IsValidLaunchCommand(string command, out string? error)
    {
        if (string.IsNullOrWhiteSpace(command) || command.Length > MaxLaunchCommandLength)
        {
            error = $"Il campo 'launchCommand' e' obbligatorio (max {MaxLaunchCommandLength} caratteri).";
            return false;
        }

        if (ContainsControlCharacters(command))
        {
            error = "Il campo 'launchCommand' non puo' contenere caratteri di controllo.";
            return false;
        }

        // 1. Schemi protocollo whitelisted (es. steam://rungameid/730)
        if (TryGetWhitelistedProtocolRemainder(command, out var remainder))
        {
            if (remainder.Length == 0
                || remainder.Contains("..", StringComparison.Ordinal)
                || remainder.AsSpan().ContainsAnyExcept(AllowedUriRemainderChars))
            {
                error = "URI di avvio incompleto o contenente caratteri non consentiti.";
                return false;
            }

            error = null;
            return true;
        }

        // 2. Percorso eseguibile assoluto locale Windows [A-Za-z]:\... (rifiuta UNC \\, relativi, altri schemi URI)
        if (command.Length < 7
            || !char.IsAsciiLetter(command[0])
            || command[1] != ':'
            || command[2] != '\\')
        {
            error = "Il campo 'launchCommand' deve essere un URI di launcher consentito oppure un percorso assoluto Windows locale (es. C:\\...\\app.exe).";
            return false;
        }

        // Anti-NTFS ADS (secondo ':'), slash '/', virgolette, wildcard e caratteri shell
        if (command.IndexOf(':', 2) >= 0
            || command.AsSpan().IndexOfAny(InvalidLocalPathChars) >= 0)
        {
            error = "Il campo 'launchCommand' contiene caratteri non consentiti.";
            return false;
        }

        // Rifiuta argomenti inline (gli argomenti vanno in LaunchArguments)
        if (command.Contains(".exe ", StringComparison.OrdinalIgnoreCase)
            || !command.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            error = "Il campo 'launchCommand' deve puntare al solo binario .exe senza argomenti inline.";
            return false;
        }

        var relativePart = command[3..];
        var segments = relativePart.Split('\\');
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (segment.Length == 0
                || segment is "." or ".."
                || segment.AsSpan().IndexOfAny(InvalidFileNameChars) >= 0)
            {
                error = "Il campo 'launchCommand' contiene segmenti di percorso non validi.";
                return false;
            }

            if (i < segments.Length - 1 && segment.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                error = "Il campo 'launchCommand' contiene un segmento eseguibile intermedio non valido.";
                return false;
            }
        }

        var fileName = segments[^1];
        var fileNameNoExt = Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrWhiteSpace(fileNameNoExt)
            || ForbiddenExecutables.Contains(fileName)
            || ForbiddenExecutables.Contains(fileNameNoExt))
        {
            error = "Eseguibile non consentito in 'launchCommand'.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryGetWhitelistedProtocolRemainder(string command, out string remainder)
    {
        foreach (var prefix in AllowedProtocolPrefixes)
        {
            if (command.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                remainder = command[prefix.Length..];
                return true;
            }
        }

        remainder = string.Empty;
        return false;
    }

    private static ValidationResult ValidateInput(CatalogItemInput input)
    {
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.Length > MaxNameLength || ContainsControlCharacters(name))
        {
            return ValidationResult.Fail($"Il campo 'name' e' obbligatorio (1-{MaxNameLength} caratteri, nessun carattere di controllo).");
        }

        if (!Enum.IsDefined(input.Kind))
        {
            return ValidationResult.Fail("Il campo 'kind' non e' valido.");
        }

        if (!Enum.IsDefined(input.Launcher))
        {
            return ValidationResult.Fail("Il campo 'launcher' non e' valido.");
        }

        var launchCommand = input.LaunchCommand?.Trim() ?? string.Empty;
        if (!IsValidLaunchCommand(launchCommand, out var launchError))
        {
            return ValidationResult.Fail(launchError!);
        }

        string? launchArguments = null;
        if (!string.IsNullOrWhiteSpace(input.LaunchArguments))
        {
            if (TryGetWhitelistedProtocolRemainder(launchCommand, out _))
            {
                return ValidationResult.Fail("Il campo 'launchArguments' non e' consentito quando 'launchCommand' e' uno schema URI.");
            }

            launchArguments = input.LaunchArguments.Trim();
            if (launchArguments.Length > MaxLaunchArgumentsLength || ContainsControlCharacters(launchArguments))
            {
                return ValidationResult.Fail($"Il campo 'launchArguments' supera {MaxLaunchArgumentsLength} caratteri o contiene caratteri di controllo.");
            }
        }

        var rawMatchers = input.ExecutableMatchers ?? [];
        if (rawMatchers.Count > MaxMatchersCount)
        {
            return ValidationResult.Fail($"Massimo {MaxMatchersCount} executableMatchers consentiti.");
        }

        var matchers = new List<string>(rawMatchers.Count);
        var seenMatchers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in rawMatchers)
        {
            var matcher = raw?.Trim() ?? string.Empty;
            if (matcher.Length == 0 || matcher.Length > MaxMatcherLength || ContainsControlCharacters(matcher))
            {
                return ValidationResult.Fail($"Ogni executableMatcher deve avere tra 1 e {MaxMatcherLength} caratteri e nessun carattere di controllo.");
            }

            // Piano 035, par. 5.4 (Q65): solo le tre forme di ExecutableMatcher, senza caratteri jolly.
            if (!ExecutableMatcher.TryParse(matcher, out _, out _))
            {
                return ValidationResult.Fail(InvalidMatcherMessage);
            }

            if (seenMatchers.Add(matcher))
            {
                matchers.Add(matcher);
            }
        }

        if (input.Kind == CatalogItemKind.Game && matchers.Count == 0)
        {
            return ValidationResult.Fail("Per le voci di tipo 'Game' e' obbligatorio almeno un executableMatcher (TR-03, AG-09).");
        }

        var description = input.Description?.Trim() ?? string.Empty;
        if (description.Length > MaxDescriptionLength || ContainsControlCharacters(description))
        {
            return ValidationResult.Fail($"Il campo 'description' supera {MaxDescriptionLength} caratteri o contiene caratteri di controllo.");
        }

        var defaultRow = input.Kind == CatalogItemKind.Game ? "games" : "apps";
        var row = string.IsNullOrWhiteSpace(input.Row) ? defaultRow : input.Row.Trim();
        if (row.Length > MaxRowLength || ContainsControlCharacters(row))
        {
            return ValidationResult.Fail($"Il campo 'row' supera {MaxRowLength} caratteri o contiene caratteri di controllo.");
        }

        return ValidationResult.Ok(name, launchCommand, launchArguments, matchers, description, row);
    }

    private async Task<string?> ValidateMediaReferencesAsync(
        Guid? coverMediaId,
        Guid? logoMediaId,
        CancellationToken cancellationToken)
    {
        var ids = new List<Guid>(2);
        if (coverMediaId.HasValue)
        {
            ids.Add(coverMediaId.Value);
        }

        if (logoMediaId.HasValue && logoMediaId != coverMediaId)
        {
            ids.Add(logoMediaId.Value);
        }

        if (ids.Count == 0)
        {
            return null;
        }

        var foundCount = await _db.MediaFiles.AsNoTracking()
            .CountAsync(m => ids.Contains(m.Id), cancellationToken)
            .ConfigureAwait(false);
        return foundCount == ids.Count
            ? null
            : "Uno o piu' riferimenti media (coverMediaId/logoMediaId) non esistono.";
    }

    private async Task<string?> ValidateStationsExistAsync(
        List<Guid> stationIds,
        CancellationToken cancellationToken)
    {
        if (stationIds.Count == 0)
        {
            return null;
        }

        var existingCount = await _db.Stations.AsNoTracking()
            .CountAsync(s => stationIds.Contains(s.Id), cancellationToken)
            .ConfigureAwait(false);
        return existingCount == stationIds.Count
            ? null
            : "Una o piu' postazioni in 'stationIds' non esistono.";
    }

    private async Task<long> ReadCatalogVersionAsync(CancellationToken cancellationToken)
    {
        var raw = await _db.Settings.AsNoTracking()
            .Where(s => s.Key == SettingKeys.CatalogVersion)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0L;
    }

    private async Task<long> IncrementCatalogVersionTrackedAsync(CancellationToken cancellationToken)
    {
        var setting = await _db.Settings
            .SingleOrDefaultAsync(s => s.Key == SettingKeys.CatalogVersion, cancellationToken)
            .ConfigureAwait(false);

        if (setting is null)
        {
            setting = new Setting { Key = SettingKeys.CatalogVersion, Value = "1" };
            _db.Settings.Add(setting);
            return 1L;
        }

        var current = long.TryParse(setting.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0L;
        var next = current + 1;
        setting.Value = next.ToString(CultureInfo.InvariantCulture);
        return next;
    }

    private async Task NotifyCatalogChangedAsync(long newVersion, CancellationToken cancellationToken)
    {
        try
        {
            await _agentHub.Clients.All.CatalogChanged(newVersion).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Errore SignalR non deve mai far fallire la richiesta dopo il commit DB.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            CatalogLog.AgentCatalogNotificationFailed(_logger, newVersion, ex);
        }

        await _panelNotifier.NotifyCatalogUpdatedAsync(newVersion, cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<PanelCatalogItemView>> BuildPanelViewsAsync(
        List<CatalogItem> items,
        CancellationToken cancellationToken)
    {
        var itemIds = items.Select(i => i.Id).ToList();
        var mediaHashes = await LoadMediaHashesAsync(items, cancellationToken).ConfigureAwait(false);

        var assignments = await _db.CatalogAssignments.AsNoTracking()
            .Where(a => itemIds.Contains(a.CatalogItemId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var assignmentsByItem = assignments
            .GroupBy(a => a.CatalogItemId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)g.Select(x => x.StationId).OrderBy(x => x).ToList());

        var installedCounts = await (
            from installed in _db.StationInstalledItems.AsNoTracking()
            join assignment in _db.CatalogAssignments.AsNoTracking()
                on new { installed.StationId, installed.CatalogItemId }
                equals new { assignment.StationId, assignment.CatalogItemId }
            where itemIds.Contains(installed.CatalogItemId) && installed.IsInstalled
            group installed by installed.CatalogItemId into g
            select new { CatalogItemId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CatalogItemId, x => x.Count, cancellationToken)
            .ConfigureAwait(false);

        return items.Select(item => new PanelCatalogItemView(
            item.Id,
            item.Name,
            item.Kind,
            item.Launcher,
            item.LaunchCommand,
            item.LaunchArguments,
            DeserializeMatchers(item.ExecutableMatchersJson),
            item.Description,
            item.CoverMediaId,
            item.CoverMediaId is { } coverId && mediaHashes.TryGetValue(coverId, out var coverSha) ? coverSha : null,
            item.LogoMediaId,
            item.LogoMediaId is { } logoId && mediaHashes.TryGetValue(logoId, out var logoSha) ? logoSha : null,
            item.Row,
            item.SortOrder,
            item.Version,
            assignmentsByItem.TryGetValue(item.Id, out var assigned) ? assigned : [],
            installedCounts.TryGetValue(item.Id, out var count) ? count : 0)).ToList();
    }

    private async Task<Dictionary<Guid, string>> LoadMediaHashesAsync(
        List<CatalogItem> items,
        CancellationToken cancellationToken)
    {
        var mediaIds = items
            .SelectMany(i => new[] { i.CoverMediaId, i.LogoMediaId })
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        if (mediaIds.Count == 0)
        {
            return [];
        }

        return await _db.MediaFiles.AsNoTracking()
            .Where(m => mediaIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => m.Sha256, cancellationToken)
            .ConfigureAwait(false);
    }

    private static List<string> DeserializeMatchers(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json, JsonDefaults.Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static List<Guid> DeduplicateIds(IReadOnlyList<Guid>? ids)
    {
        if (ids is null || ids.Count == 0)
        {
            return [];
        }

        return ids.Where(id => id != Guid.Empty).Distinct().ToList();
    }

    private static bool ContainsControlCharacters(string value)
    {
        foreach (var ch in value)
        {
            if (char.IsControl(ch))
            {
                return true;
            }
        }

        return false;
    }

    private readonly record struct ValidationResult(
        bool IsValid,
        string? Error,
        string? Name,
        string? LaunchCommand,
        string? LaunchArguments,
        IReadOnlyList<string>? Matchers,
        string? Description,
        string? Row)
    {
        public static ValidationResult Ok(
            string name,
            string launchCommand,
            string? launchArguments,
            IReadOnlyList<string> matchers,
            string description,
            string row)
            => new(true, null, name, launchCommand, launchArguments, matchers, description, row);

        public static ValidationResult Fail(string error)
            => new(false, error, null, null, null, null, null, null);
    }
}
