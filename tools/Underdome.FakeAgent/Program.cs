// Agente simulato interattivo da console (piani 010 e 021), SOLO per lo sviluppo e le prove locali
// del pannello prima dell'agente vero (M4).
// Si registra con un codice monouso oppure riusa un token cifrato DPAPI CurrentUser (--token-file),
// si collega all'hub /hubs/agent con il token nell'intestazione Authorization (mai in query string),
// risponde automaticamente ai comandi del server e accetta comandi brevi interattivi da stdin.
// Il token non viene mai scritto in chiaro su disco ne' stampato in console (SC-13).
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Underdome.Contracts.Agents;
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

// Piano 030, par. 5.3: il codice letto da --code-env esce subito dall'ambiente di questo processo.
if (options.CodeEnvironmentVariable is { } codeVariable)
{
    Environment.SetEnvironmentVariable(codeVariable, null);
}

using var trust = CertificateTrust.Create(options);
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

// SC-13: AllowAutoRedirect = false e validazione certificato esplicita.
using var handler = new HttpClientHandler
{
    AllowAutoRedirect = false,
    ServerCertificateCustomValidationCallback = (_, cert, chain, errors) => trust.Validate(cert, chain, errors),
};
using var http = new HttpClient(handler) { BaseAddress = options.Server };

// 1. Acquisizione token: registrazione con --code oppure lettura da --token-file (DPAPI CurrentUser).
string token;
if (!string.IsNullOrWhiteSpace(options.Code))
{
    var outcome = await EnrollmentClient.EnrollAsync(http, options.Code, options.MacAddress, stop.Token).ConfigureAwait(false);
    if (outcome.NetworkError is { } networkError)
    {
        await Console.Error.WriteLineAsync(EnrollmentClient.FormatUnreachable(options.Server, networkError)).ConfigureAwait(false);
        return 1;
    }

    if (outcome.Response is not { } enrollment)
    {
        var status = outcome.RejectedStatus ?? HttpStatusCode.InternalServerError;
        await Console.Error.WriteLineAsync(
            $"Registrazione rifiutata: {(int)status} {status} (401 = codice errato o scaduto, 429 = troppi tentativi).")
            .ConfigureAwait(false);
        return 1;
    }

    token = enrollment.Token;
    Console.WriteLine($"Registrata come postazione {enrollment.StationNumber} ({enrollment.StationId}). Token ricevuto (non mostrato).");

    if (!string.IsNullOrWhiteSpace(options.TokenFile))
    {
        DevTokenStore.Save(options.TokenFile, token);
        Console.WriteLine($"Token salvato cifrato (DPAPI CurrentUser) in: {options.TokenFile}");
    }
}
else
{
    try
    {
        if (!DevTokenStore.TryLoad(options.TokenFile!, out var loaded) || string.IsNullOrWhiteSpace(loaded))
        {
            await Console.Error.WriteLineAsync(
                $"File token non trovato ({options.TokenFile}): specificare anche --code per la prima registrazione.")
                .ConfigureAwait(false);
            return 1;
        }

        token = loaded;
        Console.WriteLine($"Token caricato da archivio cifrato DPAPI CurrentUser: {options.TokenFile}");
    }
    catch (Exception ex) when (ex is CryptographicException or IOException or PlatformNotSupportedException)
    {
        await Console.Error.WriteLineAsync(
            $"Impossibile leggere il file token cifrato: {ex.Message} Ripetere la registrazione con --code.")
            .ConfigureAwait(false);
        return 1;
    }
}

http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

// 2. Ciclo di connessione (gestisce anche Restart simulato con riconnessione dopo 3 s).
while (!stop.IsCancellationRequested)
{
    var shouldRestart = false;
    using var runCts = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);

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
        connection.Closed += error =>
        {
            if (!runCts.IsCancellationRequested)
            {
                Console.WriteLine("Connessione chiusa dal server" + (error is null ? "." : $": {error.Message}"));
                runCts.Cancel();
            }

            return Task.CompletedTask;
        };

        await using var station = new SimulatedStation(
            connection,
            http,
            options.MacAddress,
            autoCleanup: options.AutoCleanup);

        try
        {
            await station.StartAsync(runCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            break;
        }

        var heartbeatTask = station.RunHeartbeatLoopAsync(runCts.Token);
        var interactionTask = options.Interactive
            ? ConsoleCommandLoop.RunAsync(station, Console.In, Console.Out, runCts.Token)
            : WaitUntilCancelledAsync(runCts.Token);

        await Task.WhenAny(interactionTask, heartbeatTask, station.ShutdownRequested).ConfigureAwait(false);

        if (station.ShutdownRequested.IsCompletedSuccessfully)
        {
            shouldRestart = await station.ShutdownRequested.ConfigureAwait(false);
        }

        await runCts.CancelAsync().ConfigureAwait(false);

        try
        {
            await heartbeatTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Chiusura normale.
        }

        await connection.StopAsync(CancellationToken.None).ConfigureAwait(false);
    }

    if (shouldRestart && !stop.IsCancellationRequested)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3), stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            break;
        }

        continue;
    }

    break;
}

Console.WriteLine("Agente simulato chiuso.");
return 0;

static async Task WaitUntilCancelledAsync(CancellationToken cancellationToken)
{
    try
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
        // Chiusura normale in modalita' --no-interactive.
    }
}
