using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Underdome.Server.Time;

/// <summary>Sezione <c>Server</c>: fuso orario della sala (orari salvati in UTC, mostrati e
/// programmati in questo fuso). Definita dal piano 015 in modo compatibile con il piano 014
/// (<c>Server:TimeZone</c> = <c>Europe/Rome</c>, <see cref="TimeZoneInfo.FindSystemTimeZoneById"/>).</summary>
// Req: NF-09, SV-03, WL-02
public sealed class ServerOptions
{
    public const string SectionName = "Server";

    /// <summary>ID IANA (es. <c>Europe/Rome</c>), risolto con ICU anche su Windows.</summary>
    public string TimeZone { get; set; } = string.Empty;
}

/// <summary>Il fuso della sala risolto una volta sola e le conversioni locali usate dagli orari
/// programmati (ora legale: ora inesistente → primo minuto valido, ora doppia → prima occorrenza).</summary>
// Req: SV-03, WL-02
public sealed class ServerTimeZone
{
    public ServerTimeZone(IOptions<ServerOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);
    }

    public TimeZoneInfo Zone { get; }

    /// <summary>L'istante UTC espresso nell'ora della sala.</summary>
    public DateTimeOffset ToLocal(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, Zone);

    /// <summary>Istante UTC di un orario locale (senza fuso). Ora inesistente (passaggio all'ora legale)
    /// → primo minuto valido successivo; ora doppia (ritorno all'ora solare) → prima occorrenza.</summary>
    public DateTimeOffset ToUtc(DateTime localTime) => ToUtc(localTime, Zone);

    /// <inheritdoc cref="ToUtc(DateTime)"/>
    public static DateTimeOffset ToUtc(DateTime localTime, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var local = DateTime.SpecifyKind(localTime, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            // Il salto e' di minuti interi: si avanza fino al primo minuto che esiste.
            local = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0, DateTimeKind.Unspecified);
            do
            {
                local = local.AddMinutes(1);
            }
            while (zone.IsInvalidTime(local));
        }

        var offset = zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Max() // offset maggiore = istante UTC piu' vicino = prima occorrenza
            : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}

/// <summary>Valida <c>Server:TimeZone</c> all'avvio: un ID sconosciuto impedisce l'avvio (codice 3).</summary>
public sealed class ServerOptionsValidator : IValidateOptions<ServerOptions>
{
    public ValidateOptionsResult Validate(string? name, ServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.TimeZone))
        {
            return ValidateOptionsResult.Fail("NF-09: Server:TimeZone e' obbligatorio.");
        }

        return TimeZoneInfo.TryFindSystemTimeZoneById(options.TimeZone, out _)
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail($"NF-09: Server:TimeZone '{options.TimeZone}' non e' un fuso orario conosciuto.");
    }
}

public static class ServerTimeServiceCollectionExtensions
{
    /// <summary>Registra <see cref="ServerOptions"/> e <see cref="ServerTimeZone"/>; si puo' chiamare
    /// piu' volte (backup, sveglie del piano 014).</summary>
    // Req: NF-09
    public static IServiceCollection AddUnderdomeServerTimeZone(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (services.Any(d => d.ServiceType == typeof(ServerTimeZone)))
        {
            return services;
        }

        services.AddOptions<ServerOptions>()
            .Bind(configuration.GetSection(ServerOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ServerOptions>, ServerOptionsValidator>());
        services.AddSingleton<ServerTimeZone>();
        return services;
    }
}
