namespace Underdome.Server.Persistence.Seed;

/// <summary>Contenuto di <c>seed.json</c> (piano 009, par. 5.6). Solo dati di configurazione pubblici.</summary>
public sealed class SeedDocument
{
    public IReadOnlyList<SeedProfile>? Profiles { get; init; }

    public IReadOnlyList<SeedStation>? Stations { get; init; }

    public IReadOnlyDictionary<string, string>? Settings { get; init; }
}

public sealed class SeedProfile
{
    public string? Name { get; init; }

    public string? OverlayCombo { get; init; }

    public IReadOnlyList<string>? ExcludedInputDevices { get; init; }
}

public sealed class SeedStation
{
    public int? Number { get; init; }

    public string? DisplayName { get; init; }

    public string? Profile { get; init; }

    public long? CentsPerHour { get; init; }
}
