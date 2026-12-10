using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Underdome.Server.Tests.Support;

/// <summary>Ambiente dell'host per i test che costruiscono i servizi a mano (D-31: le ACL dipendono dall'ambiente).</summary>
public sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
{
    public static TestHostEnvironment Development => new(Environments.Development);

    public static TestHostEnvironment Production => new(Environments.Production);

    public string EnvironmentName { get; set; } = environmentName;

    public string ApplicationName { get; set; } = "Underdome.Server";

    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
