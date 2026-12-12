using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Underdome.Server.Agents;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Wake;

namespace Underdome.Server.Panel.Endpoints;

/// <summary>Endpoint REST di configurazione del pannello: tariffe, profili, impostazioni generali e sveglie WoL
/// (piano 020, par. 5.1; PN-12, PN-13, TR-01, TR-02, D-23, WL-02, FE-07, FE-08, NF-06, NF-09, SC-13, SC-14).</summary>
// Req: PN-12, PN-13, TR-01, TR-02, D-23, WL-02, FE-07, FE-08, NF-06, NF-09, SC-13, SC-14
public static class ConfigEndpoints
{
    public const long MinRateCentsPerHour = 1;
    public const long MaxRateCentsPerHour = 100_000;
    public const int MaxRateHistoryCount = 20;

    public const int MaxNameLength = 64;
    public const int MaxOverlayComboLength = 64;
    public const int MaxExcludedDevicesCount = 32;
    public const int MaxExcludedDeviceLength = 128;

    public const int MinBillingMinimumMinutes = 1;
    public const int MaxBillingMinimumMinutes = 480;
    public const int MinAccessRequestTimeoutSeconds = 30;
    public const int MaxAccessRequestTimeoutSeconds = 1800;
    public const int MinPanelInactivityMinutes = 1;
    public const int MaxPanelInactivityMinutes = 480;
    public const int MinWakeTimeoutSeconds = 30;
    public const int MaxWakeTimeoutSeconds = 900;

    private const long MaxRequestBytes = 16 * 1024;

    public static RouteGroupBuilder MapConfigEndpoints(this RouteGroupBuilder apiGroup)
    {
        ArgumentNullException.ThrowIfNull(apiGroup);

        // Tariffe e profilo per postazione
        apiGroup.MapGet("/stations/{id:guid}/rate", GetStationRateAsync)
            .RequireAuthorization(PanelAuthentication.OperatorPolicy);
        apiGroup.MapPut("/stations/{id:guid}/rate", UpdateStationRateAsync)
            .RequireAuthorization(PanelAuthentication.AdminPolicy);
        apiGroup.MapPut("/stations/{id:guid}/profile", AssignStationProfileAsync)
            .RequireAuthorization(PanelAuthentication.AdminPolicy);

        // Profili di postazione
        apiGroup.MapGet("/profiles", ListProfilesAsync)
            .RequireAuthorization(PanelAuthentication.OperatorPolicy);
        apiGroup.MapPut("/profiles/{id:guid}", UpdateProfileAsync)
            .RequireAuthorization(PanelAuthentication.AdminPolicy);

        // Impostazioni generali
        apiGroup.MapGet("/settings", GetSettingsAsync)
            .RequireAuthorization(PanelAuthentication.OperatorPolicy);
        apiGroup.MapPut("/settings", UpdateSettingsAsync)
            .RequireAuthorization(PanelAuthentication.AdminPolicy);

        // Sveglie programmate Wake-on-LAN
        var wakeSchedules = apiGroup.MapGroup("/wake-schedules");
        wakeSchedules.MapGet(string.Empty, ListWakeSchedulesAsync)
            .RequireAuthorization(PanelAuthentication.OperatorPolicy);
        wakeSchedules.MapPost(string.Empty, CreateWakeScheduleAsync)
            .RequireAuthorization(PanelAuthentication.AdminPolicy);
        wakeSchedules.MapPut("/{id:guid}", UpdateWakeScheduleAsync)
            .RequireAuthorization(PanelAuthentication.AdminPolicy);
        wakeSchedules.MapDelete("/{id:guid}", DeleteWakeScheduleAsync)
            .RequireAuthorization(PanelAuthentication.AdminPolicy);

        return apiGroup;
    }

