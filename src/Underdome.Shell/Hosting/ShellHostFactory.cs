using System.IO;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;
using Microsoft.Extensions.Options;
using Underdome.Shell.Configuration;

namespace Underdome.Shell.Hosting;

/// <summary>
/// Host della shell (piano 051, par. 5.2). Con <c>developmentBuild = false</c> (Release): nessuna variabile d'ambiente, nessuna
/// riga di comando, nessun <c>appsettings.{Environment}.json</c>; unica fonte <c>appsettings.json</c> di
/// <see cref="AppContext.BaseDirectory"/> (o di <paramref name="contentRoot"/> nei test), ambiente sempre <c>Production</c>.
/// Con <c>developmentBuild = true</c> (Debug, solo PC di sviluppo): comportamento del piano 042.
/// </summary>
// Req: SC-01, SC-12, NF-09, Q70
internal static class ShellHostFactory
{
    public const string ApplicationName = "Underdome.Shell";

    public static IHost Create(string[] args, bool developmentBuild) => Create(args, developmentBuild, AppContext.BaseDirectory);

    internal static IHost Create(string[] args, bool developmentBuild, string contentRoot)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentRoot);

        HostApplicationBuilder builder;
        if (developmentBuild)
        {
            builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
            {
                Args = args,
                ContentRootPath = contentRoot,
            });
        }
        else
        {
            builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
            {
                DisableDefaults = true,
                EnvironmentName = Environments.Production,
                ContentRootPath = contentRoot,
                ApplicationName = ApplicationName,
            });
            builder.Configuration.AddJsonFile(Path.Combine(contentRoot, "appsettings.json"), optional: false, reloadOnChange: false);
        }

        builder.Logging.ClearProviders();
        builder.Logging.AddConfiguration(builder.Configuration.GetSection("Logging"));
        // Sorgente registrata dall'installazione (piano 046): se manca, i log si perdono senza errori.
        builder.Logging.AddEventLog(new EventLogSettings
        {
            SourceName = builder.Configuration["Logging:EventLog:SourceName"] ?? ApplicationName,
            LogName = builder.Configuration["Logging:EventLog:LogName"] ?? "Application",
        });
        if (builder.Environment.IsDevelopment())
        {
            builder.Logging.AddDebug();
        }

        builder.Services.AddSingleton<IValidateOptions<ShellOptions>, ShellOptionsValidator>();
        builder.Services.AddOptions<ShellOptions>().Bind(builder.Configuration.GetSection(ShellOptions.SectionName));
        var host = builder.Build();

        if (!developmentBuild && args.Length > 0)
        {
            // Mai il contenuto degli argomenti nel log: solo il fatto che sono stati ignorati.
            ShellLog.ShellArgumentsIgnored(host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(ApplicationName));
        }

        return host;
    }
}
