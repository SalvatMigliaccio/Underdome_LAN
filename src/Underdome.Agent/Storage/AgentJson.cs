using System.Text.Json;

namespace Underdome.Agent.Storage;

/// <summary>Opzioni JSON dell'agente per i payload salvati nel journal e per i file di impostazioni: come il protocollo
/// (nomi camelCase, enum numerici, discriminatore <c>kind</c> dei payload polimorfici).</summary>
internal static class AgentJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
