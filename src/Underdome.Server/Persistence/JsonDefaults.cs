using System.Text.Json;

namespace Underdome.Server.Persistence;

/// <summary>Opzioni JSON condivise per <c>PayloadJson</c>/<c>DetailsJson</c> (piano 009, par. 5.3).
/// Mai PIN, token, codici o credenziali nei dettagli.</summary>
public static class JsonDefaults
{
    /// <summary>Opzioni in sola lettura (camelCase, come il protocollo).</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    /// <summary>Serializza i dettagli; <c>null</c> resta <c>null</c>.</summary>
    public static string? Serialize(object? value)
        => value is null ? null : JsonSerializer.Serialize(value, value.GetType(), Options);

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
