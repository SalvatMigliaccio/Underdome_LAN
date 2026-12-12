using System.Security.Cryptography;
using System.Text;

namespace Underdome.Tools.FakeAgent;

/// <summary>
/// Archivio locale del token di sviluppo cifrato con DPAPI (<see cref="DataProtectionScope.CurrentUser"/>)
/// ed entropia dedicata (piano 021, par. 5.1; SC-13). Il token non viene mai scritto in chiaro su disco.
/// </summary>
// Req: SC-13
internal static class DevTokenStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Underdome.FakeAgent/dev-token/v1");

    /// <summary>Cartella predefinita per i token di sviluppo (<c>%LOCALAPPDATA%\Underdome\FakeAgent.Dev</c>).</summary>
    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Underdome",
        "FakeAgent.Dev");

    /// <summary>Cifra <paramref name="token"/> con DPAPI CurrentUser e lo salva in modo atomico in <paramref name="path"/>.</summary>
    public static void Save(string path, string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DevTokenStore richiede Windows DPAPI (DataProtectionScope.CurrentUser).");
        }

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var plainBytes = Encoding.UTF8.GetBytes(token);
        try
        {
            var protectedBytes = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
            var tempPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(tempPath, protectedBytes);
                File.Move(tempPath, fullPath, overwrite: true);
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                    // Ignora errori secondari nella rimozione del file temporaneo.
                }

                throw;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    /// <summary>Carica e decifra il token salvato in <paramref name="path"/>; lancia se assente o non decifrabile.</summary>
    public static string Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DevTokenStore richiede Windows DPAPI (DataProtectionScope.CurrentUser).");
        }

        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("File token non trovato.", fullPath);
        }

        var protectedBytes = File.ReadAllBytes(fullPath);
        var plainBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            var token = Encoding.UTF8.GetString(plainBytes);
            if (string.IsNullOrWhiteSpace(token))
            {
                throw new CryptographicException("Il file token decifrato e' vuoto.");
            }

            return token;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    /// <summary>Tenta di caricare il token da <paramref name="path"/>; restituisce <see langword="false"/> se il file non esiste.</summary>
    public static bool TryLoad(string path, out string? token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DevTokenStore richiede Windows DPAPI (DataProtectionScope.CurrentUser).");
        }

        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            token = null;
            return false;
        }

        token = Load(fullPath);
        return true;
    }
}
