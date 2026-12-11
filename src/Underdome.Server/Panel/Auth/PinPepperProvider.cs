using System.Security.Cryptography;
using Underdome.Server.Hosting;
using Underdome.Server.Security;

namespace Underdome.Server.Panel.Auth;

/// <summary>Fornitore del pepper segreto (32 byte) cifrato con DPAPI per l'hashing dei PIN (piano 016, par. 5.2; Q42).
/// Espone solo il prehash HMAC-SHA256 cosi' i byte del pepper non lasciano mai il fornitore.</summary>
// Req: SC-14, SC-13, D-31
public interface IPinPepperProvider
{
    /// <summary>Verifica la cartella <c>keys\</c> (ACL D-31) e carica o genera il pepper.</summary>
    void EnsureLoaded();

    /// <summary>Calcola <c>HMACSHA256(pepper, pinUtf8)</c>; il chiamante azzera il buffer restituito.</summary>
    byte[] ComputePrehash(ReadOnlySpan<byte> pinUtf8);
}

/// <summary>Politica ACL per la cartella <c>keys\</c> (D-31).</summary>
public sealed record PanelKeysAclPolicy(bool RestrictAcl, bool EnforceAcl)
{
    public static PanelKeysAclPolicy Strict { get; } = new(RestrictAcl: true, EnforceAcl: true);
}

/// <summary>Motivo per cui la cartella <c>keys\</c> o <c>pin-pepper.dpapi</c> blocca l'avvio (D-30, D-31).</summary>
public enum PanelKeysProblem
{
    PepperUnusable,
    AclTooOpen,
}

/// <summary>Errore fatale di caricamento delle chiavi del pannello (D-30, D-31).</summary>
public sealed class PanelKeysException : Exception
{
    public PanelKeysException()
    {
    }

    public PanelKeysException(string message)
        : base(message)
    {
    }

    public PanelKeysException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public PanelKeysException(string message, PanelKeysProblem problem, Exception? innerException = null)
        : base(message, innerException)
    {
        Problem = problem;
    }

    public PanelKeysProblem Problem { get; } = PanelKeysProblem.PepperUnusable;
}

/// <summary>
/// Gestisce <c>&lt;dati&gt;\keys\pin-pepper.dpapi</c> (32 byte casuali cifrati DPAPI <c>LocalMachine</c>; Q42)
/// e verifica l'ACL della cartella <c>keys\</c> e dei file <c>.dpapi</c>/<c>.xml</c> (D-31).
/// Se <c>pin-pepper.dpapi</c> esiste ma non e' decifrabile o ha dimensione errata, lancia
/// <see cref="PanelKeysException"/> senza mai rigenerarlo o sovrascriverlo (D-30).
/// </summary>
// Req: SC-14, SC-13, MN-03, D-30, D-31
public sealed class PinPepperProvider : IPinPepperProvider, IDisposable
{
    public const string PepperFileName = "pin-pepper.dpapi";
    public const string PepperPurpose = "panel-pin-pepper";
    public const int PepperSizeBytes = 32;

    /// <summary>Chiave di <see cref="Exception.Data"/> con i percorsi con ACL troppo aperta (per EventId 1401).</summary>
    public const string OpenPathsKey = "Underdome.OpenPaths";

    private readonly ISecretProtector _protector;
    private readonly ILogger<PinPepperProvider> _logger;
    private readonly PanelKeysAclPolicy _aclPolicy;
    private readonly Lock _gate = new();
    private byte[]? _pepper;
    private bool _disposed;

    public PinPepperProvider(
        string keysDirectory,
        ISecretProtector protector,
        ILogger<PinPepperProvider> logger,
        PanelKeysAclPolicy? aclPolicy = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keysDirectory);
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(logger);

        KeysDirectory = Path.GetFullPath(keysDirectory);
        _protector = protector;
        _logger = logger;
        _aclPolicy = aclPolicy ?? PanelKeysAclPolicy.Strict;
    }

    public string KeysDirectory { get; }

    public string PepperFilePath => Path.Combine(KeysDirectory, PepperFileName);

    public void EnsureLoaded()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_pepper is null)
            {
                LoadOrCreateLocked();
            }
        }
    }

    public byte[] ComputePrehash(ReadOnlySpan<byte> pinUtf8)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_pepper is null)
            {
                LoadOrCreateLocked();
            }

            return HMACSHA256.HashData(_pepper!, pinUtf8);
        }
    }

    private void LoadOrCreateLocked()
    {
        EnsureDirectoryWithRestrictedAcl();

        if (!File.Exists(PepperFilePath))
        {
            var generated = RandomNumberGenerator.GetBytes(PepperSizeBytes);
            try
            {
                SecretFile.WriteProtected(PepperFilePath, generated, PepperPurpose, _protector);
                _pepper = generated;
                PanelAuthLog.PinPepperGenerated(_logger, KeysDirectory);
                return;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(generated);
                throw;
            }
        }

        byte[] loaded;
        try
        {
            loaded = SecretFile.ReadProtected(PepperFilePath, PepperPurpose, _protector);
        }
        catch (CryptographicException ex)
        {
            throw new PanelKeysException(
                $"{PepperFileName} non decifrabile su questa macchina o danneggiato",
                PanelKeysProblem.PepperUnusable,
                ex);
        }
        catch (IOException ex)
        {
            throw new PanelKeysException(
                $"impossibile leggere {PepperFileName}: {ex.Message}",
                PanelKeysProblem.PepperUnusable,
                ex);
        }

        if (loaded.Length != PepperSizeBytes)
        {
            CryptographicOperations.ZeroMemory(loaded);
            throw new PanelKeysException(
                $"{PepperFileName} ha dimensione non valida ({loaded.Length} byte, attesi {PepperSizeBytes})",
                PanelKeysProblem.PepperUnusable);
        }

        _pepper = loaded;
    }

    // Req: SC-13, D-31 - stessa politica di certs\: cartella ristretta alla creazione;
    // cartella, file .dpapi e key ring .xml verificati a ogni avvio.
    private void EnsureDirectoryWithRestrictedAcl()
    {
        if (!Directory.Exists(KeysDirectory))
        {
            if (_aclPolicy.RestrictAcl && OperatingSystem.IsWindows())
            {
                DataDirectoryAcl.CreateRestricted(KeysDirectory);
            }
            else
            {
                Directory.CreateDirectory(KeysDirectory);
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var open = new List<string>();
        var candidates = Directory.EnumerateFiles(KeysDirectory, "*.dpapi")
            .Concat(Directory.EnumerateFiles(KeysDirectory, "*.xml"))
            .Prepend(KeysDirectory);
        foreach (var path in candidates)
        {
            if (DataDirectoryAcl.GrantsReadToBroadGroups(path))
            {
                open.Add(path);
            }
        }

        if (open.Count == 0)
        {
            return;
        }

        if (_aclPolicy.EnforceAcl)
        {
            throw new PanelKeysException(
                $"leggibili da gruppi ampi: {string.Join(", ", open)}",
                PanelKeysProblem.AclTooOpen)
            {
                Data = { [OpenPathsKey] = open },
            };
        }

        PanelAuthLog.KeysAclTooOpen(_logger, open);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_pepper is not null)
            {
                CryptographicOperations.ZeroMemory(_pepper);
                _pepper = null;
            }
        }
    }
}
