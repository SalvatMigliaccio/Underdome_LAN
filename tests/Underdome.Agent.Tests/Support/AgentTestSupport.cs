using System.Collections.Concurrent;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Agent.Enrollment;
using Underdome.Agent.Hosting;
using Underdome.Agent.Security;
using Underdome.Agent.Storage;

namespace Underdome.Agent.Tests.Support;

/// <summary>Cartella temporanea in <c>%TEMP%\underdome-tests</c>, cancellata nel Dispose. Mai <c>%ProgramData%</c>.</summary>
public sealed class TempDirectory : IDisposable
{
    public TempDirectory(string prefix)
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "underdome-tests", prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(string relative) => System.IO.Path.Combine(Path, relative);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }

                return;
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(100);
            }
        }
    }
}

/// <summary>Apre l'ACL di una cartella di prova a <c>BUILTIN\Users</c> (solo percorsi in <c>%TEMP%</c>).</summary>
public static class AclHelpers
{
    public static void GrantUsersRead(string path)
    {
        if (!System.IO.Path.GetFullPath(path).StartsWith(System.IO.Path.GetFullPath(System.IO.Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Le ACL si cambiano solo in %TEMP%.");
        }

        var directory = new DirectoryInfo(path);
        var security = directory.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.Read,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        directory.SetAccessControl(security);
    }
}

/// <summary>ACL finta: crea la cartella senza toccare l'ACL e riporta il valore scelto dal test.</summary>
internal sealed class FakeAclInspector : IAclInspector
{
    public bool Broad { get; set; }

    public void CreateRestricted(string path) => Directory.CreateDirectory(path);

    public bool GrantsAccessToBroadGroups(string path) => Broad;
}

/// <summary>Console finta: registra tutto l'output; il codice segreto si sceglie dal test.</summary>
internal sealed class FakeConsole : IAgentConsole
{
    private readonly ConcurrentQueue<string> _lines = new();

    public string? Secret { get; set; }

    public int SecretReads { get; private set; }

    public string Output => string.Join(Environment.NewLine, _lines);

    public void WriteLine(string message) => _lines.Enqueue(message);

    public void WriteError(string message) => _lines.Enqueue("ERR: " + message);

    public string? ReadSecret(string prompt)
    {
        SecretReads++;
        _lines.Enqueue(prompt);
        return Secret;
    }
}

internal sealed class FakeElevation(bool elevated) : IElevationCheck
{
    public bool IsElevated() => elevated;
}

internal sealed class FixedMacResolver(string? mac) : IMacAddressResolver
{
    public Task<string?> ResolveAsync(Uri server, CancellationToken cancellationToken) => Task.FromResult(mac);
}

/// <summary>Protezione finta reversibile (XOR) per i test che non devono dipendere da DPAPI.</summary>
internal sealed class XorProtector : ISecretProtector
{
    public byte[] Protect(byte[] plaintext) => plaintext.Select(b => (byte)(b ^ 0x5A)).ToArray();

    public byte[] Unprotect(byte[] protectedData) => Protect(protectedData);
}

/// <summary>Guasto simulato prima del commit di un'operazione scelta.</summary>
internal sealed class ThrowingFaultInjector(string operation) : IJournalFaultInjector
{
    public bool Armed { get; set; } = true;

    public void BeforeCommit(string op)
    {
        if (Armed && op == operation)
        {
            throw new IOException("Guasto simulato.");
        }
    }
}

/// <summary>Certificati di prova: CA ECDSA P-256 e certificato server con SAN e uso serverAuth.</summary>
internal static class TestCertificates
{
    public static X509Certificate2 CreateCa(string name = "Underdome Test CA")
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    public static X509Certificate2 CreateServer(X509Certificate2 ca, params string[] names)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=" + names[0], key, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        foreach (var name in names)
        {
            if (System.Net.IPAddress.TryParse(name, out var ip))
            {
                san.AddIpAddress(ip);
            }
            else
            {
                san.AddDnsName(name);
            }
        }

        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var serial = RandomNumberGenerator.GetBytes(16);
        using var signed = request.Create(ca, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(30), serial);
        return signed.CopyWithPrivateKey(key);
    }

    public static string Sha256(X509Certificate2 certificate) => Convert.ToHexString(SHA256.HashData(certificate.RawData));
}

/// <summary>Host di prova dell'agente: configurazione in memoria, ambiente scelto, log in memoria.</summary>
internal static class AgentTestHost
{
    /// <summary>Impostazioni valide di base (come appsettings.json) con le cartelle nella cartella temporanea.</summary>
    public static Dictionary<string, string?> BaseSettings(string root, string sessionMode = "CurrentUser") => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Agent:ServiceName"] = "Underdome.Agent.Test",
        ["Agent:DataDirectory"] = System.IO.Path.Combine(root, "data"),
        ["Agent:CacheDirectory"] = System.IO.Path.Combine(root, "cache"),
        ["Agent:SessionMode"] = sessionMode,
        ["Agent:ClientUserName"] = "Cliente",
        ["Agent:Journal:LastAliveIntervalSeconds"] = "30",
        ["Agent:Journal:ExecutedCommandsRetention"] = "500",
        ["Agent:Journal:GapThresholdSeconds"] = "30",
        ["Agent:Reconnect:DelaysSeconds:0"] = "1",
        ["Agent:Reconnect:DelaysSeconds:1"] = "2",
        ["Agent:Reconnect:DelaysSeconds:2"] = "5",
        ["Agent:Reconnect:DelaysSeconds:3"] = "10",
        ["Agent:Reconnect:DelaysSeconds:4"] = "30",
        ["Agent:Clock:WarnSkewSeconds"] = "60",
        ["Agent:Boot:WaitForServerSeconds"] = "20",
        ["Agent:Outbox:MaxBatchSize"] = "100",
        ["Agent:Outbox:RetryIntervalSeconds"] = "5",
        ["Agent:Alerts:MaxQueuedOffline"] = "50",
        ["Agent:Cleanup:StepTimeoutSeconds"] = "60",
        ["Agent:Cleanup:PartialCleanupAcknowledged"] = "false",
        ["Agent:Messages:PendingTtlMinutes"] = "5",
        ["Agent:StaffCall:MinIntervalSeconds"] = "30",
        ["Agent:Shell:ExecutablePath"] = "",
        ["Agent:Shell:RestartDelayMilliseconds"] = "500",
        ["Agent:Shell:CrashLoopThreshold"] = "5",
        ["Agent:Shell:CrashLoopWindowSeconds"] = "60",
        ["Agent:Shell:CrashLoopDelayMilliseconds"] = "2000",
        ["Agent:Shell:StartRetryDelayMilliseconds"] = "2000",
        ["Agent:Session:PollIntervalMilliseconds"] = "1000",
        ["Agent:Catalog:MaxItems"] = "500",
        ["Agent:Media:MaxBytes"] = "5242880",
        ["Agent:Installed:ScanIntervalMinutes"] = "10",
        ["Agent:Pipe:Name"] = "Underdome.Shell.Test." + Guid.NewGuid().ToString("N"),
        ["Agent:Pipe:HelloTimeoutSeconds"] = "5",
        ["Agent:Pipe:MaxRequestsPerSecond"] = "20",
        ["Agent:Launch:DebounceSeconds"] = "10",
        ["Agent:Launch:TimeoutSeconds"] = "900",
        ["Agent:Launch:AllowedSchemes:0"] = "steam",
        ["Agent:Launch:AllowedSchemes:1"] = "com.epicgames.launcher",
        ["Agent:Launch:AllowedSchemes:2"] = "battlenet",
        ["Agent:Launch:AllowedSchemes:3"] = "riotclient",
        ["Agent:Launch:ForbiddenHandlerExecutables:0"] = "cmd.exe",
        ["Agent:Launch:ForbiddenHandlerExecutables:1"] = "powershell.exe",
        ["Agent:Launch:ForbiddenHandlerExecutables:2"] = "rundll32.exe",
        ["Agent:Launch:LauncherProcessNames:Steam:0"] = "steam.exe",
        ["Agent:Launch:LauncherProcessNames:Epic:0"] = "EpicGamesLauncher.exe",
        ["Agent:Processes:ScanIntervalSeconds"] = "2",
        ["Agent:Close:GraceSeconds"] = "10",
        ["Agent:Close:ShellAckTimeoutSeconds"] = "2",
        ["Agent:Close:PollIntervalMilliseconds"] = "500",
        ["Agent:Shutdown:DelaySeconds"] = "5",
    };

    /// <summary>Crea l'host con i servizi comuni; <paramref name="runtime"/> aggiunge quelli dell'esecuzione.</summary>
    public static IHost Build(
        IDictionary<string, string?> settings,
        string environment,
        FakeLogCollector logs,
        bool runtime,
        Action<IServiceCollection>? configure = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = environment,
            ContentRootPath = System.IO.Path.GetTempPath(),
        });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Trace);
        builder.Logging.AddProvider(new FakeLoggerProvider(logs));
        AgentHostBuilder.AddAgentCore(builder.Services, builder.Configuration);
        if (runtime)
        {
            AgentHostBuilder.AddAgentRuntime(builder.Services);
        }

        configure?.Invoke(builder.Services);
        return builder.Build();
    }
}
