// Scheletro del server (piano 001, M1). Nessuna logica applicativa fino a M2.
// Porte e percorsi vengono solo dalla configurazione (NF-09, D-25): qui non c'e' alcun valore.

var builder = WebApplication.CreateBuilder(args);

// Impostazioni locali non versionate (vedi appsettings.Local.json.example).
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);

// Innocuo da console; attivo solo quando il processo e' avviato dal Service Control Manager (SV-01, M2).
builder.Services.AddWindowsService();

var app = builder.Build();

// Unico endpoint (Q09): segnala che il server e' su, senza dati interni.
app.MapGet("/health", () => Results.Text("ok"));

await app.RunAsync().ConfigureAwait(false);

/// <summary>Esposto per <c>WebApplicationFactory</c> nei test di integrazione.</summary>
public partial class Program;
