// Agente simulato da console (piano 010), solo per lo sviluppo e per le prove sul PC pilota prima dell'agente
// vero (M4). Si registra con un codice monouso, si collega all'hub /hubs/agent con il token nell'intestazione
// Authorization (mai in query string), manda Hello e un Heartbeat periodico, si chiude con Ctrl+C.
// Il token resta solo in memoria e non si stampa mai (SC-13).
// Fiducia nel certificato del server:
//   --ca <root.cer>            solo la CA indicata (CustomRootTrust), come fara' l'agente vero (par. 4);
//   --trust-dev-certificate    in Development: accetta il certificato di sviluppo, solo con indirizzo localhost/loopback;
//   nessuna opzione            validazione standard di Windows.
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Tools.FakeAgent;

FakeAgentOptions options;
try
{
    options = FakeAgentOptions.Parse(args);
}
catch (ArgumentException ex)
{
    await Console.Error.WriteLineAsync(ex.Message).ConfigureAwait(false);
    await Console.Error.WriteLineAsync(FakeAgentOptions.Usage).ConfigureAwait(false);
    return 64;
}

using var trust = CertificateTrust.Create(options);
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

// 1. Registrazione con il codice monouso.
using var handler = new HttpClientHandler
{
    AllowAutoRedirect = false,
    ServerCertificateCustomValidationCallback = (_, cert, chain, errors) => trust.Validate(cert, chain, errors),
};
using var http = new HttpClient(handler) { BaseAddress = options.Server };
var macAddress = options.MacAddress;
EnrollResponse enrollment;
using (var response = await http.PostAsJsonAsync(
    new Uri(AgentProtocol.EnrollPath, UriKind.Relative),
    new EnrollRequest(options.Code, macAddress, FakeAgentOptions.AgentVersion),
    stop.Token).ConfigureAwait(false))
{
    if (response.StatusCode != HttpStatusCode.OK)
    {
        await Console.Error.WriteLineAsync(
            $"Registrazione rifiutata: {(int)response.StatusCode} {response.StatusCode} (401 = codice errato o scaduto, 429 = troppi tentativi).")
            .ConfigureAwait(false);
        return 1;
    }

    enrollment = await response.Content.ReadFromJsonAsync<EnrollResponse>(stop.Token).ConfigureAwait(false)
        ?? throw new InvalidOperationException("Risposta di registrazione vuota.");
}

Console.WriteLine($"Registrata come postazione {enrollment.StationNumber} ({enrollment.StationId}). Token ricevuto (non mostrato).");

// 2. Collegamento all'hub: solo WebSocket, token nell'intestazione.
var token = enrollment.Token;
var connection = new HubConnectionBuilder()
    .WithUrl(new Uri(options.Server, AgentProtocol.HubPath), o =>
    {
        o.Transports = HttpTransportType.WebSockets;
        o.SkipNegotiation = true;
        o.Headers["Authorization"] = "Bearer " + token;
        o.WebSocketConfiguration = ws => ws.RemoteCertificateValidationCallback = (_, cert, chain, errors) => trust.Validate(cert, chain, errors);
    })
    .Build();
await using (connection.ConfigureAwait(false))
{
    connection.On<CommandEnvelope>(AgentProtocol.ClientMethods.ExecuteCommand,
        c => Console.WriteLine($"Comando ricevuto: {c.Type} ({c.CommandId}), scade {c.ExpiresAt:O}"));
    connection.On<SessionView>(AgentProtocol.ClientMethods.SessionUpdated,
        s => Console.WriteLine($"Sessione aggiornata: {s.SessionId} {s.Status}, {s.AmountCents} centesimi"));
    connection.Closed += error =>
    {
        Console.WriteLine("Connessione chiusa dal server" + (error is null ? "." : $": {error.Message}"));
        stop.Cancel();
        return Task.CompletedTask;
    };

    await connection.StartAsync(stop.Token).ConfigureAwait(false);
    var hello = await connection.InvokeAsync<HelloResponse>(
        AgentProtocol.ServerMethods.Hello,
        new AgentHello(AgentProtocol.Version, FakeAgentOptions.AgentVersion, macAddress, StationState.Ready, null, 0, null, 0,
            DateTimeOffset.UtcNow),
        stop.Token).ConfigureAwait(false);
    var config = hello.Config;
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"Online. {config.DisplayName} (profilo {config.ProfileName}), tariffa {config.RateCentsPerHour} cent/h, minimo {config.MinimumMinutes} min, ora del server {hello.ServerTime:O}."));
    Console.WriteLine($"Heartbeat ogni {config.HeartbeatIntervalSeconds} s. Ctrl+C per chiudere.");

    // 3. Heartbeat finche' non arriva Ctrl+C o il server chiude.
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(config.HeartbeatIntervalSeconds));
    try
    {
        do
        {
            await connection.InvokeAsync(AgentProtocol.ServerMethods.Heartbeat,
                new StationStatus(StationState.Ready, null, null, 0.5m, Environment.WorkingSet), stop.Token).ConfigureAwait(false);
            Console.WriteLine($"{DateTimeOffset.Now:HH:mm:ss} heartbeat inviato");
        }
        while (await timer.WaitForNextTickAsync(stop.Token).ConfigureAwait(false));
    }
    catch (OperationCanceledException)
    {
        // Ctrl+C o connessione chiusa.
    }

    await connection.StopAsync(CancellationToken.None).ConfigureAwait(false);
    Console.WriteLine("Agente simulato chiuso.");
}

return 0;
