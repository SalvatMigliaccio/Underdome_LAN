using System.Security.Principal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Agent.Identity;
using Underdome.Agent.Launching;
using Underdome.Agent.Tests.Launching;
using Underdome.Agent.Tests.Storage;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Identity;

// Req: SC-07, SC-12 - piano 070, par. 5.1, criterio 4: profilo registrato valido solo se locale, su unita' fissa, figlio di
// ProfilesDirectory, esistente e non reparse point; riconoscimento del profilo temporaneo. Registro finto, cartelle in %TEMP%.
[Collection(ProcessEnvironmentGroup.Name)]
public sealed class ClientProfileLocatorTests : IDisposable
{
    private static readonly SecurityIdentifier Sid = new("S-1-5-21-1000-2000-3000-1001");

    private readonly TempDirectory _temp = new("profile-locator");

    public ClientProfileLocatorTests()
    {
        Directory.CreateDirectory(Users);
    }

    private string Users => _temp.Combine("Users");

    private sealed class FakeProfileList : IProfileListReader
    {
        public string? ProfilesDirectory { get; set; }

        public string? Public { get; set; }

        public Dictionary<string, string?> ImagePaths { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, int?> States { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? ReadProfileImagePath(string sid) => ImagePaths.GetValueOrDefault(sid);

        public int? ReadState(string sid) => States.GetValueOrDefault(sid);

        public string? ReadProfilesDirectory() => ProfilesDirectory;

        public string? ReadPublic() => Public;

        // Piano 071: non usato dal localizzatore.
        public bool HasProfileKey(string keyName) => ImagePaths.ContainsKey(keyName);
    }

    public void Dispose() => _temp.Dispose();

    private static (ClientProfileLocator Locator, FakeLogger<ClientProfileLocator> Logger) Locator(
        FakeProfileList registry,
        Func<string, DriveType>? driveType = null,
        Dictionary<string, string?>? trusted = null)
    {
        var logger = new FakeLogger<ClientProfileLocator>();
        var locator = new ClientProfileLocator(
            registry,
            new TrustedEnvironment(trusted ?? new Dictionary<string, string?>()),
            logger,
            driveType ?? (_ => DriveType.Fixed));
        return (locator, logger);
    }

    private FakeProfileList Registry(string? profile)
    {
        var registry = new FakeProfileList { ProfilesDirectory = Users };
        registry.ImagePaths[Sid.Value] = profile;
        return registry;
    }

    private string MakeProfile(string name)
    {
        var path = Path.Combine(Users, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void AssertRejected(FakeLogger<ClientProfileLocator> logger, string reason)
    {
        var record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal("ClientProfileRejected", record.Id.Name);
        Assert.Equal(LogLevel.Warning, record.Level);
        Assert.Contains(Sid.Value, record.Message, StringComparison.Ordinal);
        Assert.EndsWith(reason + ".", record.Message, StringComparison.Ordinal);

        // Mai percorsi nel log: solo SID e motivo.
        Assert.DoesNotContain(@":\", record.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\\", record.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void Valid_ProfileReturned_WithPublicAndCreationTime()
    {
        var profile = MakeProfile("cliente");
        var publicDirectory = MakeProfile("Public");
        var registry = Registry(profile + @"\");
        registry.Public = publicDirectory;
        var (locator, logger) = Locator(registry);

        var result = locator.TryGetProfile(Sid);

        Assert.NotNull(result);
        Assert.Equal(profile, result.ProfileDirectory);
        Assert.Equal(publicDirectory, result.PublicDirectory);
        Assert.False(result.IsTemporary);
        Assert.NotNull(result.DirectoryCreatedUtc);
        Assert.Empty(logger.Collector.GetSnapshot());
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void Valid_ExpandsOnlyWithTrustedEnvironment()
    {
        MakeProfile("cliente");
        const string variable = "UNDERDOME_TEST_070_ROOT";
        var registry = new FakeProfileList { ProfilesDirectory = "%" + variable + @"%\Users" };
        registry.ImagePaths[Sid.Value] = "%" + variable + @"%\Users\cliente";

        // L'ambiente del processo (che qui fa le veci di quello del cliente) non conta: solo TrustedEnvironment.
        Environment.SetEnvironmentVariable(variable, _temp.Path);
        try
        {
            var (untrusted, untrustedLogger) = Locator(registry);
            Assert.Null(untrusted.TryGetProfile(Sid));
            AssertRejected(untrustedLogger, "profiles-directory-invalid");
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }

        var (locator, _) = Locator(registry, trusted: new() { [variable] = _temp.Path });
        Assert.Equal(Path.Combine(Users, "cliente"), locator.TryGetProfile(Sid)?.ProfileDirectory);
    }

    public static TheoryData<string, string> RejectedPaths => new()
    {
        { @"\\srv\p", "not-local" },
        { @"\\?\C:\Users\c", "not-local" },
        { @"\\.\C:\Users\c", "not-local" },
        { @"Users\c", "not-absolute" },
        { @"D:\Users\c", "outside-profiles-directory" },
    };

    [Theory]
    [Trait("Req", "SC-07")]
    [MemberData(nameof(RejectedPaths))]
    public void RejectedPath_Null(string profile, string reason)
    {
        var (locator, logger) = Locator(Registry(profile));

        Assert.Null(locator.TryGetProfile(Sid));
        AssertRejected(logger, reason);
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void OutsideProfilesDirectory_Null()
    {
        var other = _temp.Combine("Other");
        Directory.CreateDirectory(Path.Combine(other, "c"));
        var (locator, logger) = Locator(Registry(Path.Combine(other, "c")));

        Assert.Null(locator.TryGetProfile(Sid));
        AssertRejected(logger, "outside-profiles-directory");
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void NestedOrNotNormalized_Null()
    {
        var nested = MakeProfile(@"cliente\sub");
        var (locator, logger) = Locator(Registry(nested));
        Assert.Null(locator.TryGetProfile(Sid));
        AssertRejected(logger, "outside-profiles-directory");

        var (dots, dotsLogger) = Locator(Registry(Path.Combine(Users, "x", "..", "cliente")));
        Assert.Null(dots.TryGetProfile(Sid));
        AssertRejected(dotsLogger, "not-normalized");
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void NotFixedDrive_Null()
    {
        var profile = MakeProfile("cliente");
        var (locator, logger) = Locator(Registry(profile), _ => DriveType.Removable);

        Assert.Null(locator.TryGetProfile(Sid));
        AssertRejected(logger, "profiles-directory-not-fixed-drive");
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void MissingFolder_Null()
    {
        var (locator, logger) = Locator(Registry(Path.Combine(Users, "assente")));

        Assert.Null(locator.TryGetProfile(Sid));
        AssertRejected(logger, "missing");
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void FileInsteadOfFolder_Null()
    {
        var file = Path.Combine(Users, "file");
        File.WriteAllText(file, "x");
        var (locator, logger) = Locator(Registry(file));

        Assert.Null(locator.TryGetProfile(Sid));
        AssertRejected(logger, "not-a-directory");
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void NotRegistered_Null()
    {
        var (locator, logger) = Locator(Registry(null));

        Assert.Null(locator.TryGetProfile(Sid));
        AssertRejected(logger, "not-registered");
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void Junction_Null()
    {
        var target = MakeProfile("bersaglio");
        var link = Path.Combine(Users, "cliente");
        if (!ProtectedDirectoriesTests.MakeJunction(link, target))
        {
            Assert.Skip("mklink /J non disponibile su questa macchina.");
        }

        var (locator, logger) = Locator(Registry(link));

        Assert.Null(locator.TryGetProfile(Sid));
        AssertRejected(logger, "reparse-point");
        Directory.Delete(link);
    }

    [Theory]
    [Trait("Req", "SC-07")]
    [InlineData("TEMP", null, true)]
    [InlineData("temp.PC04", null, true)]
    [InlineData("TEMP.PC04.000", null, true)]
    [InlineData("cliente", 0x0800, true)]
    [InlineData("cliente", 0x0804, true)]
    [InlineData("cliente", 0x0004, false)]
    [InlineData("TEMPORANEO", null, false)]
    public void Temporary_Recognized(string name, int? state, bool temporary)
    {
        var registry = Registry(MakeProfile(name));
        registry.States[Sid.Value] = state;
        var (locator, _) = Locator(registry);

        var result = locator.TryGetProfile(Sid);

        Assert.NotNull(result);
        Assert.Equal(temporary, result.IsTemporary);
    }

    [Theory]
    [Trait("Req", "SC-07")]
    [InlineData(@"\\srv\pub", "public-not-local")]
    [InlineData("Assente", "public-missing")]
    public void InvalidPublic_ProfileValid_PublicNull(string publicValue, string reason)
    {
        var registry = Registry(MakeProfile("cliente"));
        registry.Public = publicValue.StartsWith('\\') ? publicValue : Path.Combine(Users, publicValue);
        var (locator, logger) = Locator(registry);

        var result = locator.TryGetProfile(Sid);

        Assert.NotNull(result);
        Assert.Null(result.PublicDirectory);
        AssertRejected(logger, reason);
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void ProfilesDirectoryMissingOrUnc_Null()
    {
        var registry = Registry(MakeProfile("cliente"));
        registry.ProfilesDirectory = null;
        var (locator, logger) = Locator(registry);
        Assert.Null(locator.TryGetProfile(Sid));
        AssertRejected(logger, "profiles-directory-invalid");

        registry.ProfilesDirectory = @"\\srv\Users";
        var (unc, uncLogger) = Locator(registry);
        Assert.Null(unc.TryGetProfile(Sid));
        AssertRejected(uncLogger, "profiles-directory-not-local");
    }
}
