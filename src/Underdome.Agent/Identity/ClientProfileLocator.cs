using System.Security.Principal;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Underdome.Agent.Hosting;
using Underdome.Agent.Launching;

namespace Underdome.Agent.Identity;

/// <summary>
/// Profilo registrato del cliente (piano 070, par. 5.1): cartella del profilo, cartella pubblica (o <see langword="null"/>),
/// profilo temporaneo, data di creazione della cartella. Valori gia' verificati da <see cref="ClientProfileLocator"/>.
/// </summary>
// Req: SC-07, SC-12
internal sealed record ClientProfile(string ProfileDirectory, string? PublicDirectory, bool IsTemporary, DateTimeOffset? DirectoryCreatedUtc);

/// <summary>Profilo registrato in <c>HKLM\...\ProfileList</c> per un SID (piano 070, par. 5.1; usato anche dal 071).</summary>
// Req: SC-07
internal interface IClientProfileLocator
{
    /// <summary>Profilo verificato, o <see langword="null"/> se manca o non e' sicuro (motivo nel log). Mai eccezioni.</summary>
    ClientProfile? TryGetProfile(SecurityIdentifier sid);
}

/// <summary>
/// Valori grezzi di <c>HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList</c>, senza espansione delle variabili
/// (sostituibile nei test: il registro reale non si tocca).
/// </summary>
// Req: SC-07
internal interface IProfileListReader
{
    /// <summary><c>ProfileList\&lt;SID&gt;\ProfileImagePath</c>, o <see langword="null"/>.</summary>
    string? ReadProfileImagePath(string sid);

    /// <summary><c>ProfileList\&lt;SID&gt;\State</c>, o <see langword="null"/>.</summary>
    int? ReadState(string sid);

    /// <summary><c>ProfileList\ProfilesDirectory</c>, o <see langword="null"/>.</summary>
    string? ReadProfilesDirectory();

    /// <summary><c>ProfileList\Public</c>, o <see langword="null"/>.</summary>
    string? ReadPublic();

    /// <summary>Piano 071: vero se esiste la sottochiave <c>ProfileList\&lt;nome&gt;</c> (SID o <c>&lt;SID&gt;.bak</c>).</summary>
    bool HasProfileKey(string keyName);
}

/// <summary>Lettura con <see cref="Registry"/> (vista a 64 bit, sola lettura, nessun P/Invoke). Mai eccezioni, tranne <see cref="HasProfileKey"/> (piano 071).</summary>
internal sealed class RegistryProfileListReader : IProfileListReader
{
    private const string ProfileListKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

    public string? ReadProfileImagePath(string sid) => ReadValue(sid, "ProfileImagePath") as string;

    public int? ReadState(string sid) => ReadValue(sid, "State") is int state ? state : null;

    public string? ReadProfilesDirectory() => ReadValue(null, "ProfilesDirectory") as string;

    public string? ReadPublic() => ReadValue(null, "Public") as string;

    public bool HasProfileKey(string keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName) || keyName.Contains('\\', StringComparison.Ordinal))
        {
            return false;
        }

        // Errori di lettura propagati: chi verifica l'eliminazione non deve scambiarli per "chiave assente".
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.OpenSubKey(ProfileListKey + "\\" + keyName, writable: false);
        return key is not null;
    }

    private static object? ReadValue(string? sid, string name)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.OpenSubKey(sid is null ? ProfileListKey : ProfileListKey + "\\" + sid, writable: false);

            // Nessuna espansione qui: la fa il localizzatore con l'ambiente fidato dell'agente.
            return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>
/// Localizzatore del profilo del cliente (piano 070, par. 5.1). Il percorso registrato vale solo se e' assoluto e locale
/// (niente <c>\\</c>, <c>\\?\</c>, <c>\\.\</c>), normalizzato, su un'unita' fissa, con padre esattamente uguale a
/// <c>ProfilesDirectory</c> e se la cartella esiste e non e' un reparse point (attributi letti senza seguire il collegamento).
/// Le variabili <c>%...%</c> si espandono con <see cref="TrustedEnvironment"/>, mai con l'ambiente del cliente. Nel log solo SID e
/// motivo, mai percorsi.
/// </summary>
// Req: SC-07, SC-12, SC-01, AG-12
internal sealed class ClientProfileLocator : IClientProfileLocator
{
    /// <summary>Bit "profilo temporaneo" del valore <c>State</c> (da confermare sul PC pilota, piano 070, par. 8).</summary>
    public const int TemporaryStateFlag = 0x0800;

    private readonly IProfileListReader _reader;
    private readonly TrustedEnvironment _trusted;
    private readonly Func<string, DriveType> _driveType;
    private readonly ILogger<ClientProfileLocator> _logger;

    public ClientProfileLocator(IProfileListReader reader, TrustedEnvironment trusted, ILogger<ClientProfileLocator> logger)
        : this(reader, trusted, logger, root => new DriveInfo(root).DriveType)
    {
    }

