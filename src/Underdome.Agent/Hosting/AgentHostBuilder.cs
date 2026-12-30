using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Catalog;
using Underdome.Agent.Cleanup;
using Underdome.Agent.Closing;
using Underdome.Agent.Commands;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Enrollment;
using Underdome.Agent.Identity;
using Underdome.Agent.Launching;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Pipes;
using Underdome.Agent.Power;
using Underdome.Agent.Processes;
using Underdome.Agent.Security;
using Underdome.Agent.Session;
using Underdome.Agent.Shell;
using Underdome.Agent.Storage;
using Underdome.Agent.Tls;

namespace Underdome.Agent.Hosting;

/// <summary>
/// Costruzione dell'host (piano 036, par. 5.1). Fonti di configurazione in ordine: <c>appsettings.json</c>,
/// <c>appsettings.{Environment}.json</c>, <c>appsettings.Local.json</c> (non versionato), <c>&lt;DataDirectory&gt;\agent.settings.json</c>
/// (scritto da <c>enroll</c>), riga di comando. Nessuna variabile d'ambiente oltre a quelle <c>DOTNET_</c> dell'host.
/// </summary>
// Req: NF-09, AG-01, SC-13
internal static class AgentHostBuilder
{
    public static HostApplicationBuilder Create(AgentCommandLine commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = commandLine.HostArgs,

            // Come servizio la cartella corrente e' System32: la configurazione sta accanto all'eseguibile.
            ContentRootPath = AppContext.BaseDirectory,
        });

        ConfigureSources(builder.Configuration, commandLine.HostArgs);
        AddAgentCore(builder.Services, builder.Configuration);

        if (commandLine.Command == AgentCommand.Run)
        {
            // Il nome del servizio viene solo dalla configurazione (NF-09); innocuo da console.
            builder.Services.AddWindowsService(options => options.ServiceName = builder.Configuration["Agent:ServiceName"] ?? string.Empty);
            AddAgentRuntime(builder.Services);
        }

        return builder;
    }

    /// <summary>Aggiunge le impostazioni locali e quelle di registrazione e rimette la riga di comando in cima.</summary>
    internal static void ConfigureSources(IConfigurationManager configuration, string[] hostArgs)
    {
        // Solo le variabili DOTNET_ dell'host: niente segreti o impostazioni da variabili d'ambiente generiche.
        var sources = configuration.Sources;
        for (var i = sources.Count - 1; i >= 0; i--)
        {
            if (sources[i] is EnvironmentVariablesConfigurationSource { Prefix: null or "" })
            {
                sources.RemoveAt(i);
            }
        }

        configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
        var dataDirectory = configuration["Agent:DataDirectory"];
        if (!string.IsNullOrWhiteSpace(dataDirectory))
        {
            var expanded = Environment.ExpandEnvironmentVariables(dataDirectory.Trim());
            if (Path.IsPathFullyQualified(expanded))
            {
                configuration.AddJsonFile(DataDirectories.SettingsPathFor(expanded), optional: true, reloadOnChange: false);
            }
        }

        configuration.AddCommandLine(hostArgs);
    }

    /// <summary>Servizi comuni a esecuzione e sottocomandi.</summary>
    internal static void AddAgentCore(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AgentOptions>().Bind(configuration.GetSection(AgentOptions.SectionName)).ValidateOnStart();
        services.AddSingleton(SystemFolders.System);
        services.AddSingleton<IValidateOptions<AgentOptions>, AgentOptionsValidator>();
        services.AddSingleton(TimeProvider.System);

        services.AddSingleton<IAclInspector, WindowsAclInspector>();
        // Piano 052: cartelle in ProgramData create e verificate senza seguire collegamenti (servono anche a enroll).
        services.AddSingleton<IFileSystemSecurity, WindowsFileSystemSecurity>();
        services.AddSingleton<IClientAccountResolver, ClientAccountResolver>();
        services.AddSingleton<ProtectedDirectories>();
        services.AddSingleton<DataDirectories>();
        services.AddSingleton<IJournalFaultInjector>(NoJournalFaults.Instance);
        services.AddSingleton<IAgentJournal>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AgentOptions>>().Value;
            return new AgentJournal(
                sp.GetRequiredService<DataDirectories>().JournalPath,
                options.Journal.ExecutedCommandsRetention,
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<IJournalFaultInjector>());
        });
        services.AddSingleton<ISecretProtector>(sp => DpapiSecretProtector.ForMode(sp.GetRequiredService<IOptions<AgentOptions>>().Value.SessionMode));
        services.AddSingleton<TokenStore>();
        services.AddSingleton<ITokenStore>(sp => sp.GetRequiredService<TokenStore>());
        services.AddSingleton<ServerTrust>();

        services.AddSingleton<IElevationCheck, WindowsElevationCheck>();
        services.AddSingleton<IAgentConsole, SystemAgentConsole>();
        services.AddSingleton<IMacAddressResolver>(sp => new MacAddressResolver(sp.GetRequiredService<IOptions<AgentOptions>>().Value.MacAddressOverride));
        services.AddSingleton<IAgentHttpHandlerFactory, AgentHttpHandlerFactory>();
        services.AddTransient<EnrollCommand>();
        services.AddTransient<StatusCommand>();
    }

    /// <summary>Servizi dell'esecuzione normale. I controlli di avvio sono il primo servizio: niente parte prima.</summary>
    internal static void AddAgentRuntime(IServiceCollection services)
    {
        services.AddHostedService<AgentStartupChecks>();

        // Piano 037: stato locale, collegamento al server, coda degli eventi, heartbeat, avvisi, sequenza di avvio.
        services.AddSingleton<IAgentClock, AgentClock>();
        services.AddSingleton<ILocalStateStore, LocalStateStore>();
        services.AddSingleton<ServerDataStore>();
        services.AddSingleton<AlertQueue>();
        services.AddSingleton<IAlertReporter>(sp => sp.GetRequiredService<AlertQueue>());
        services.AddSingleton<EventDeliveryTracker>();
        services.AddSingleton<IEventDelivery>(sp => sp.GetRequiredService<EventDeliveryTracker>());
        services.AddSingleton<ReconnectPolicy>();
        services.AddSingleton<IHubConnectionFactory, HubConnectionFactory>();
        services.AddSingleton<HelloReconciler>();
        services.AddSingleton<ServerLink>();
        services.AddSingleton<IServerLink>(sp => sp.GetRequiredService<ServerLink>());
        services.AddSingleton<AgentHttpClient>();
        services.AddSingleton<IAgentHttpClient>(sp => sp.GetRequiredService<AgentHttpClient>());
        services.AddSingleton<IProcessMetrics, CurrentProcessMetrics>();

        // Piano 038: comandi, azioni del cliente, pulizia, notifiche alla shell (pipe nel 041, chiusura app e spegnimento nel 045).
        services.AddSingleton<BackgroundWork>();
        services.AddSingleton<IBackgroundWork>(sp => sp.GetRequiredService<BackgroundWork>());
        services.AddSingleton<ShellNotifier>();
        services.AddSingleton<IShellNotifier>(sp => sp.GetRequiredService<ShellNotifier>());
        services.AddSingleton<PendingMessageStore>();
        services.AddSingleton<IClientAppCloser>(sp => sp.GetRequiredService<AppCloser>());
        services.AddSingleton<ICleanupRunner, CleanupRunner>();
        services.AddSingleton<ICommandHandler, SessionCommandHandler>();
        services.AddSingleton<ICommandHandler, StationCommandHandler>();
        services.AddSingleton<ICommandProcessor, CommandProcessor>();
        services.AddSingleton<IClientActions, ClientActions>();
        services.AddHostedService<ShellStateBridge>();

        // Piano 040: sessione del cliente, avvio come utente, elenco dei processi, supervisione della shell.
        services.AddSingleton<IWtsApi, WindowsWtsApi>();
        services.AddSingleton<ClientSessionTracker>();
        services.AddSingleton<IClientSessionTracker>(sp => sp.GetRequiredService<ClientSessionTracker>());
        // Piano 051: valori della macchina letti una volta dall'ambiente del servizio (SYSTEM), filtro su ogni avvio in Wts.
        // Piano 054: ambiente della macchina piu' le sole variabili dell'utente ammesse (Agent:ChildEnvironment:UserVariables).
        services.AddSingleton(_ => TrustedEnvironment.FromCurrentProcess());
        services.AddSingleton<ChildEnvironmentPolicy>();
        // Piano 070: profilo registrato in HKLM (ProfileList), da cui si ricavano le variabili di identita' e cartelle (anche 071).
        services.AddSingleton<IProfileListReader, RegistryProfileListReader>();
        services.AddSingleton<IClientProfileLocator, ClientProfileLocator>();
        services.AddSingleton<IUserProcessLauncher>(sp =>
            sp.GetRequiredService<IOptions<AgentOptions>>().Value.SessionMode == AgentSessionMode.CurrentUser
                ? new CurrentUserProcessLauncher(sp.GetRequiredService<TimeProvider>())
                : new WtsUserProcessLauncher(
                    sp.GetRequiredService<TimeProvider>(),
                    sp.GetRequiredService<ChildEnvironmentPolicy>(),
                    sp.GetRequiredService<IClientProfileLocator>(),
                    sp.GetRequiredService<IOptions<AgentOptions>>(),
                    sp.GetRequiredService<IAlertReporter>(),
                    sp.GetRequiredService<ILogger<WtsUserProcessLauncher>>()));
        services.AddSingleton<IProcessSnapshot, ProcessSnapshot>();
        services.AddSingleton<IProcessExitWaiter, ProcessExitWaiter>();
        // Piano 069, par. 5.3: adozione della shell con un solo handle (percorso, sessione e utente verificati su quello).
        services.AddSingleton<IProcessInspector, NativeProcessInspector>();
        // Piano 054: PID della shell avviata o adottata dal supervisore, l'unico accettato sulla pipe.
        services.AddSingleton<SupervisedShellProcess>();
        services.AddHostedService(sp => sp.GetRequiredService<ClientSessionTracker>());
        services.AddHostedService<ShellSupervisor>();
        // Piano 039: catalogo in cache, immagini locali, voci installate (nessun rilevamento di giochi nuovi, D-33).
        services.AddSingleton<CatalogStore>();
        services.AddSingleton<ICatalogStore>(sp => sp.GetRequiredService<CatalogStore>());
        services.AddSingleton<IMediaCache, MediaCache>();
        services.AddSingleton<IFileProbe, FileProbe>();
        services.AddSingleton<IProtocolHandlerRegistry, RegistryProtocolHandlerRegistry>();
        services.AddSingleton<InstalledDetector>();
        services.AddSingleton<IShellCatalogBuilder, ShellCatalogBuilder>();
        services.AddSingleton<CatalogSync>();
        services.AddSingleton<InstalledScanner>();
        services.AddHostedService(sp => sp.GetRequiredService<CatalogSync>());
        services.AddHostedService(sp => sp.GetRequiredService<InstalledScanner>());

        // Piano 041: named pipe della shell, verifica del chiamante, smistamento dei messaggi, stima al secondo.
        services.AddSingleton<IPipeClientIdentity, NativePipeClientIdentity>();
        services.AddSingleton<PipeClientVerifier>();
        services.AddSingleton<IAppCloseService>(sp => sp.GetRequiredService<AppCloser>());
        services.AddSingleton<SessionTickProducer>();
        services.AddSingleton<SnapshotBuilder>();
        services.AddSingleton<ShellRequestRouter>();
        services.AddSingleton<ShellPipeServer>();
        services.AddHostedService(sp => sp.GetRequiredService<ShellNotifier>());
        services.AddHostedService(sp => sp.GetRequiredService<SessionTickProducer>());
        services.AddHostedService(sp => sp.GetRequiredService<ShellPipeServer>());

        // Piano 044: avvio delle voci (link solo con il gestore di HKLM), riconoscimento dei processi, primo piano e heartbeat.
        services.AddSingleton<ConnectedShellProcess>();
        services.AddSingleton<RunningProcessView>();
        services.AddSingleton<ILauncherHandlerRegistry, RegistryLauncherHandlerRegistry>();
        services.AddSingleton<LaunchCommandResolver>();
        services.AddSingleton<LaunchTracker>();
        services.AddSingleton<ILaunchService, LaunchService>();
        services.AddSingleton<ForegroundTracker>();
        services.AddSingleton<IForegroundTracker>(sp => sp.GetRequiredService<ForegroundTracker>());
        services.AddSingleton<IRuntimeStatusProvider>(sp => sp.GetRequiredService<ForegroundTracker>());
        services.AddSingleton<ProcessMonitor>();
        services.AddHostedService(sp => sp.GetRequiredService<ProcessMonitor>());

        // Piano 045: chiusura delle applicazioni (WM_CLOSE dalla shell, poi terminazione), CloseApp, passo di pulizia,
        // spegnimento e riavvio. L'API reale di spegnimento esiste solo con SessionMode = Wts (CLAUDE.md regola 6).
        services.AddSingleton<LaunchedProcessRegistry>();
        services.AddSingleton<ClosableProcessSelector>();
        services.AddSingleton<IProcessTerminator, NativeProcessTerminator>();
        services.AddSingleton<AppCloser>();
        services.AddSingleton<ICleanupStep, CloseClientApplicationsStep>();
        services.AddSingleton<ICommandHandler, CloseAppCommandHandler>();
        // Piano 071: profilo usa-e-getta e pulizia mirata dei launcher. Logout ed eliminazione del profilo reali solo con
        // SessionMode = Wts (CLAUDE.md regola 6); in CurrentUser i passi si saltano e le API sono disattivate.
        services.AddSingleton<CleanupRunState>();
        services.AddSingleton<IWtsSessions>(sp =>
            sp.GetRequiredService<IOptions<AgentOptions>>().Value.SessionMode == AgentSessionMode.Wts ? new WindowsWtsSessions() : new DisabledWtsSessions());
        services.AddSingleton<IProfileApi>(sp =>
            sp.GetRequiredService<IOptions<AgentOptions>>().Value.SessionMode == AgentSessionMode.Wts ? new WindowsProfileApi() : new DisabledProfileApi());
        services.AddSingleton<IUserHiveReader, RegistryUserHiveReader>();
        services.AddSingleton<IMachineAccountDomain, LocalMachineAccountDomain>();
        // Piano 077, par. 5.2: gruppi dell'utente cliente (NetUserGetLocalGroups e token della sessione) solo con Wts; in CurrentUser
        // sempre ammesso (Q70). Usati dalla guardia della pulizia e dal controllo di avvio.
        services.AddSingleton<IClientGroupMembership>(sp =>
            sp.GetRequiredService<IOptions<AgentOptions>>().Value.SessionMode == AgentSessionMode.Wts
                ? new ClientGroupMembership(
                    sp.GetRequiredService<IOptions<AgentOptions>>(),
                    new NativeLocalGroupReader(),
                    new NativeTokenGroupReader(),
                    new NtAccountGroupNameTranslator())
                : new AllowAllClientGroupMembership());
        services.AddSingleton<ClientAccountStartupCheck>();
        services.AddSingleton<ClientSidGuard>();
        services.AddSingleton<LauncherDataCleaner>();
        services.AddSingleton<ICleanupStep, InspectProfileRedirectionsStep>();
        services.AddSingleton<ICleanupStep, LogoffClientSessionStep>();
        services.AddSingleton<ICleanupStep, DeleteClientProfileStep>();
        services.AddSingleton<ICleanupStep, CleanLauncherDataStep>();
        services.AddSingleton<ICleanupStep, AwaitFreshClientSessionStep>();
        services.AddSingleton<IPowerApi>(sp =>
            sp.GetRequiredService<IOptions<AgentOptions>>().Value.SessionMode == AgentSessionMode.Wts
                ? new WindowsPowerApi()
                : new SimulatedPowerApi(sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SimulatedPowerApi>>()));
        services.AddSingleton<ICommandHandler, PowerCommandHandler>();

        services.AddSingleton<BootState>();
        services.AddSingleton<IBootState>(sp => sp.GetRequiredService<BootState>());
        services.AddSingleton<BootSequence>();

        // Ordine di avvio: i consumatori si iscrivono agli eventi del collegamento prima che parta.
        services.AddHostedService<OutboxSender>();
        services.AddHostedService<AlertSender>();
        services.AddHostedService<CommandDispatcher>();
        services.AddHostedService<HeartbeatSender>();
        services.AddHostedService(sp => sp.GetRequiredService<ServerLink>());
        services.AddHostedService<BootService>();
    }
}
