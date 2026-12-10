using System.Security.Cryptography;

namespace Underdome.Server.Security;

/// <summary>
/// Lettura e scrittura di file su disco (piano 008, par. 5.1). La scrittura e' atomica: file temporaneo
/// nella stessa cartella, svuotato su disco, poi <see cref="File.Move(string, string, bool)"/>. Per i
/// segreti si scrive solo il testo cifrato: nessun segreto in chiaro su disco, neanche temporaneo.
/// </summary>
// Req: MN-03, NF-04
public static class SecretFile
{
    /// <summary>Cifra <paramref name="plaintext"/> con <paramref name="protector"/> e lo scrive in modo atomico.</summary>
    public static void WriteProtected(string path, ReadOnlySpan<byte> plaintext, string purpose, ISecretProtector protector)
    {
        ArgumentNullException.ThrowIfNull(protector);
        var protectedData = protector.Protect(plaintext, purpose);
        WriteAllBytesAtomic(path, protectedData);
    }

    /// <summary>Legge e decifra un file scritto da <see cref="WriteProtected"/>. Chi riceve il risultato
    /// lo azzera con <see cref="CryptographicOperations.ZeroMemory"/> appena non serve piu'.</summary>
    /// <exception cref="CryptographicException">File manomesso o non decifrabile su questa macchina.</exception>
    public static byte[] ReadProtected(string path, string purpose, ISecretProtector protector)
    {
        ArgumentNullException.ThrowIfNull(protector);
        var protectedData = File.ReadAllBytes(path);
        return protector.Unprotect(protectedData, purpose);
    }

    /// <summary>Scrive <paramref name="content"/> in <paramref name="path"/> in modo atomico (anche per file pubblici).</summary>
    public static void WriteAllBytesAtomic(string path, ReadOnlySpan<byte> content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(directory);

        var temporary = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}
