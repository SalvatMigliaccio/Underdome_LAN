// Host del server (piano 007). Program.cs non contiene logica: ogni piano aggiunge una riga
// builder.Services.AddUnderdomeXxx(...) / app.MapUnderdomeXxx().
// Porte, nome del servizio e cartelle vengono solo dalla configurazione (NF-09, D-25, SV-05).
// Req: MN-03 – nessun User Secrets: i segreti stanno cifrati con DPAPI (piano 008).
// Piano 010: "Underdome.Server.exe admin …" esegue la riga di comando di amministrazione (D-29) e non avvia il server.
using Underdome.Server.Admin;
using Underdome.Server.Agents;
using Underdome.Server.Backup;
using Underdome.Server.Catalog;
using Underdome.Server.Commands;
using Underdome.Server.Hosting;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Panel.Endpoints;
using Underdome.Server.Panel.Hosting;
using Underdome.Server.Persistence;
using Underdome.Server.Sessions;
using Underdome.Server.Tls;
using Underdome.Server.Wake;

if (AdminCli.IsAdminCommand(args))
{
    return await AdminCli.RunFromCommandLineAsync(args).ConfigureAwait(false);
}

var builder = ServerHostBuilder.CreateBuilder(args);
builder.Services.AddUnderdomeHosting(builder.Configuration);
builder.Services.AddUnderdomeTls(builder.Configuration);
builder.Services.AddUnderdomePersistence(builder.Configuration);
builder.Services.AddUnderdomeBackup(builder.Configuration);
builder.Services.AddUnderdomeAgents(builder.Configuration);
builder.Services.AddUnderdomePanelAuth(builder.Configuration);
builder.Services.AddUnderdomePanelHosting(builder.Configuration);
builder.Services.AddUnderdomePanelApi();
builder.Services.AddUnderdomeStationsAndCommands(builder.Configuration);
builder.Services.AddUnderdomeSessions(builder.Configuration);
builder.Services.AddUnderdomeAgentIngestion();
builder.Services.AddUnderdomeWake(builder.Configuration);
builder.Services.AddUnderdomeCatalog(builder.Configuration);

var app = builder.Build();
app.UseUnderdomePanelSecurityHeaders();
app.UseUnderdomeAgents();
app.UseUnderdomePanelStaticFiles();
app.MapUnderdomeHealth();
app.MapUnderdomeAgents();
app.MapUnderdomeAgentCatalog();
app.MapUnderdomePanelAuth();
app.MapUnderdomePanelApi();
app.MapUnderdomePanelSpaFallback();

return await HostRunner.RunAsync(app).ConfigureAwait(false);

/// <summary>Esposto per <c>WebApplicationFactory</c> nei test di integrazione.</summary>
public partial class Program;
