using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Underdome.Server.Hosting;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Security;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: SC-14, SC-13, D-30, D-31 - hashing PIN PBKDF2-SHA256 600 000 iterazioni + pepper DPAPI (criterio 2).
public sealed class PinHasherTests
{
    [Fact]
    [Trait("Req", "SC-14")]
    public void HashPin_WithDefault600kIterations_ProducesExpectedFormatAndVerifies()
    {
        using var dir = new TempDirectory("pin-600k");
        using var pepper = CreatePepper(dir.Path, enforceAcl: false);
        var hasher = new PinHasher(pepper, Options.Create(new PanelAuthOptions
        {
            KeysDirectory = "keys",
            MinPinLength = 6,
            MaxPinLength = 8,
            Pbkdf2Iterations = 600_000,
        }));

        var hash1 = hasher.HashPin("123456");
        var hash2 = hasher.HashPin("123456");

        Assert.NotEqual(hash1, hash2); // sale casuale distinto
        var parts = hash1.Split('$');
        Assert.Equal(4, parts.Length);
        Assert.Equal("v1", parts[0]);
        Assert.Equal("600000", parts[1]);
        Assert.Equal(PinHasher.SaltSizeBytes, Convert.FromBase64String(parts[2]).Length);
        Assert.Equal(PinHasher.HashSizeBytes, Convert.FromBase64String(parts[3]).Length);

        Assert.True(hasher.VerifyPin("123456", hash1));
        Assert.True(hasher.VerifyPin("123456", hash2));
        Assert.False(hasher.VerifyPin("654321", hash1));
        Assert.False(hasher.VerifyPin("123456", "v1$600000$invalid$hash"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1234")]
    [InlineData("12345")]
    [InlineData("123456789")]
    [InlineData("12345a")]
    [InlineData("123 456")]
    [InlineData("١٢٣٤٥٦")] // cifre non ASCII
    [Trait("Req", "SC-14")]
    public void InvalidPinFormat_IsRejectedAndNeverLeakedInException(string? invalidPin)
    {
        using var dir = new TempDirectory("pin-fmt");
        using var pepper = CreatePepper(dir.Path, enforceAcl: false);
        var hasher = CreateFastHasher(pepper);

        Assert.False(hasher.IsValidPinFormat(invalidPin));
        var ex = Assert.Throws<ArgumentException>(() => hasher.HashPin(invalidPin!));
        if (!string.IsNullOrEmpty(invalidPin))
        {
            Assert.DoesNotContain(invalidPin, ex.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("000000")]
    [InlineData("123456")]
    [InlineData("1234567")]
    [InlineData("98765432")]
    [Trait("Req", "SC-14")]
    public void ValidPinFormat_IsAccepted(string validPin)
    {
        using var dir = new TempDirectory("pin-ok");
        using var pepper = CreatePepper(dir.Path, enforceAcl: false);
        var hasher = CreateFastHasher(pepper);

        Assert.True(hasher.IsValidPinFormat(validPin));
        hasher.DummyVerify(validPin);
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "SC-13")]
    public void DifferentPepper_CannotVerifyHashFromAnotherMachine()
    {
        using var dir1 = new TempDirectory("pepper-1");
        using var dir2 = new TempDirectory("pepper-2");
        using var pepper1 = CreatePepper(dir1.Path, enforceAcl: false);
        using var pepper2 = CreatePepper(dir2.Path, enforceAcl: false);

        var hash = CreateFastHasher(pepper1).HashPin("246810");

        // Ricaricare lo stesso file pin-pepper.dpapi verifica correttamente.
        using (var reloaded = CreatePepper(dir1.Path, enforceAcl: false))
        {
            Assert.True(CreateFastHasher(reloaded).VerifyPin("246810", hash));
        }

        // Un pepper diverso (es. copia del DB su chiavetta senza il tablet, Q42) non verifica.
        Assert.False(CreateFastHasher(pepper2).VerifyPin("246810", hash));
    }

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "D-30")]
    public async Task PinPepperProvider_CorruptedFile_ThrowsWithoutOverwriting()
    {
        using var dir = new TempDirectory("pepper-corrupt");
        var keysDir = dir.Combine("keys");
        Directory.CreateDirectory(keysDir);
        var pepperFile = Path.Combine(keysDir, PinPepperProvider.PepperFileName);
        var garbage = RandomNumberGenerator.GetBytes(96);
        await File.WriteAllBytesAsync(pepperFile, garbage, TestContext.Current.CancellationToken);

        using var provider = CreatePepper(dir.Path, enforceAcl: false);
        var ex = Assert.Throws<PanelKeysException>(() => provider.EnsureLoaded());

        Assert.Equal(PanelKeysProblem.PepperUnusable, ex.Problem);
        Assert.Equal(garbage, await File.ReadAllBytesAsync(pepperFile, TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "D-31")]
    [Trait("Req", "SC-13")]
    public void PinPepperProvider_OpenAcl_ThrowsWhenEnforced_WarnsWhenNotEnforced()
    {
        using var dir = new TempDirectory("pepper-acl");
        var keysDir = dir.Combine("keys");
        DataDirectoryAcl.CreateRestricted(keysDir);
        AclHelpers.GrantUsersRead(keysDir);

        using (var enforced = CreatePepper(dir.Path, enforceAcl: true))
        {
            var ex = Assert.Throws<PanelKeysException>(() => enforced.EnsureLoaded());
            Assert.Equal(PanelKeysProblem.AclTooOpen, ex.Problem);
        }

        var logs = new FakeLogCollector();
        using var permissive = new PinPepperProvider(
            keysDir,
            new DpapiSecretProtector(),
            new FakeLogger<PinPepperProvider>(logs),
            new PanelKeysAclPolicy(RestrictAcl: false, EnforceAcl: false));
        permissive.EnsureLoaded();

        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1402 && r.Level == LogLevel.Warning);
        Assert.True(File.Exists(Path.Combine(keysDir, PinPepperProvider.PepperFileName)));
    }

    private static PinPepperProvider CreatePepper(string root, bool enforceAcl)
        => new(
            Path.Combine(root, "keys"),
            new DpapiSecretProtector(),
            new FakeLogger<PinPepperProvider>(),
            new PanelKeysAclPolicy(RestrictAcl: enforceAcl, EnforceAcl: enforceAcl));

    private static PinHasher CreateFastHasher(IPinPepperProvider pepper)
        => new(pepper, Options.Create(new PanelAuthOptions
        {
            KeysDirectory = "keys",
            MinPinLength = 6,
            MaxPinLength = 8,
            Pbkdf2Iterations = PanelAuthOptions.MinimumPbkdf2Iterations,
        }));
}
