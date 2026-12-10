// Host del server (piano 007). Program.cs non contiene logica: ogni piano aggiunge una riga
// builder.Services.AddUnderdomeXxx(...) / app.MapUnderdomeXxx().
// Porte, nome del servizio e cartelle vengono solo dalla configurazione (NF-09, D-25, SV-05).
// Req: MN-03 – nessun User Secrets: i segreti stanno cifrati con DPAPI (piano 008).
// Piano 010: qui si aggiungera' "if (args is ["admin", ..]) return await AdminCli.RunAsync(...)".
using Underdome.Server.Backup;
using Underdome.Server.Hosting;
using Underdome.Server.Persistence;
using Underdome.Server.Tls;

var builder = ServerHostBuilder.CreateBuilder(args);
builder.Services.AddUnderdomeHosting(builder.Configuration);
builder.Services.AddUnderdomeTls(builder.Configuration);
builder.Services.AddUnderdomePersistence(builder.Configuration);
builder.Services.AddUnderdomeBackup(builder.Configuration);

var app = builder.Build();
app.MapUnderdomeHealth();

return await HostRunner.RunAsync(app).ConfigureAwait(false);

/// <summary>Esposto per <c>WebApplicationFactory</c> nei test di integrazione.</summary>
public partial class Program;
