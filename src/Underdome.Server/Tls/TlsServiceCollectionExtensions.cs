using System.Security.Authentication;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Underdome.Server.Hosting;
using Underdome.Server.Security;

namespace Underdome.Server.Tls;

/// <summary>Registrazione dei certificati HTTPS (piano 008). Da chiamare dopo <c>AddUnderdomeHosting</c>
/// (serve la cartella dei dati) e prima di <c>AddUnderdomePersistence</c>: con certificati non utilizzabili
/// il server si ferma prima di aprire e migrare il database.</summary>
public static class TlsServiceCollectionExtensions
{
    // Req: SC-13, D-24, MN-03, NF-09
    public static IServiceCollection AddUnderdomeTls(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddUnderdomeSecrets();

        services.AddOptions<TlsOptions>()
            .Bind(configuration.GetSection(TlsOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<TlsOptions>, TlsOptionsValidator>();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<TlsOptions>>().Value;
            var paths = sp.GetRequiredService<DataPaths>();
            return new ServerCertificateProvider(
                options,
                paths.Resolve(options.CertificateDirectory),
                sp.GetRequiredService<ISecretProtector>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<ServerCertificateProvider>>(),
                // Req: D-31 - stessa politica della cartella dei dati, anche per un percorso assoluto.
                new CertificateAclPolicy(paths.RestrictAcl, paths.EnforceAcl));
        });
        services.AddHostedService<ServerCertificateInitializer>();
        services.AddHostedService<CertificateExpiryMonitor>();

        // In SelfSigned ogni endpoint HTTPS usa il certificato generato: Kestrel non ripiega mai sul
        // certificato di sviluppo (TransportSecurityRules R4 vieta i certificati in configurazione).
        // Opzioni e certificato si leggono solo quando Kestrel apre gli endpoint (dopo la validazione e
        // ServerCertificateInitializer): WebApplication.Build() crea gia' le opzioni di Kestrel, e un errore
        // li' non passerebbe da HostRunner (niente codice di uscita 3).
        services.AddOptions<KestrelServerOptions>()
            .Configure<IServiceProvider>((kestrel, sp) => kestrel.ConfigureHttpsDefaults(https =>
            {
                if (sp.GetRequiredService<IOptions<TlsOptions>>().Value.Mode != TlsMode.SelfSigned)
                {
                    return;
                }

                https.ServerCertificate = sp.GetRequiredService<ServerCertificateProvider>().GetServerCertificate();
                https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
            }));

        return services;
    }
}
