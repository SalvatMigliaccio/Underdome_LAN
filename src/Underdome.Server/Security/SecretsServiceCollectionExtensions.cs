using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Underdome.Server.Security;

/// <summary>Registrazione di <see cref="ISecretProtector"/> (piano 008, par. 5.1).</summary>
public static class SecretsServiceCollectionExtensions
{
    /// <summary>Registra <see cref="DpapiSecretProtector"/>. Il server gira solo su Windows (Q18): su un
    /// altro sistema operativo la registrazione fallisce e il server non parte.</summary>
    // Req: MN-03
    public static IServiceCollection AddUnderdomeSecrets(this IServiceCollection services)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("MN-03: i segreti del server richiedono DPAPI (solo Windows).");
        }

        services.TryAddSingleton<ISecretProtector, DpapiSecretProtector>();
        return services;
    }
}
