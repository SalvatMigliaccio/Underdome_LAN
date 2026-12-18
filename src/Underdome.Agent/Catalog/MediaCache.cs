using System.Globalization;
using System.Net;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Hosting;
using Underdome.Agent.Identity;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Catalog;

/// <summary>Copertine e loghi del catalogo in cache locale (piano 039, par. 5.2; FE-11).</summary>
// Req: FE-11, SC-13, SC-01
internal interface IMediaCache
{
    /// <summary>Cartella delle immagini (<c>&lt;CacheDirectory&gt;\media</c>).</summary>
    string MediaDirectory { get; }

    /// <summary>
    /// Crea o verifica la cartella con la sua ACL e rilegge i file presenti. In <c>Wts</c> una cartella non sicura (piano 052,
    /// Q89) rende la cache non disponibile: nessuna scrittura, nessuna cancellazione, nessuno scaricamento.
    /// </summary>
    void PrepareDirectory();

    /// <summary>Falso se <c>Cache</c> o <c>media</c> non sono sicure (piano 052): nessuna immagine.</summary>
    bool IsAvailable { get; }

    /// <summary>Scarica dal server le immagini referenziate che mancano, verificandole. Errori registrati, mai eccezioni (salvo annullamento).</summary>
    Task DownloadMissingAsync(IReadOnlyCollection<string> referencedSha256, CancellationToken cancellationToken);

    /// <summary>Cancella i file non referenziati e quelli con un nome diverso da <c>&lt;sha256&gt;.&lt;ext&gt;</c>.</summary>
    void Prune(IReadOnlyCollection<string> referencedSha256);

    /// <summary>Nome del file in cache per l'hash, o <see langword="null"/> se assente.</summary>
    string? TryGetFileName(string? sha256);
}

/// <summary>
/// ACL della cartella delle immagini in modalità <c>Wts</c> (piano 039, par. 5.2): senza ereditarietà, SYSTEM e Administrators
/// controllo completo, il cliente sola lettura (la shell le mostra). API gestite, nessun P/Invoke. La cartella si crea o si
/// riapplica solo tramite <see cref="ProtectedDirectories"/> dopo le verifiche di tipo e proprietario (piano 052).
/// </summary>
// Req: SC-01, FE-11
internal static class MediaFolderAcl
{
    private const InheritanceFlags ToChildren = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    public static DirectorySecurity Build(SecurityIdentifier? clientSid)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[]
        {
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
        })
        {
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, ToChildren, PropagationFlags.None, AccessControlType.Allow));
        }

        if (clientSid is not null)
        {
            security.AddAccessRule(new FileSystemAccessRule(clientSid, FileSystemRights.ReadAndExecute, ToChildren, PropagationFlags.None, AccessControlType.Allow));
        }

        return security;
    }
}

/// <inheritdoc cref="IMediaCache"/>
internal sealed partial class MediaCache : IMediaCache
{
    private const string TempSuffix = ".tmp";

    private static readonly string[] Extensions = [".png", ".jpg", ".webp"];

    private readonly IAgentHttpClient _http;
    private readonly IClientAccountResolver _accounts;
    private readonly IAlertReporter _alerts;
    private readonly ProtectedDirectories _directories;
    private readonly IFileSystemSecurity _fileSystem;
    private readonly AgentOptions _options;
    private readonly ILogger<MediaCache> _logger;
    private readonly Lock _lock = new();
    private readonly HashSet<string> _skipped = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _files = new(StringComparer.Ordinal);
    private volatile bool _available = true;
    private bool _unsafeReported;

    public MediaCache(
        IAgentHttpClient http,
        IClientAccountResolver accounts,
        IAlertReporter alerts,
        ProtectedDirectories directories,
        IFileSystemSecurity fileSystem,
        IOptions<AgentOptions> options,
        ILogger<MediaCache> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _http = http;
        _accounts = accounts;
        _alerts = alerts;
        _directories = directories;
        _fileSystem = fileSystem;
        _options = options.Value;
        _logger = logger;
        MediaDirectory = Path.Combine(_options.ExpandedCacheDirectory, "media");
    }

    public string MediaDirectory { get; }