    internal ClientProfileLocator(IProfileListReader reader, TrustedEnvironment trusted, ILogger<ClientProfileLocator> logger, Func<string, DriveType> driveType)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(trusted);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(driveType);
        _reader = reader;
        _trusted = trusted;
        _logger = logger;
        _driveType = driveType;
    }

    public ClientProfile? TryGetProfile(SecurityIdentifier sid)
    {
        ArgumentNullException.ThrowIfNull(sid);
        var sidText = sid.Value;
        try
        {
            var profilesDirectory = Expand(_reader.ReadProfilesDirectory());
            if (CheckPath(profilesDirectory) is { } baseReason)
            {
                return Reject(sidText, "profiles-directory-" + baseReason);
            }

            var profilesRoot = TrimEnd(profilesDirectory!);
            var profile = Expand(_reader.ReadProfileImagePath(sidText));
            if (profile is null)
            {
                return Reject(sidText, "not-registered");
            }

            if (CheckDirectory(profile, profilesRoot) is { } reason)
            {
                return Reject(sidText, reason);
            }

            var profileDirectory = TrimEnd(profile);
            var name = Path.GetFileName(profileDirectory);
            var temporary = string.Equals(name, "TEMP", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("TEMP.", StringComparison.OrdinalIgnoreCase)
                || ((_reader.ReadState(sidText) ?? 0) & TemporaryStateFlag) != 0;

            // Cartella pubblica: stesse regole, padre = ProfilesDirectory (C:\Users\Public). Non valida → assente.
            var publicPath = Expand(_reader.ReadPublic());
            string? publicDirectory = null;
            if (publicPath is not null)
            {
                if (CheckDirectory(publicPath, profilesRoot) is { } publicReason)
                {
                    AgentLog.ClientProfileRejected(_logger, sidText, "public-" + publicReason);
                }
                else
                {
                    publicDirectory = TrimEnd(publicPath);
                }
            }

            return new ClientProfile(profileDirectory, publicDirectory, temporary, CreatedUtc(profileDirectory));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return Reject(sidText, "unreadable");
        }
    }

    private ClientProfile? Reject(string sid, string reason)
    {
        AgentLog.ClientProfileRejected(_logger, sid, reason);
        return null;
    }

    /// <summary>Motivo per cui il percorso non e' una cartella sicura figlia di <paramref name="parent"/>, o <see langword="null"/>.</summary>
    private string? CheckDirectory(string path, string parent)
    {
        if (CheckPath(path) is { } reason)
        {
            return reason;
        }

        var trimmed = TrimEnd(path);
        if (!string.Equals(Path.GetDirectoryName(trimmed), parent, StringComparison.OrdinalIgnoreCase))
        {
            return "outside-profiles-directory";
        }

        // FileSystemInfo.Attributes non segue i collegamenti; elemento assente = -1.
        var attributes = new DirectoryInfo(trimmed).Attributes;
        if ((int)attributes == -1)
        {
            return "missing";
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            return "reparse-point";
        }

        return (attributes & FileAttributes.Directory) == 0 ? "not-a-directory" : null;
    }

    /// <summary>Percorso assoluto, locale, normalizzato e su un'unita' fissa; altrimenti il motivo.</summary>
    private string? CheckPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('%', StringComparison.Ordinal) || path.Contains('\0', StringComparison.Ordinal))
        {
            return "invalid";
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) || path.Contains('/', StringComparison.Ordinal))
        {
            return "not-local";
        }

        if (!Path.IsPathFullyQualified(path) || path.Length < 3 || path[1] != ':' || path[2] != '\\')
        {
            return "not-absolute";
        }

        var trimmed = TrimEnd(path);
        if (!string.Equals(Path.GetFullPath(trimmed), trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return "not-normalized";
        }

        var root = Path.GetPathRoot(trimmed);
        return string.IsNullOrEmpty(root) || _driveType(root) != DriveType.Fixed ? "not-fixed-drive" : null;
    }

    /// <summary>Espande <c>%NOME%</c> solo con l'ambiente fidato; una variabile assente resta e rende il percorso non valido.</summary>
    private string? Expand(string? value)
    {
        if (value is null || !value.Contains('%', StringComparison.Ordinal))
        {
            return value;
        }

        var builder = new StringBuilder();
        var index = 0;
        while (index < value.Length)
        {
            var start = value.IndexOf('%', index);
            var end = start < 0 ? -1 : value.IndexOf('%', start + 1);
            if (start < 0 || end < 0)
            {
                builder.Append(value, index, value.Length - index);
                break;
            }

            builder.Append(value, index, start - index);
            var name = value.Substring(start + 1, end - start - 1);
            if (name.Length > 0 && _trusted.Values.TryGetValue(name, out var expanded) && !string.IsNullOrEmpty(expanded))
            {
                builder.Append(expanded);
            }
            else
            {
                builder.Append(value, start, end - start + 1);
            }

            index = end + 1;
        }

        return builder.ToString();
    }

    private static DateTimeOffset? CreatedUtc(string directory)
    {
        try
        {
            return new DateTimeOffset(Directory.GetCreationTimeUtc(directory), TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string TrimEnd(string path) =>
        path.Length > 3 ? path.TrimEnd(Path.DirectorySeparatorChar) : path;
}
