using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.Configuration.UserSecrets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;
using Underdome.Server.Hosting;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Hosting;

// Piano 007, criteri 6, 7 e 9 (parte "cartella creata" con l'host vero).
public sealed class HostConfigurationTests
{
    // Req: MN-03 - nessun User Secrets: i segreti stanno cifrati con DPAPI (piano 008).
    [Fact]
    [Trait("Req", "MN-03")]
    public void ServerAssembly_HasNoUserSecretsIdAttribute()
    {
        Assert.Null(typeof(Program).Assembly.GetCustomAttribute<UserSecretsIdAttribute>());
    }

    [Fact]
    [Trait("Req", "MN-03")]
    public async Task Configuration_Development_HasNoUserSecretsSource()
    {
        await using var factory = new UnderdomeServerFactory(Environments.Development);
        using var client = factory.CreateClient();

        var root = Assert.IsAssignableFrom<IConfigurationRoot>(factory.Services.GetRequiredService<IConfiguration>());
        var jsonPaths = root.Providers.OfType<JsonConfigurationProvider>()
            .Select(p => (p.Source.Path ?? string.Empty) + "|" + (p.Source.FileProvider is Microsoft.Extensions.FileProviders.PhysicalFileProvider physical ? physical.Root : string.Empty))
            .ToList();

        Assert.NotEmpty(jsonPaths);
        Assert.DoesNotContain(jsonPaths, p =>
            p.Contains("secrets.json", StringComparison.OrdinalIgnoreCase)
            || p.Contains("UserSecrets", StringComparison.OrdinalIgnoreCase));
    }

    // Req: SV-01 - il nome del servizio viene da Service:Name.
    [Fact]
    [Trait("Req", "SV-01")]
    public async Task WindowsServiceLifetimeOptions_ServiceName_ComesFromConfiguration()
    {
        await using var factory = new UnderdomeServerFactory()
            .WithSettings(new Dictionary<string, string?> { ["Service:Name"] = "TestName" });
        using var client = factory.CreateClient();

        var options = factory.Services.GetRequiredService<IOptions<WindowsServiceLifetimeOptions>>().Value;

        Assert.Equal("TestName", options.ServiceName);
    }

    [Fact]
    [Trait("Req", "SV-01")]
    public async Task WindowsServiceLifetimeOptions_DefaultConfiguration_IsUnderdomeServer()
    {
        await using var factory = new UnderdomeServerFactory("Production");
        using var client = factory.CreateClient();

        var options = factory.Services.GetRequiredService<IOptions<WindowsServiceLifetimeOptions>>().Value;

        Assert.Equal("UnderdomeServer", options.ServiceName);
    }

    [Fact]
    [Trait("Req", "SV-01")]
    public async Task CreateClient_EmptyServiceName_HostDoesNotStart()
    {
        await using var factory = new UnderdomeServerFactory()
            .WithSettings(new Dictionary<string, string?> { ["Service:Name"] = string.Empty });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.CreateClient());

        Assert.Equal(1002, Assert.Single(ex.Records).Id.Id);
    }

    // Req: SC-13, NF-09 - la cartella dei dati viene dalla configurazione e si crea all'avvio.
    [Fact]
    [Trait("Req", "NF-09")]
    public async Task HostStart_DataDirectoryMissing_IsCreated()
    {
        await using var factory = new UnderdomeServerFactory();
        Assert.False(Directory.Exists(factory.DataDirectory));

        using var client = factory.CreateClient();

        Assert.True(Directory.Exists(factory.DataDirectory));
        Assert.Equal(Path.GetFullPath(factory.DataDirectory), factory.Services.GetRequiredService<DataPaths>().Root);
    }

    [Theory]
    [InlineData("relativa\\cartella")]
    [InlineData("%UNDERDOME_VARIABILE_INESISTENTE%\\Server")]
    [Trait("Req", "NF-09")]
    public async Task CreateClient_DataDirectoryNotAbsolute_HostDoesNotStart(string dataDirectory)
    {
        await using var factory = new UnderdomeServerFactory()
            .WithSettings(new Dictionary<string, string?> { ["Storage:DataDirectory"] = dataDirectory });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.CreateClient());

        var record = Assert.Single(ex.Records);
        Assert.Equal(1002, record.Id.Id);
        Assert.Contains("Storage:DataDirectory", record.Message, StringComparison.Ordinal);
    }
}
