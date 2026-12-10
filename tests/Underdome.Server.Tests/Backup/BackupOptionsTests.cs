using Microsoft.Extensions.DependencyInjection;
using Underdome.Server.Backup;
using Underdome.Server.Persistence;
using Underdome.Server.Tests.Support;
using Underdome.Server.Time;

namespace Underdome.Server.Tests.Backup;

// Req: NF-09, SV-03 - orario, destinazione, etichetta e conservazione solo da configurazione;
// valori non validi (RetentionDays < 30, orario 25:00, fuso sconosciuto) impediscono l'avvio (criterio 8).
public sealed class BackupOptionsTests
{
    private static BackupOptions Valid() => new()
    {
        LocalDirectory = "backups",
        DailyAtLocalTime = "05:00",
        Destination = string.Empty,
        ExpectedVolumeLabel = string.Empty,
        RetentionDays = 30,
        LocalRetentionDays = 7,
        PreMigrationRetentionDays = 90,
        CatchUpAfterHours = 24,
        StartupDelaySeconds = 120,
        IncludeMedia = true,
        MediaDirectory = "media",
    };

    [Fact]
    [Trait("Req", "NF-09")]
    public void Validator_DefaultsOfPlan_AreValid()
    {
        Assert.True(new BackupOptionsValidator().Validate(null, Valid()).Succeeded);
    }

    public static TheoryData<string, string> Invalid => new()
    {
        { "RetentionDays=7", "RetentionDays" },
        { "RetentionDays=29", "RetentionDays" },
        { "DailyAtLocalTime=25:00", "DailyAtLocalTime" },
        { "DailyAtLocalTime=", "DailyAtLocalTime" },
        { "DailyAtLocalTime=5", "DailyAtLocalTime" },
        { "Destination=UnderdomeBackup", "Destination" },
        { "LocalRetentionDays=0", "LocalRetentionDays" },
        { "PreMigrationRetentionDays=0", "PreMigrationRetentionDays" },
        { "CatchUpAfterHours=0", "CatchUpAfterHours" },
        { "StartupDelaySeconds=-1", "StartupDelaySeconds" },
        { "MediaDirectory=", "MediaDirectory" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    [Trait("Req", "NF-09")]
    [Trait("Req", "SV-03")]
    public void Validator_InvalidValue_Fails(string assignment, string key)
    {
        var options = Valid();
        var (name, value) = (assignment.Split('=')[0], assignment.Split('=')[1]);
        var property = typeof(BackupOptions).GetProperty(name)!;
        property.SetValue(options, property.PropertyType == typeof(int) ? int.Parse(value, System.Globalization.CultureInfo.InvariantCulture) : value);

        var result = new BackupOptionsValidator().Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Backup:" + key, result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Validator_AbsoluteDestination_IsValid()
    {
        var options = Valid();
        options.Destination = @"E:\UnderdomeBackup";
        options.ExpectedVolumeLabel = "UNDERDOME-BK";

        Assert.True(new BackupOptionsValidator().Validate(null, options).Succeeded);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void ServerTimeZone_UnknownId_Fails()
    {
        var validator = new ServerOptionsValidator();

        Assert.True(validator.Validate(null, new ServerOptions { TimeZone = "Europe/Rome" }).Succeeded);
        Assert.True(validator.Validate(null, new ServerOptions { TimeZone = "Marte/Olympus" }).Failed);
        Assert.True(validator.Validate(null, new ServerOptions { TimeZone = string.Empty }).Failed);
    }

    [Theory]
    [InlineData("Backup:RetentionDays", "7", "SV-03")]
    [InlineData("Backup:DailyAtLocalTime", "25:00", "DailyAtLocalTime")]
    [InlineData("Server:TimeZone", "Marte/Olympus", "Server:TimeZone")]
    [Trait("Req", "NF-09")]
    [Trait("Req", "SV-03")]
    public async Task Startup_InvalidBackupConfiguration_IsRefusedWithExitCode3(string key, string value, string expected)
    {
        await using var factory = new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?> { [key] = value });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.Services);

        // 1002 = InvalidConfiguration: HostRunner esce con codice 3 (piano 007).
        var record = Assert.Single(ex.Records);
        Assert.Equal(1002, record.Id.Id);
        Assert.Contains(expected, record.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task Startup_DefaultConfiguration_RegistersBackupFromAppSettings()
    {
        await using var factory = new UnderdomeServerFactory();

        var options = factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<BackupOptions>>().Value;

        // Valori di appsettings.json (Q33), nessuno nel codice.
        Assert.Equal("05:00", options.DailyAtLocalTime);
        Assert.Equal(30, options.RetentionDays);
        Assert.Equal(7, options.LocalRetentionDays);
        Assert.Equal(90, options.PreMigrationRetentionDays);
        Assert.Equal(24, options.CatchUpAfterHours);
        Assert.Equal(120, options.StartupDelaySeconds);
        Assert.Equal(string.Empty, options.Destination);
        Assert.Equal("Europe/Rome", factory.Services.GetRequiredService<ServerTimeZone>().Zone.Id);
        Assert.IsType<BackupRunner>(factory.Services.GetRequiredService<IBackupRunner>());
    }
}
