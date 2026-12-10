// Scheletro dell'agente di postazione (piano 002, M1). Nessuna logica fino a M4.
// Nessun servizio in background, codice nativo, accesso a processi o WTS (AG-11, AG-12).

var builder = Host.CreateApplicationBuilder(args);

// Impostazioni locali non versionate (vedi appsettings.Local.json.example).
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);

// Il nome del servizio viene solo dalla configurazione (NF-09).
var serviceName = builder.Configuration["Agent:ServiceName"];
if (string.IsNullOrWhiteSpace(serviceName))
{
    throw new InvalidOperationException("Missing configuration value 'Agent:ServiceName'.");
}

// Innocuo da console; attivo solo quando il processo e' avviato dal Service Control Manager (AG-01, M4).
builder.Services.AddWindowsService(options => options.ServiceName = serviceName);

await builder.Build().RunAsync().ConfigureAwait(false);