    public bool IsAvailable => _available;

    /// <summary>Vero per un SHA-256 in esadecimale minuscolo (64 cifre), l'unica forma che diventa un URL o un nome di file.</summary>
    public static bool IsValidSha256(string? value) => value is not null && Sha256Pattern().IsMatch(value);

    /// <summary>Estensione dai magic byte (PNG, JPEG, WebP), o <see langword="null"/> per ogni altro formato (SVG compreso).</summary>
    public static string? DetectExtension(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 8 && data[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return ".png";
        }

        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return ".jpg";
        }

        return data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8) ? ".webp" : null;
    }

    public void PrepareDirectory()
    {
        if (_options.SessionMode == AgentSessionMode.Wts)
        {
            var clientSid = _accounts.TryResolveClientSid();
            if (clientSid is null)
            {
                // Le immagini non compariranno alla shell, ma nessun blocco (piano 039, par. 5.2).
                AgentLog.ClientUserMissing(_logger, _options.ClientUserName);
                _alerts.Report(AgentAlertType.AgentError, "client-user-missing", "Utente cliente non trovato: le immagini del catalogo non sono leggibili dalla shell.");
            }

            if (!_directories.PrepareCacheDirectories(clientSid))
            {
                // Q89: cartella manomessa, non si tocca. La postazione funziona senza copertine.
                MarkUnavailable();
                return;
            }
        }
        else
        {
            Directory.CreateDirectory(MediaDirectory);
        }

        Rescan();
    }

    public async Task DownloadMissingAsync(IReadOnlyCollection<string> referencedSha256, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(referencedSha256);
        if (!_available)
        {
            return;
        }

        foreach (var sha in referencedSha256.Distinct(StringComparer.Ordinal))
        {
            if (!IsValidSha256(sha))
            {
                // Nessuna richiesta: un valore diverso da 64 cifre esadecimali non diventa mai un URL o un percorso.
                AgentLog.MediaRejected(_logger, "invalid-sha256", "-");
                continue;
            }

            if (TryGetFileName(sha) is not null)
            {
                continue;
            }

            try
            {
                await DownloadAsync(sha, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException
                or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                AgentLog.MediaDownloadFailed(_logger, sha, ex.GetType().Name);
            }
        }
    }

    public void Prune(IReadOnlyCollection<string> referencedSha256)
    {
        ArgumentNullException.ThrowIfNull(referencedSha256);
        var keep = new HashSet<string>(referencedSha256, StringComparer.Ordinal);
        if (!_available || !Directory.Exists(MediaDirectory))
        {
            return;
        }

        foreach (var path in Directory.EnumerateFileSystemEntries(MediaDirectory))
        {
            var name = Path.GetFileName(path);
            if (!IsRegularFile(path))
            {
                // Piano 052: cartelle, junction e symlink non si cancellano ne' si attraversano.
                Skipped(name);
                continue;
            }

            var sha = ShaOf(name);
            if (sha is not null && keep.Contains(sha))
            {
                continue;
            }

            try
            {
                File.Delete(path);

                AgentLog.MediaDeleted(_logger, name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AgentLog.MediaDeleteFailed(_logger, name, ex.GetType().Name);
            }
        }

        Rescan();
    }

    public string? TryGetFileName(string? sha256)
    {
        if (!_available || !IsValidSha256(sha256))
        {
            return null;
        }

        lock (_lock)
        {
            return _files.GetValueOrDefault(sha256!);
        }
    }

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Pattern();

    /// <summary>Hash dal nome <c>&lt;sha256&gt;.&lt;ext&gt;</c>, o <see langword="null"/> per ogni altro nome.</summary>
    private static string? ShaOf(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        if (!Extensions.Contains(extension, StringComparer.Ordinal))
        {
            return null;
        }

        var sha = Path.GetFileNameWithoutExtension(fileName);
        return IsValidSha256(sha) ? sha : null;
    }

    private async Task DownloadAsync(string sha, CancellationToken cancellationToken)
    {
        var maxBytes = _options.Media.MaxBytes;
        using var response = await _http.GetAsync($"{AgentProtocol.MediaPathPrefix}/{sha}", cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            AgentLog.MediaRejected(_logger, "http-" + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture), sha);
            return;
        }

        if (response.Content.Headers.ContentLength is > 0 and var length && length > maxBytes)
        {
            AgentLog.MediaRejected(_logger, "too-large", sha);
            return;
        }

        var data = await ReadLimitedAsync(response.Content, maxBytes, cancellationToken).ConfigureAwait(false);
        if (data is null)
        {
            AgentLog.MediaRejected(_logger, "too-large", sha);
            return;
        }

        var actual = Convert.ToHexStringLower(SHA256.HashData(data));
        if (!string.Equals(actual, sha, StringComparison.Ordinal))
        {
            AgentLog.MediaRejected(_logger, "media-hash-mismatch", sha);
            _alerts.Report(AgentAlertType.AgentError, "media-hash-mismatch", "Immagine del catalogo scartata: il contenuto non corrisponde all'hash richiesto.");
            return;
        }

        var extension = DetectExtension(data);
        if (extension is null)
        {
            AgentLog.MediaRejected(_logger, "unsupported-type", sha);
            return;
        }

        var fileName = sha + extension;
        var target = Path.Combine(MediaDirectory, fileName);
        var temp = target + TempSuffix;
        foreach (var path in new[] { target, temp })
        {
            if (_fileSystem.Exists(path) && _fileSystem.IsReparsePoint(path))
            {
                // Piano 052: mai una scrittura attraverso un collegamento.
                Skipped(Path.GetFileName(path));
                return;
            }
        }

        if (!await TryWriteTempAsync(temp, data, cancellationToken).ConfigureAwait(false))
        {
            Skipped(Path.GetFileName(temp));
            return;
        }

        File.Move(temp, target, overwrite: true);
        lock (_lock)
        {
            _files[sha] = fileName;
        }

        AgentLog.MediaStored(_logger, fileName, data.Length);
    }

    /// <summary>
    /// Piano 054, par. 5.5: mai una scrittura attraverso un <c>.tmp</c> preesistente (anche un hard link, che non e' un reparse
    /// point). Il <c>.tmp</c> rimasto si cancella (per un hard link si toglie solo il collegamento) e il nuovo si apre con
    /// <see cref="FileMode.CreateNew"/>; se non si cancella o ricompare, nessuna scrittura.
    /// </summary>
    private static async Task<bool> TryWriteTempAsync(string temp, byte[] data, CancellationToken cancellationToken)
    {
        try
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        FileStream stream;
        try
        {
            stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81_920, FileOptions.Asynchronous);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        await using (stream.ConfigureAwait(false))
        {
            await stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    private static async Task<byte[]?> ReadLimitedAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81_920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                {
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }
    }

    /// <summary>File regolare: non cartella e non reparse point (attributi letti senza seguire i collegamenti).</summary>
    private bool IsRegularFile(string path) => !_fileSystem.IsDirectory(path) && !_fileSystem.IsReparsePoint(path);

    /// <summary>Log <c>MediaEntrySkipped</c> al piu' una volta per nome per avvio.</summary>
    private void Skipped(string name)
    {
        bool first;
        lock (_lock)
        {
            first = _skipped.Add(name);
        }

        if (first)
        {
            AgentLog.MediaEntrySkipped(_logger, name);
        }
    }

    private void MarkUnavailable()
    {
        _available = false;
        lock (_lock)
        {
            _files = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        if (!_unsafeReported)
        {
            _unsafeReported = true;
            _alerts.Report(AgentAlertType.AgentError, "unsafe-cache-directory", "Cartella della cache non sicura: immagini del catalogo non disponibili.");
        }
    }

    private void Rescan()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Directory.Exists(MediaDirectory))
        {
            foreach (var path in Directory.EnumerateFiles(MediaDirectory))
            {
                var name = Path.GetFileName(path);
                if (_fileSystem.IsReparsePoint(path))
                {
                    // Piano 052: un collegamento non e' un'immagine valida; non si cancella.
                    Skipped(name);
                    continue;
                }

                if (ShaOf(name) is { } sha)
                {
                    files[sha] = name;
                }
            }
        }

        lock (_lock)
        {
            _files = files;
        }
    }
}
