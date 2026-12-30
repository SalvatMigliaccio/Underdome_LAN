using Underdome.Agent.Cleanup;
using Underdome.Agent.Tests.Storage;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Cleanup;

// Req: SC-07, AG-05, SC-10 - piano 071, criteri 2 e 3: profilo eliminato e verificato assente (chiave, .bak, cartella); nuovi
// tentativi su violazione di condivisione; resti → profile-remnants; nulla fuori dalla cartella catturata.
public sealed class DeleteClientProfileStepTests
{
    private static readonly string Sid = CleanupStepKit.ClientSid.Value;

    private static (CleanupStepKit Kit, string Profile) Arrange()
    {
        var kit = new CleanupStepKit();
        var profile = kit.Temp.Combine(@"Users\Cliente");
        Directory.CreateDirectory(Path.Combine(profile, @"AppData\Roaming"));
        File.WriteAllText(Path.Combine(profile, @"AppData\Roaming\token.txt"), "x");
        kit.Locator.Profile = () => CleanupStepKit.Profile(profile, AgentUnit.T0.AddDays(-1));
        kit.ProfileList.Keys.Add(Sid);

        // DeleteProfileW finto: toglie chiave e cartella come Windows.
        kit.ProfileApi.OnSuccess = (_, path) =>
        {
            kit.ProfileList.Keys.Remove(Sid);
            Directory.Delete(path, recursive: true);
        };
        return (kit, profile);
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public async Task Run_DeleteSucceeds_ProfileGoneAndCaptureBeforeDelete()
    {
        var (kit, profile) = Arrange();
        using (kit)
        {
            var result = await kit.Delete().RunAsync(TestContext.Current.CancellationToken);

            Assert.True(result.Succeeded);
            Assert.False(Directory.Exists(profile));
            Assert.Equal([(Sid, profile)], kit.ProfileApi.Calls);
            Assert.Equal(AgentUnit.T0, kit.RunState.ProfileDeletionStartedUtc);
        }
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public async Task Run_TwoSharingViolationsThenSuccess_SucceedsAtThirdAttempt()
    {
        var (kit, _) = Arrange();
        using (kit)
        {
            kit.ProfileApi.Result = attempt => attempt <= 2 ? 32 : 0;

            var result = await kit.DriveAsync(kit.Delete().RunAsync(TestContext.Current.CancellationToken), TimeSpan.FromSeconds(1));

            Assert.True(result.Succeeded);
            Assert.Equal(3, kit.ProfileApi.Calls.Count);
        }
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public async Task Run_AlwaysSharingViolation_ProfileDeleteFailedBeforeStepTimeout()
    {
        var (kit, profile) = Arrange();
        using (kit)
        {
            kit.ProfileApi.Result = _ => 32;

            var result = await kit.DriveAsync(kit.Delete().RunAsync(TestContext.Current.CancellationToken), TimeSpan.FromSeconds(1));

            Assert.Equal(CleanupStepResult.Failure("profile-delete-failed"), result);
            Assert.True(kit.ProfileApi.Calls.Count > 2);
            Assert.True(kit.Time.GetUtcNow() - AgentUnit.T0 < TimeSpan.FromSeconds(120));
            Assert.True(Directory.Exists(profile));
        }
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public async Task Run_NonRetryableError_ProfileDeleteFailedImmediately()
    {
        var (kit, _) = Arrange();
        using (kit)
        {
            kit.ProfileApi.Result = _ => 87;

            var result = await kit.Delete().RunAsync(TestContext.Current.CancellationToken);

            Assert.Equal(CleanupStepResult.Failure("profile-delete-failed"), result);
            Assert.Single(kit.ProfileApi.Calls);
        }
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public async Task Run_FolderLeftWithJunctionToOutside_JunctionRemovedOutsideIntact()
    {
        var (kit, profile) = Arrange();
        using (kit)
        {
            var outside = kit.Temp.Combine("Games");
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "game.exe"), "gioco");
            if (!ProtectedDirectoriesTests.MakeJunction(Path.Combine(profile, "Documents"), outside))
            {
                Assert.Skip("mklink /J non disponibile su questa macchina.");
            }

            // DeleteProfileW "riuscito" che toglie la chiave ma lascia la cartella.
            kit.ProfileApi.OnSuccess = (_, _) => kit.ProfileList.Keys.Remove(Sid);

            var result = await kit.Delete().RunAsync(TestContext.Current.CancellationToken);

            Assert.True(result.Succeeded);
            Assert.False(Directory.Exists(profile));
            Assert.True(File.Exists(Path.Combine(outside, "game.exe")));
        }
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public async Task Run_FolderLeftWithLockedFile_ProfileRemnants()
    {
        var (kit, profile) = Arrange();
        using (kit)
        {
            kit.ProfileApi.OnSuccess = (_, _) => kit.ProfileList.Keys.Remove(Sid);
            var locked = Path.Combine(profile, "NTUSER.DAT");
            using (new FileStream(locked, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                var result = await kit.Delete().RunAsync(TestContext.Current.CancellationToken);

                Assert.Equal(CleanupStepResult.Failure("profile-remnants"), result);
            }
        }
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public async Task Run_BakKeyLeft_ProfileRemnants()
    {
        var (kit, _) = Arrange();
        using (kit)
        {
            kit.ProfileList.Keys.Add(Sid + ".bak");

            var result = await kit.Delete().RunAsync(TestContext.Current.CancellationToken);

            Assert.Equal(CleanupStepResult.Failure("profile-remnants"), result);
        }
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public async Task Run_NoProfileRegistered_SucceedsWithoutDelete()
    {
        using var kit = new CleanupStepKit();

        var result = await kit.Delete().RunAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Empty(kit.ProfileApi.Calls);
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public async Task Run_RegisteredButNotVerifiable_ProfileDeleteFailedNothingDeleted()
    {
        // Il localizzatore (070) rifiuta il profilo (es. fuori da ProfilesDirectory): mai DeleteProfileW ne' cancellazioni.
        using var kit = new CleanupStepKit();
        kit.ProfileList.Keys.Add(Sid);

        var result = await kit.Delete().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CleanupStepResult.Failure("profile-delete-failed"), result);
        Assert.Empty(kit.ProfileApi.Calls);
    }

    [Theory]
    [Trait("Req", "SC-07")]
    [InlineData("S-1-5-18")]
    [InlineData("S-1-5-21-1-2-3-500")]
    [InlineData("S-1-5-21-1-2-3-999")]
    [InlineData("S-1-5-21-9-8-7-1001")]
    public async Task Run_SidNotAllowed_ProfileDeleteFailedNoPlatformCall(string sid)
    {
        var (kit, profile) = Arrange();
        using (kit)
        {
            kit.UseAccounts(new System.Security.Principal.SecurityIdentifier(sid));

            var result = await kit.Delete().RunAsync(TestContext.Current.CancellationToken);

            Assert.Equal(CleanupStepResult.Failure("profile-delete-failed"), result);
            Assert.Empty(kit.ProfileApi.Calls);
            Assert.Equal(0, kit.Locator.Calls);
            Assert.True(Directory.Exists(profile));
        }
    }

    // Req: SC-07 - piano 077, criterio 4: guardia che rifiuta l'account (amministratore) = nessuna eliminazione, client-account-rejected.
    [Fact]
    [Trait("Req", "SC-07")]
    public async Task Run_ClientAccountRejected_NoDeleteNoProfileTouched()
    {
        var (kit, profile) = Arrange();
        using (kit)
        {
            kit.Groups.Result = (_, _) => Underdome.Agent.Identity.ClientGroupCheck.Administrator;

            var result = await kit.Delete().RunAsync(TestContext.Current.CancellationToken);

            Assert.Equal(CleanupStepResult.Failure("client-account-rejected"), result);
            Assert.Empty(kit.ProfileApi.Calls);
            Assert.Equal(0, kit.Locator.Calls);
            Assert.Equal(0, kit.ProfileList.Calls);
            Assert.True(Directory.Exists(profile));
            Assert.Null(kit.RunState.ProfileDeletionStartedUtc);
        }
    }
}
