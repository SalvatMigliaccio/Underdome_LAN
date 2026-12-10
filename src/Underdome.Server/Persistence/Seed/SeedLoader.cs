using System.Globalization;
using System.Text.Json;

namespace Underdome.Server.Persistence.Seed;

/// <summary>Legge e valida <c>seed.json</c> (piano 009, par. 5.6): almeno una postazione, numeri unici,
/// profili esistenti, tariffe non negative, chiavi obbligatorie presenti e convertibili.</summary>
// Req: NF-09, D-01, D-06
public static class SeedLoader
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    /// <summary>Restituisce il documento valido o lancia <see cref="SeedValidationException"/> con tutti gli errori.</summary>
    public static async Task<SeedDocument> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new SeedValidationException(path, ["file non trovato"]);
        }

        SeedDocument? document;
        try
        {
            var stream = File.OpenRead(path);
            await using (stream.ConfigureAwait(false))
            {
                document = await JsonSerializer.DeserializeAsync<SeedDocument>(stream, Options, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (JsonException ex)
        {
            throw new SeedValidationException(path, [$"JSON non valido: {ex.Message}"]);
        }

        if (document is null)
        {
            throw new SeedValidationException(path, ["documento vuoto"]);
        }

        var errors = Validate(document);
        return errors.Count == 0 ? document : throw new SeedValidationException(path, errors);
    }

    /// <summary>Errori del documento; lista vuota = valido.</summary>
    public static IReadOnlyList<string> Validate(SeedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var errors = new List<string>();

        var profiles = document.Profiles ?? [];
        var profileNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var profile in profiles)
        {
            if (string.IsNullOrWhiteSpace(profile.Name))
            {
                errors.Add("profilo senza nome");
                continue;
            }

            if (!profileNames.Add(profile.Name))
            {
                errors.Add($"profilo ripetuto: '{profile.Name}'");
            }

            if (string.IsNullOrWhiteSpace(profile.OverlayCombo))
            {
                errors.Add($"profilo '{profile.Name}' senza overlayCombo");
            }
        }

        var stations = document.Stations ?? [];
        if (stations.Count == 0)
        {
            errors.Add("nessuna postazione");
        }

        var numbers = new HashSet<int>();
        foreach (var station in stations)
        {
            if (station.Number is not { } number || number <= 0)
            {
                errors.Add("postazione senza numero positivo");
                continue;
            }

            if (!numbers.Add(number))
            {
                errors.Add($"numero di postazione ripetuto: {number}");
            }

            if (string.IsNullOrWhiteSpace(station.DisplayName))
            {
                errors.Add($"postazione {number} senza displayName");
            }

            if (string.IsNullOrWhiteSpace(station.Profile) || !profileNames.Contains(station.Profile))
            {
                errors.Add($"postazione {number}: profilo inesistente '{station.Profile}'");
            }

            if (station.CentsPerHour is not { } cents || cents < 0)
            {
                errors.Add($"postazione {number}: centsPerHour mancante o negativo");
            }
        }

        var settings = document.Settings ?? new Dictionary<string, string>();
        foreach (var key in SettingKeys.IntegerKeys)
        {
            if (!settings.TryGetValue(key, out var value))
            {
                errors.Add($"impostazione mancante: '{key}'");
            }
            else if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                errors.Add($"impostazione '{key}': atteso intero non negativo");
            }
        }

        foreach (var key in SettingKeys.BooleanKeys)
        {
            if (!settings.TryGetValue(key, out var value))
            {
                errors.Add($"impostazione mancante: '{key}'");
            }
            else if (!bool.TryParse(value, out _))
            {
                errors.Add($"impostazione '{key}': atteso true o false");
            }
        }

        return errors;
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = false,
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}

/// <summary><c>seed.json</c> non valido: il server non parte (piano 009, criterio 3 bis).</summary>
public sealed class SeedValidationException : Exception
{
    public SeedValidationException(string path, IReadOnlyList<string> errors)
        : base($"seed.json non valido ({path}): {string.Join("; ", errors ?? [])}")
    {
        Errors = errors ?? [];
    }

    public SeedValidationException()
        : this(string.Empty, [])
    {
    }

    public SeedValidationException(string message)
        : base(message)
    {
        Errors = [];
    }

    public SeedValidationException(string message, Exception innerException)
        : base(message, innerException)
    {
        Errors = [];
    }

    public IReadOnlyList<string> Errors { get; }
}
