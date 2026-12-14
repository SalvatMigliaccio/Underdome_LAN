using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Underdome.Server.Hosting;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: SC-14, NF-09, D-30, D-31 - validazione Panel:Auth all'avvio, pepper corrotto e ACL keys\ (criterio 2).
public sealed class PanelAuthStartupTests
{
    public static TheoryData<string, string, string> InvalidPanelAuthSettings => new()
    {
        { "Panel:Auth:KeysDirectory", "", "KeysDirectory" },
        { "Panel:Auth:MinPinLength", "4", "MinPinLength" },
        { "Panel:Auth:MaxPinLength", "5", "MaxPinLength" },
        { "Panel:Auth:Pbkdf2Iterations", "50000", "Pbkdf2Iterations" },
        { "Panel:Auth:MaxFailedAttempts", "0", "MaxFailedAttempts" },
        { "Panel:Auth:LockoutMinutesSteps:0", "0", "LockoutMinutesSteps" },
        { "Panel:Auth:LoginRateLimit:PermitLimit", "0", "LoginRateLimit" },
        { "Panel:Auth:LoginRateLimit:GlobalPermitLimit", "5", "LoginRateLimit" },
    };

    [Theory]
    [MemberData(nameof(InvalidPanelAuthSettings))]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-09")]
    public async Task InvalidPanelAuthConfiguration_FailsStartupWithEventId1002(string key, string value, string expectedFragment)
    {
        await using var factory = new UnderdomeServerFactory(Environments.Development)
            .WithSettings(new Dictionary<string, string?> { [key] = value });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.CreateClient());

        var record = Assert.Single(ex.Records, r => r.Level == LogLevel.Critical);
        Assert.Equal(1002, record.Id.Id);
        Assert.Contains(expectedFragment, record.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-09")]
    public async Task DefaultConfiguration_Has600kIterationsAndExpectedLockoutSteps()
    {
        await using var factory = new UnderdomeServerFactory(Environments.Development);
        _ = factory.Services;

        var opts = factory.Services.GetRequiredService<IOptions<PanelAuthOptions>>().Value;
        Assert.Equal("keys", opts.KeysDirectory);
        Assert.Equal(6, opts.MinPinLength);
        Assert.Equal(8, opts.MaxPinLength);
        Assert.Equal(600_000, opts.Pbkdf2Iterations);
        Assert.Equal(5, opts.MaxFailedAttempts);
        Assert.Equal([1, 5, 15, 60], opts.LockoutMinutesSteps);
        Assert.Equal(10, opts.LoginRateLimit.PermitLimit);
        Assert.Equal(30, opts.LoginRateLimit.GlobalPermitLimit);
        Assert.Equal(60, opts.LoginRateLimit.WindowSeconds);
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "D-31")]
    public async Task Production_FirstStart_GeneratesPepperInRestrictedKeysDirectory()
    {
        await using var factory = new UnderdomeServerFactory(Environments.Production);
        using var client = factory.CreateClient();

        var keysDir = Path.Combine(factory.DataDirectory, "keys");
        var pepperFile = Path.Combine(keysDir, PinPepperProvider.PepperFileName);
        Assert.True(File.Exists(pepperFile));
        if (OperatingSystem.IsWindows())
        {
            Assert.False(DataDirectoryAcl.GrantsReadToBroadGroups(keysDir));
            Assert.False(DataDirectoryAcl.GrantsReadToBroadGroups(pepperFile));
        }
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "D-30")]
    public async Task HostRunner_CorruptedPepperFile_ReturnsExitCode3AndLeavesFileUntouched()
    {
        using var data = new TempDirectory("keys-corrupt");
        var root = data.Path;
        if (OperatingSystem.IsWindows())
        {
            DataDirectoryAcl.CreateRestricted(root);
        }

        var keysDir = Path.Combine(root, "keys");
        Directory.CreateDirectory(keysDir);
        var pepperFile = Path.Combine(keysDir, PinPepperProvider.PepperFileName);
        var garbage = RandomNumberGenerator.GetBytes(128);
        await File.WriteAllBytesAsync(pepperFile, garbage, TestContext.Current.CancellationToken);

        var logs = new FakeLogCollector();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Production,
            ContentRootPath = root,
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Service:Name"] = "UnderdomeServerTest",
            ["Kestrel:Endpoints:Https:Url"] = "https://127.0.0.1:0",
            ["Storage:DataDirectory"] = root,
            ["Storage:RestrictAcl"] = "true",
            ["Panel:Auth:KeysDirectory"] = "keys",
            ["Panel:Auth:MinPinLength"] = "6",
            ["Panel:Auth:MaxPinLength"] = "8",
            ["Panel:Auth:Pbkdf2Iterations"] = "600000",
            ["Panel:Auth:MaxFailedAttempts"] = "5",
            ["Panel:Auth:LockoutMinutesSteps:0"] = "1",
            ["Panel:Auth:OperatorMaxFailedAttempts"] = "20",
            ["Panel:Auth:OperatorLockoutMinutesSteps:0"] = "5",
            ["Panel:Auth:SourceTrackerMaxEntries"] = "10000",
            ["Panel:Auth:LoginRateLimit:PermitLimit"] = "10",
            ["Panel:Auth:LoginRateLimit:GlobalPermitLimit"] = "30",
            ["Panel:Auth:LoginRateLimit:WindowSeconds"] = "60",
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new FakeLoggerProvider(logs));
        builder.Services.AddUnderdomeHosting(builder.Configuration);
        builder.Services.AddUnderdomePanelAuth(builder.Configuration);
        var app = builder.Build();

        var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

        Assert.Equal(HostExitCodes.InvalidConfiguration, exitCode);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1400 && r.Level == LogLevel.Critical);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1004 && r.Message.Contains('3', StringComparison.Ordinal));
        Assert.DoesNotContain(logs.GetSnapshot(), r => r.Id.Id == 1002);
        Assert.Equal(garbage, await File.ReadAllBytesAsync(pepperFile, TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "D-31")]
    [Trait("Req", "SC-13")]
    public async Task Production_OpenAclOnKeysDirectory_RefusesStartupWithEventId1401()
    {
        await using var factory = new UnderdomeServerFactory(Environments.Production);
        DataDirectoryAcl.CreateRestricted(factory.DataDirectory);
        var keysDir = Path.Combine(factory.DataDirectory, "keys");
        DataDirectoryAcl.CreateRestricted(keysDir);
        AclHelpers.GrantUsersRead(keysDir);

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.CreateClient());

        var record = Assert.Single(ex.Records, r => r.Level == LogLevel.Critical);
        Assert.Equal(1401, record.Id.Id);
        Assert.Contains(ex.Records, r => r.Id.Id == 1004);
        Assert.DoesNotContain(ex.Records, r => r.Id.Id == 1002);
    }
}