    private static async Task<IResult> GetStationRateAsync(
        Guid id,
        UnderdomeDbContext db,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var stationExists = await db.Stations.AsNoTracking()
            .AnyAsync(s => s.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (!stationExists)
        {
            return Results.Json(new { error = "Postazione non trovata." }, statusCode: StatusCodes.Status404NotFound);
        }

        var now = time.GetUtcNow();
        var history = await db.StationRates.AsNoTracking()
            .Where(r => r.StationId == id)
            .OrderByDescending(r => r.EffectiveFrom)
            .ThenByDescending(r => r.Id)
            .Take(MaxRateHistoryCount)
            .Select(r => new StationRateEntryView(r.Id, r.CentsPerHour, r.EffectiveFrom, r.CreatedBy))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var current = history.FirstOrDefault(r => r.EffectiveFrom <= now) ?? history.FirstOrDefault();
        if (current is null)
        {
            return Results.Json(
                new { error = "Nessuna tariffa registrata per la postazione." },
                statusCode: StatusCodes.Status404NotFound);
        }

        return Results.Ok(new StationRateResponse(id, current.CentsPerHour, current.EffectiveFrom, history));
    }

    private static async Task<IResult> UpdateStationRateAsync(
        Guid id,
        HttpContext http,
        UnderdomeDbContext db,
        IAuditWriter audit,
        IStationConfigBuilder configBuilder,
        IPanelNotifier panelNotifier,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var (request, readError) = await ReadJsonAsync<UpdateStationRateRequest>(http, cancellationToken).ConfigureAwait(false);
        if (readError is not null || request?.CentsPerHour is null)
        {
            return readError ?? Results.Json(
                new { error = "Campo 'centsPerHour' obbligatorio." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        var centsPerHour = request.CentsPerHour.Value;
        if (centsPerHour < MinRateCentsPerHour || centsPerHour > MaxRateCentsPerHour)
        {
            return Results.Json(
                new { error = $"La tariffa deve essere compresa tra {MinRateCentsPerHour} e {MaxRateCentsPerHour} centesimi/ora." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        var station = await db.Stations.AsNoTracking()
            .Where(s => s.Id == id)
            .Select(s => new { s.Id, s.Number })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (station is null)
        {
            return Results.Json(new { error = "Postazione non trovata." }, statusCode: StatusCodes.Status404NotFound);
        }

        var now = time.GetUtcNow();
        var operatorId = PanelAuthentication.GetOperatorId(http.User);
        var actor = PanelAuthentication.GetOperatorActor(http.User);

        var latest = await db.StationRates.AsNoTracking()
            .Where(r => r.StationId == id)
            .OrderByDescending(r => r.EffectiveFrom)
            .ThenByDescending(r => r.Id)
            .Select(r => new { r.CentsPerHour, r.EffectiveFrom })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        // Non modifica mai righe esistenti (TR-01): garantisce unicita' su (StationId, EffectiveFrom).
        var effectiveFrom = latest is not null && latest.EffectiveFrom >= now
            ? latest.EffectiveFrom.AddTicks(1)
            : now;

        var rate = new StationRate
        {
            Id = Guid.CreateVersion7(now),
            StationId = id,
            CentsPerHour = centsPerHour,
            EffectiveFrom = effectiveFrom,
            CreatedBy = operatorId,
        };

        db.StationRates.Add(rate);
        await audit.WriteAsync(
            actor,
            AuditActions.StationRateUpdated,
            "Station",
            id.ToString(),
            new
            {
                stationNumber = station.Number,
                previousCentsPerHour = latest?.CentsPerHour,
                centsPerHour,
                effectiveFrom,
            },
            cancellationToken).ConfigureAwait(false);

        await configBuilder.NotifyStationAsync(id, effectiveFrom, cancellationToken).ConfigureAwait(false);
        await panelNotifier.NotifyStationChangedAsync(id, cancellationToken).ConfigureAwait(false);

        return Results.Ok(new StationRateUpdatedView(rate.Id, id, rate.CentsPerHour, rate.EffectiveFrom, rate.CreatedBy));
    }

    private static async Task<IResult> AssignStationProfileAsync(
        Guid id,
        HttpContext http,
        UnderdomeDbContext db,
        IAuditWriter audit,
        IStationConfigBuilder configBuilder,
        IPanelNotifier panelNotifier,
        CancellationToken cancellationToken)
    {
        var (request, readError) = await ReadJsonAsync<AssignStationProfileRequest>(http, cancellationToken).ConfigureAwait(false);
        if (readError is not null || request?.ProfileId is null || request.ProfileId.Value == Guid.Empty)
        {
            return readError ?? Results.Json(
                new { error = "Campo 'profileId' obbligatorio e valido." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        string? normalizedDisplayName = null;
        if (request.DisplayName is not null)
        {
            if (!TryValidateLabel(request.DisplayName, MaxNameLength, "displayName", out normalizedDisplayName, out var nameError))
            {
                return Results.Json(new { error = nameError }, statusCode: StatusCodes.Status400BadRequest);
            }
        }

        var station = await db.Stations
            .SingleOrDefaultAsync(s => s.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (station is null)
        {
            return Results.Json(new { error = "Postazione non trovata." }, statusCode: StatusCodes.Status404NotFound);
        }

        var profile = await db.StationProfiles.AsNoTracking()
            .Where(p => p.Id == request.ProfileId.Value)
            .Select(p => new { p.Id, p.Name })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (profile is null)
        {
            return Results.Json(new { error = "Profilo non trovato." }, statusCode: StatusCodes.Status400BadRequest);
        }

        var previousProfileId = station.ProfileId;
        var previousDisplayName = station.DisplayName;

        station.ProfileId = profile.Id;
        if (normalizedDisplayName is not null)
        {
            station.DisplayName = normalizedDisplayName;
        }

        var actor = PanelAuthentication.GetOperatorActor(http.User);
        await audit.WriteAsync(
            actor,
            AuditActions.StationProfileAssigned,
            "Station",
            id.ToString(),
            new
            {
                stationNumber = station.Number,
                previousProfileId,
                profileId = station.ProfileId,
                profileName = profile.Name,
                previousDisplayName,
                displayName = station.DisplayName,
            },
            cancellationToken).ConfigureAwait(false);

        await configBuilder.NotifyStationAsync(id, cancellationToken: cancellationToken).ConfigureAwait(false);
        await panelNotifier.NotifyStationChangedAsync(id, cancellationToken).ConfigureAwait(false);

        return Results.Ok(new StationProfileAssignmentView(
            station.Id,
            station.Number,
            station.DisplayName,
            station.ProfileId,
            profile.Name));
    }

    private static async Task<IResult> ListProfilesAsync(
        UnderdomeDbContext db,
        CancellationToken cancellationToken)
    {
        var profiles = await db.StationProfiles.AsNoTracking()
            .OrderBy(p => p.Name)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var views = profiles.Select(ToProfileView).ToList();
        return Results.Ok(views);
    }

    private static async Task<IResult> UpdateProfileAsync(
        Guid id,
        HttpContext http,
        UnderdomeDbContext db,
        IAuditWriter audit,
        IStationConfigBuilder configBuilder,
        IPanelNotifier panelNotifier,
        CancellationToken cancellationToken)
    {
        var (request, readError) = await ReadJsonAsync<UpdateProfileRequest>(http, cancellationToken).ConfigureAwait(false);
        if (readError is not null || request is null)
        {
            return readError ?? Results.Json(
                new { error = "Corpo della richiesta mancante." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        if (!TryValidateLabel(request.Name, MaxNameLength, "name", out var normalizedName, out var nameError))
        {
            return Results.Json(new { error = nameError }, statusCode: StatusCodes.Status400BadRequest);
        }

        if (!TryValidateLabel(request.OverlayCombo, MaxOverlayComboLength, "overlayCombo", out var normalizedOverlay, out var overlayError))
        {
            return Results.Json(new { error = overlayError }, statusCode: StatusCodes.Status400BadRequest);
        }

        if (!TryValidateExcludedInputDevices(request.ExcludedInputDevices, out var normalizedDevices, out var devicesError))
        {
            return Results.Json(new { error = devicesError }, statusCode: StatusCodes.Status400BadRequest);
        }

        var profile = await db.StationProfiles
            .SingleOrDefaultAsync(p => p.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (profile is null)
        {
            return Results.Json(new { error = "Profilo non trovato." }, statusCode: StatusCodes.Status404NotFound);
        }

        var otherNames = await db.StationProfiles.AsNoTracking()
            .Where(p => p.Id != id)
            .Select(p => p.Name)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (otherNames.Any(n => string.Equals(n, normalizedName, StringComparison.OrdinalIgnoreCase)))
        {
            return Results.Json(
                new { error = "Esiste gia' un altro profilo con questo nome." },
                statusCode: StatusCodes.Status409Conflict);
        }

        var previousName = profile.Name;
        var previousOverlay = profile.OverlayCombo;

        profile.Name = normalizedName!;
        profile.OverlayCombo = normalizedOverlay!;
        profile.ExcludedInputDevicesJson = JsonSerializer.Serialize(normalizedDevices, JsonDefaults.Options);

        var actor = PanelAuthentication.GetOperatorActor(http.User);
        await audit.WriteAsync(
            actor,
            AuditActions.StationProfileUpdated,
            "StationProfile",
            id.ToString(),
            new
            {
                previousName,
                name = profile.Name,
                previousOverlayCombo = previousOverlay,
                overlayCombo = profile.OverlayCombo,
                excludedInputDevices = normalizedDevices,
            },
            cancellationToken).ConfigureAwait(false);

        var affectedStationIds = await db.Stations.AsNoTracking()
            .Where(s => s.ProfileId == id)
            .Select(s => s.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        await configBuilder.NotifyStationsAsync(affectedStationIds, cancellationToken: cancellationToken).ConfigureAwait(false);
        foreach (var stationId in affectedStationIds)
        {
            await panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
        }

        return Results.Ok(ToProfileView(profile));
    }

    private static async Task<IResult> GetSettingsAsync(
        ISettingsStore settings,
        CancellationToken cancellationToken)
    {
        var view = await ReadSettingsViewAsync(settings, cancellationToken).ConfigureAwait(false);
        return Results.Ok(view);
    }

    private static async Task<IResult> UpdateSettingsAsync(
        HttpContext http,
        UnderdomeDbContext db,
        ISettingsStore settingsStore,
        IAuditWriter audit,
        IStationConfigBuilder configBuilder,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaxRequestBytes;
        }

        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or BadHttpRequestException)
        {
            return Results.Json(new { error = "Corpo della richiesta non valido." }, statusCode: StatusCodes.Status400BadRequest);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Results.Json(new { error = "Il corpo della richiesta deve essere un oggetto JSON." }, statusCode: StatusCodes.Status400BadRequest);
            }

            if (!TryParseSettingsPatch(document.RootElement, out var updates, out var parseError))
            {
                return Results.Json(new { error = parseError }, statusCode: StatusCodes.Status400BadRequest);
            }

            var keys = updates.Keys.ToList();
            var entities = await db.Settings
                .Where(s => keys.Contains(s.Key))
                .ToDictionaryAsync(s => s.Key, StringComparer.Ordinal, cancellationToken)
                .ConfigureAwait(false);

            var now = time.GetUtcNow();
            var operatorId = PanelAuthentication.GetOperatorId(http.User);
            var actor = PanelAuthentication.GetOperatorActor(http.User);

            var changes = new Dictionary<string, object>(StringComparer.Ordinal);
            var billingMinimumChanged = false;

            foreach (var (key, newValue) in updates)
            {
                if (!entities.TryGetValue(key, out var entity))
                {
                    entity = new Setting
                    {
                        Key = key,
                        Value = newValue,
                        UpdatedAt = now,
                        UpdatedBy = operatorId,
                    };
                    db.Settings.Add(entity);
                    changes[key] = new { oldValue = (string?)null, newValue };
                    if (string.Equals(key, SettingKeys.BillingMinimumMinutes, StringComparison.Ordinal))
                    {
                        billingMinimumChanged = true;
                    }
                }
                else
                {
                    var oldValue = entity.Value;
                    if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
                    {
                        if (string.Equals(key, SettingKeys.BillingMinimumMinutes, StringComparison.Ordinal))
                        {
                            billingMinimumChanged = true;
                        }

                        changes[key] = new { oldValue, newValue };
                    }

                    entity.Value = newValue;
                    entity.UpdatedAt = now;
                    entity.UpdatedBy = operatorId;
                }
            }

            await audit.WriteAsync(
                actor,
                AuditActions.SettingsUpdated,
                "Settings",
                "global",
                new { updatedKeys = keys, changes },
                cancellationToken).ConfigureAwait(false);

            if (billingMinimumChanged)
            {
                await configBuilder.NotifyAllOnlineAsync(now, cancellationToken).ConfigureAwait(false);
            }

            var view = await ReadSettingsViewAsync(settingsStore, cancellationToken).ConfigureAwait(false);
            return Results.Ok(view);
        }
    }

    private static async Task<IResult> ListWakeSchedulesAsync(
        UnderdomeDbContext db,
        CancellationToken cancellationToken)
    {
        var schedules = await db.WakeSchedules.AsNoTracking()
            .OrderBy(w => w.LocalTime)
            .ThenBy(w => w.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var views = schedules.Select(ToWakeScheduleView).ToList();
        return Results.Ok(views);
    }

    private static async Task<IResult> CreateWakeScheduleAsync(
        HttpContext http,
        UnderdomeDbContext db,
        IAuditWriter audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var (request, readError) = await ReadJsonAsync<WakeScheduleRequest>(http, cancellationToken).ConfigureAwait(false);
        if (readError is not null || request is null)
        {
            return readError ?? Results.Json(new { error = "Corpo della richiesta mancante." }, statusCode: StatusCodes.Status400BadRequest);
        }

        var (validated, validationError) = await ValidateWakeScheduleAsync(request, db, cancellationToken).ConfigureAwait(false);
        if (validationError is not null || validated is null)
        {
            return Results.Json(new { error = validationError }, statusCode: StatusCodes.Status400BadRequest);
        }

        var now = time.GetUtcNow();
        var schedule = new WakeSchedule
        {
            Id = Guid.CreateVersion7(now),
            StationIdsJson = JsonSerializer.Serialize(validated.StationIds, JsonDefaults.Options),
            LocalTime = validated.LocalTime,
            DaysOfWeek = validated.DaysOfWeek,
            IsEnabled = validated.IsEnabled,
            ThenMaintenance = validated.ThenMaintenance,
            LastFiredAt = null,
        };

        db.WakeSchedules.Add(schedule);
        var actor = PanelAuthentication.GetOperatorActor(http.User);
        await audit.WriteAsync(
            actor,
            AuditActions.WakeScheduleCreated,
            "WakeSchedule",
            schedule.Id.ToString(),
            new
            {
                localTime = schedule.LocalTime.ToString("HH:mm", CultureInfo.InvariantCulture),
                daysOfWeek = schedule.DaysOfWeek,
                isEnabled = schedule.IsEnabled,
                thenMaintenance = schedule.ThenMaintenance,
                stationIds = validated.StationIds,
            },
            cancellationToken).ConfigureAwait(false);

        var view = ToWakeScheduleView(schedule);
        return Results.Created($"/api/wake-schedules/{schedule.Id:D}", view);
    }

    private static async Task<IResult> UpdateWakeScheduleAsync(
        Guid id,
        HttpContext http,
        UnderdomeDbContext db,
        IAuditWriter audit,
        CancellationToken cancellationToken)
    {
        var (request, readError) = await ReadJsonAsync<WakeScheduleRequest>(http, cancellationToken).ConfigureAwait(false);
        if (readError is not null || request is null)
        {
            return readError ?? Results.Json(new { error = "Corpo della richiesta mancante." }, statusCode: StatusCodes.Status400BadRequest);
        }

        var (validated, validationError) = await ValidateWakeScheduleAsync(request, db, cancellationToken).ConfigureAwait(false);
        if (validationError is not null || validated is null)
        {
            return Results.Json(new { error = validationError }, statusCode: StatusCodes.Status400BadRequest);
        }

        var schedule = await db.WakeSchedules
            .SingleOrDefaultAsync(w => w.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (schedule is null)
        {
            return Results.Json(new { error = "Sveglia programmata non trovata." }, statusCode: StatusCodes.Status404NotFound);
        }

        schedule.StationIdsJson = JsonSerializer.Serialize(validated.StationIds, JsonDefaults.Options);
        schedule.LocalTime = validated.LocalTime;
        schedule.DaysOfWeek = validated.DaysOfWeek;
        schedule.IsEnabled = validated.IsEnabled;
        schedule.ThenMaintenance = validated.ThenMaintenance;

        var actor = PanelAuthentication.GetOperatorActor(http.User);
        await audit.WriteAsync(
            actor,
            AuditActions.WakeScheduleUpdated,
            "WakeSchedule",
            schedule.Id.ToString(),
            new
            {
                localTime = schedule.LocalTime.ToString("HH:mm", CultureInfo.InvariantCulture),
                daysOfWeek = schedule.DaysOfWeek,
                isEnabled = schedule.IsEnabled,
                thenMaintenance = schedule.ThenMaintenance,
                stationIds = validated.StationIds,
            },
            cancellationToken).ConfigureAwait(false);

        return Results.Ok(ToWakeScheduleView(schedule));
    }

    private static async Task<IResult> DeleteWakeScheduleAsync(
        Guid id,
        HttpContext http,
        UnderdomeDbContext db,
        IAuditWriter audit,
        CancellationToken cancellationToken)
    {
        var schedule = await db.WakeSchedules
            .SingleOrDefaultAsync(w => w.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (schedule is null)
        {
            return Results.Json(new { error = "Sveglia programmata non trovata." }, statusCode: StatusCodes.Status404NotFound);
        }

        var localTime = schedule.LocalTime.ToString("HH:mm", CultureInfo.InvariantCulture);
        var daysOfWeek = schedule.DaysOfWeek;

        db.WakeSchedules.Remove(schedule);
        var actor = PanelAuthentication.GetOperatorActor(http.User);
        await audit.WriteAsync(
            actor,
            AuditActions.WakeScheduleDeleted,
            "WakeSchedule",
            id.ToString(),
            new { localTime, daysOfWeek },
            cancellationToken).ConfigureAwait(false);

        return Results.NoContent();
    }

    private static async Task<PanelSettingsView> ReadSettingsViewAsync(
        ISettingsStore settings,
        CancellationToken cancellationToken)
    {
        var billingMinimumMinutes = await settings.GetIntAsync(SettingKeys.BillingMinimumMinutes, cancellationToken).ConfigureAwait(false);
        var accessRequestTimeoutSeconds = await settings.GetIntAsync(SettingKeys.AccessRequestTimeoutSeconds, cancellationToken).ConfigureAwait(false);
        var panelInactivityMinutes = await settings.GetIntAsync(SettingKeys.PanelInactivityMinutes, cancellationToken).ConfigureAwait(false);
        var alertsSessionHourly = await settings.GetBoolAsync(SettingKeys.AlertsSessionHourly, cancellationToken).ConfigureAwait(false);
        var wakeTimeoutSeconds = await settings.GetIntAsync(SettingKeys.WakeTimeoutSeconds, cancellationToken).ConfigureAwait(false);
        var catalogVersion = await settings.GetIntAsync(SettingKeys.CatalogVersion, cancellationToken).ConfigureAwait(false);

        return new PanelSettingsView(
            billingMinimumMinutes,
            accessRequestTimeoutSeconds,
            panelInactivityMinutes,
            alertsSessionHourly,
            wakeTimeoutSeconds,
            catalogVersion);
    }

    private static bool TryParseSettingsPatch(
        JsonElement root,
        out Dictionary<string, string> updates,
        out string? error)
    {
        updates = new Dictionary<string, string>(StringComparer.Ordinal);
        error = null;

        foreach (var property in root.EnumerateObject())
        {
            string settingKey;
            string serializedValue;

            if (string.Equals(property.Name, "billingMinimumMinutes", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryReadIntInRange(property.Value, MinBillingMinimumMinutes, MaxBillingMinimumMinutes, out var value))
                {
                    error = $"'billingMinimumMinutes' deve essere un intero compreso tra {MinBillingMinimumMinutes} e {MaxBillingMinimumMinutes}.";
                    return false;
                }

                settingKey = SettingKeys.BillingMinimumMinutes;
                serializedValue = value.ToString(CultureInfo.InvariantCulture);
            }
            else if (string.Equals(property.Name, "accessRequestTimeoutSeconds", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryReadIntInRange(property.Value, MinAccessRequestTimeoutSeconds, MaxAccessRequestTimeoutSeconds, out var value))
                {
                    error = $"'accessRequestTimeoutSeconds' deve essere un intero compreso tra {MinAccessRequestTimeoutSeconds} e {MaxAccessRequestTimeoutSeconds}.";
                    return false;
                }

                settingKey = SettingKeys.AccessRequestTimeoutSeconds;
                serializedValue = value.ToString(CultureInfo.InvariantCulture);
            }
            else if (string.Equals(property.Name, "panelInactivityMinutes", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryReadIntInRange(property.Value, MinPanelInactivityMinutes, MaxPanelInactivityMinutes, out var value))
                {
                    error = $"'panelInactivityMinutes' deve essere un intero compreso tra {MinPanelInactivityMinutes} e {MaxPanelInactivityMinutes}.";
                    return false;
                }

                settingKey = SettingKeys.PanelInactivityMinutes;
                serializedValue = value.ToString(CultureInfo.InvariantCulture);
            }
            else if (string.Equals(property.Name, "wakeTimeoutSeconds", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryReadIntInRange(property.Value, MinWakeTimeoutSeconds, MaxWakeTimeoutSeconds, out var value))
                {
                    error = $"'wakeTimeoutSeconds' deve essere un intero compreso tra {MinWakeTimeoutSeconds} e {MaxWakeTimeoutSeconds}.";
                    return false;
                }

                settingKey = SettingKeys.WakeTimeoutSeconds;
                serializedValue = value.ToString(CultureInfo.InvariantCulture);
            }
            else if (string.Equals(property.Name, "alertsSessionHourly", StringComparison.OrdinalIgnoreCase))
            {
                if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    error = "'alertsSessionHourly' deve essere un valore booleano.";
                    return false;
                }

                settingKey = SettingKeys.AlertsSessionHourly;
                serializedValue = property.Value.GetBoolean() ? "true" : "false";
            }
            else
            {
                error = $"Chiave di configurazione non ammessa: '{property.Name}'.";
                return false;
            }

            if (!updates.TryAdd(settingKey, serializedValue))
            {
                error = $"Chiave duplicata nella richiesta: '{property.Name}'.";
                return false;
            }
        }

        if (updates.Count == 0)
        {
            error = "Specificare almeno una impostazione da aggiornare.";
            return false;
        }

        return true;
    }

    private static bool TryReadIntInRange(JsonElement element, int min, int max, out int value)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value) && value >= min && value <= max)
        {
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryValidateLabel(
        string? raw,
        int maxLength,
        string fieldName,
        out string? normalized,
        out string? error)
    {
        normalized = null;
        error = null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = $"Il campo '{fieldName}' e' obbligatorio.";
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length == 0 || trimmed.Length > maxLength)
        {
            error = $"Il campo '{fieldName}' deve avere tra 1 e {maxLength} caratteri.";
            return false;
        }

        if (ContainsControlChar(trimmed))
        {
            error = $"Il campo '{fieldName}' non puo' contenere caratteri di controllo.";
            return false;
        }

        normalized = trimmed;
        return true;
    }

    private static bool TryValidateExcludedInputDevices(
        IReadOnlyList<string>? devices,
        out List<string> normalized,
        out string? error)
    {
        normalized = [];
        error = null;

        if (devices is null)
        {
            return true;
        }

        if (devices.Count > MaxExcludedDevicesCount)
        {
            error = $"excludedInputDevices puo' contenere al massimo {MaxExcludedDevicesCount} voci.";
            return false;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in devices)
        {
            if (string.IsNullOrWhiteSpace(item))
            {
                error = "Ogni voce di excludedInputDevices deve essere non vuota.";
                return false;
            }

            var trimmed = item.Trim();
            if (trimmed.Length > MaxExcludedDeviceLength)
            {
                error = $"Ogni voce di excludedInputDevices puo' avere al massimo {MaxExcludedDeviceLength} caratteri.";
                return false;
            }

            if (ContainsControlChar(trimmed))
            {
                error = "excludedInputDevices non puo' contenere caratteri di controllo.";
                return false;
            }

            if (seen.Add(trimmed))
            {
                normalized.Add(trimmed);
            }
        }

        return true;
    }

    private static async Task<(ValidatedWakeSchedule? Value, string? Error)> ValidateWakeScheduleAsync(
        WakeScheduleRequest request,
        UnderdomeDbContext db,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.LocalTime)
            || !TimeOnly.TryParseExact(
                request.LocalTime.Trim(),
                "HH:mm",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var localTime))
        {
            return (null, "Campo 'localTime' obbligatorio nel formato HH:mm (es. 09:30).");
        }

        if (request.DaysOfWeek is null
            || request.DaysOfWeek.Value < 1
            || request.DaysOfWeek.Value > (int)WakeDaysOfWeek.All)
        {
            return (null, "Campo 'daysOfWeek' obbligatorio: maschera intera compresa tra 1 e 127.");
        }

        var normalizedStationIds = new List<Guid>();
        if (request.StationIds is { Count: > 0 })
        {
            var seen = new HashSet<Guid>();
            foreach (var stationId in request.StationIds)
            {
                if (stationId == Guid.Empty)
                {
                    return (null, "stationIds contiene un identificativo vuoto.");
                }

                if (seen.Add(stationId))
                {
                    normalizedStationIds.Add(stationId);
                }
            }

            var existingCount = await db.Stations.AsNoTracking()
                .CountAsync(s => normalizedStationIds.Contains(s.Id), cancellationToken)
                .ConfigureAwait(false);
            if (existingCount != normalizedStationIds.Count)
            {
                return (null, "Una o piu' postazioni indicate in stationIds non esistono.");
            }
        }

        return (new ValidatedWakeSchedule(
            normalizedStationIds,
            localTime,
            request.DaysOfWeek.Value,
            request.IsEnabled ?? true,
            request.ThenMaintenance ?? false), null);
    }

    private static StationProfileView ToProfileView(StationProfile profile)
    {
        IReadOnlyList<string> excluded;
        try
        {
            excluded = JsonSerializer.Deserialize<List<string>>(profile.ExcludedInputDevicesJson, JsonDefaults.Options) ?? [];
        }
        catch (JsonException)
        {
            excluded = [];
        }

        return new StationProfileView(profile.Id, profile.Name, profile.OverlayCombo, excluded);
    }

    private static WakeScheduleView ToWakeScheduleView(WakeSchedule schedule)
    {
        IReadOnlyList<Guid> stationIds;
        try
        {
            stationIds = JsonSerializer.Deserialize<List<Guid>>(schedule.StationIdsJson, JsonDefaults.Options) ?? [];
        }
        catch (JsonException)
        {
            stationIds = [];
        }

        return new WakeScheduleView(
            schedule.Id,
            stationIds,
            schedule.LocalTime.ToString("HH:mm", CultureInfo.InvariantCulture),
            schedule.DaysOfWeek,
            schedule.IsEnabled,
            schedule.ThenMaintenance,
            schedule.LastFiredAt);
    }

    private static bool ContainsControlChar(string value)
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

    private static async Task<(T? Body, IResult? Error)> ReadJsonAsync<T>(HttpContext http, CancellationToken cancellationToken)
        where T : class
    {
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaxRequestBytes;
        }

        try
        {
            var body = await JsonSerializer.DeserializeAsync<T>(http.Request.Body, JsonDefaults.Options, cancellationToken)
                .ConfigureAwait(false);
            return (body, null);
        }
        catch (Exception ex) when (ex is JsonException or BadHttpRequestException)
        {
            return (null, Results.Json(new { error = "Corpo della richiesta non valido." }, statusCode: StatusCodes.Status400BadRequest));
        }
    }

    private sealed record UpdateStationRateRequest(long? CentsPerHour);

    private sealed record AssignStationProfileRequest(Guid? ProfileId, string? DisplayName);

    private sealed record UpdateProfileRequest(string? Name, string? OverlayCombo, IReadOnlyList<string>? ExcludedInputDevices);

    private sealed record WakeScheduleRequest(
        IReadOnlyList<Guid>? StationIds,
        string? LocalTime,
        int? DaysOfWeek,
        bool? IsEnabled,
        bool? ThenMaintenance);

    private sealed record ValidatedWakeSchedule(
        IReadOnlyList<Guid> StationIds,
        TimeOnly LocalTime,
        int DaysOfWeek,
        bool IsEnabled,
        bool ThenMaintenance);

    public sealed record StationRateEntryView(
        Guid Id,
        long CentsPerHour,
        DateTimeOffset EffectiveFrom,
        Guid? CreatedBy);

    public sealed record StationRateResponse(
        Guid StationId,
        long CentsPerHour,
        DateTimeOffset EffectiveFrom,
        IReadOnlyList<StationRateEntryView> History);

    public sealed record StationRateUpdatedView(
        Guid Id,
        Guid StationId,
        long CentsPerHour,
        DateTimeOffset EffectiveFrom,
        Guid? CreatedBy);

    public sealed record StationProfileAssignmentView(
        Guid Id,
        int Number,
        string DisplayName,
        Guid ProfileId,
        string ProfileName);

    public sealed record StationProfileView(
        Guid Id,
        string Name,
        string OverlayCombo,
        IReadOnlyList<string> ExcludedInputDevices);

    public sealed record PanelSettingsView(
        int BillingMinimumMinutes,
        int AccessRequestTimeoutSeconds,
        int PanelInactivityMinutes,
        bool AlertsSessionHourly,
        int WakeTimeoutSeconds,
        long CatalogVersion);

    public sealed record WakeScheduleView(
        Guid Id,
        IReadOnlyList<Guid> StationIds,
        string LocalTime,
        int DaysOfWeek,
        bool IsEnabled,
        bool ThenMaintenance,
        DateTimeOffset? LastFiredAt);
}
