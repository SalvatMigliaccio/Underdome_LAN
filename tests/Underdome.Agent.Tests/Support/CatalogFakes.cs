using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Underdome.Agent.Catalog;
using Underdome.Agent.Connection;
using Underdome.Agent.Identity;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Tests.Support;

/// <summary>Server HTTP finto (piano 039): risposte per percorso, richieste registrate.</summary>
internal sealed class FakeAgentHttp : IAgentHttpClient
{
    public ConcurrentDictionary<string, Func<HttpResponseMessage>> Routes { get; } = new(StringComparer.Ordinal);

    public ConcurrentQueue<string> Requests { get; } = new();

    public Task<HttpResponseMessage> GetAsync(string relativePath, CancellationToken cancellationToken)
    {
        Requests.Enqueue(relativePath);
        return Task.FromResult(Routes.TryGetValue(relativePath, out var route) ? route() : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    public void SetCatalog(long version, params AgentCatalogItem[] items) =>
        Routes[AgentProtocol.CatalogPath] = () => Json(new AgentCatalogResponse(version, items));

    public void SetMedia(string sha, byte[] data) =>
        Routes[$"{AgentProtocol.MediaPathPrefix}/{sha}"] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };

    public static HttpResponseMessage Json<T>(T value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value, JsonSerializerOptions.Web), System.Text.Encoding.UTF8, "application/json") };
}

internal sealed class FakeAccounts(SecurityIdentifier? sid) : IClientAccountResolver
{
    public SecurityIdentifier? TryResolveClientSid() => sid;
}

internal sealed class FakeFileProbe : IFileProbe
{
    public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> Directories { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool FileExists(string path) => Files.Contains(path);

    public bool DirectoryExists(string path) => Directories.Contains(path);
}

internal sealed class FakeProtocols : IProtocolHandlerRegistry
{
    public HashSet<string> Registered { get; } = new(StringComparer.Ordinal);

    public bool IsRegistered(string scheme) => Registered.Contains(scheme);
}

/// <summary>Voci e immagini di prova del catalogo.</summary>
internal static class CatalogSamples
{
    public static AgentCatalogItem Item(
        string name,
        string launchCommand = @"D:\Games\Game\game.exe",
        CatalogItemKind kind = CatalogItemKind.Game,
        IReadOnlyList<string>? matchers = null,
        string row = "games",
        int sortOrder = 0,
        string? cover = null,
        string? logo = null,
        Guid? id = null,
        string? arguments = null) =>
        new(
            id ?? Guid.NewGuid(),
            name,
            kind,
            CatalogLauncher.None,
            launchCommand,
            arguments,
            matchers ?? ["game.exe"],
            "Descrizione",
            cover,
            logo,
            row,
            sortOrder);

    /// <summary>PNG minimo (firma + IHDR), sufficiente per i magic byte.</summary>
    public static byte[] Png(byte variant = 0) =>
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0, variant];

    public static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
}
