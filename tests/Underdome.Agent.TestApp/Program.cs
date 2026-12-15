using System.Buffers.Binary;
using System.Globalization;
using System.IO.Pipes;
using System.Text;

namespace Underdome.Agent.TestApp;

/// <summary>
/// Eseguibile di prova (piani 040, par. 5.6, e 041, par. 5.9):
/// <list type="bullet">
/// <item>senza argomenti: resta in attesa (al massimo 10 minuti, per non lasciare processi orfani) finche' non viene terminato;</item>
/// <item><c>--exit-code N</c>: esce subito con il codice N;</item>
/// <item><c>--signal-file percorso</c>: esce con 0 quando il file esiste;</item>
/// <item><c>pipe-client nome richieste risposte</c>: si collega alla pipe <c>nome</c>, manda ogni riga del file <c>richieste</c>
///   come messaggio (prefisso di 4 byte little-endian + JSON), scrive ogni messaggio ricevuto come una riga del file
///   <c>risposte</c> e chiude con <c>#EOF</c> (pipe chiusa dall'agente), <c>#IDLE</c> (10 s senza messaggi) o <c>#ERROR:tipo</c>.</item>
/// </list>
/// </summary>
internal static class Program
{
    private static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(10);

    public static async Task<int> Main(string[] args)
    {
        if (args is ["--exit-code", var code])
        {
            return int.Parse(code, CultureInfo.InvariantCulture);
        }

        if (args is ["pipe-client", var pipeName, var requests, var responses])
        {
            return await PipeClientAsync(pipeName, requests, responses).ConfigureAwait(false);
        }

        var deadline = DateTime.UtcNow + MaxLifetime;
        var signalFile = args is ["--signal-file", var path] ? path : null;
        while (DateTime.UtcNow < deadline)
        {
            if (signalFile is not null && File.Exists(signalFile))
            {
                return 0;
            }

            await Task.Delay(50).ConfigureAwait(false);
        }

        return 2;
    }

    private static async Task<int> PipeClientAsync(string pipeName, string requestsFile, string responsesFile)
    {
        var output = new StreamWriter(responsesFile, append: false, new UTF8Encoding(false)) { AutoFlush = true };
        await using (output.ConfigureAwait(false))
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(5000).ConfigureAwait(false);
                foreach (var line in await File.ReadAllLinesAsync(requestsFile).ConfigureAwait(false))
                {
                    if (line.Length > 0)
                    {
                        var payload = Encoding.UTF8.GetBytes(line);
                        var frame = new byte[4 + payload.Length];
                        BinaryPrimitives.WriteInt32LittleEndian(frame, payload.Length);
                        payload.CopyTo(frame, 4);
                        await pipe.WriteAsync(frame).ConfigureAwait(false);
                    }
                }

                await pipe.FlushAsync().ConfigureAwait(false);
                while (true)
                {
                    using var idle = new CancellationTokenSource(IdleTimeout);
                    var header = new byte[4];
                    int read;
                    try
                    {
                        read = await pipe.ReadAtLeastAsync(header, 4, throwOnEndOfStream: false, idle.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        await output.WriteLineAsync("#IDLE").ConfigureAwait(false);
                        return 0;
                    }

                    if (read < 4)
                    {
                        await output.WriteLineAsync("#EOF").ConfigureAwait(false);
                        return 0;
                    }

                    var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(header)];
                    await pipe.ReadExactlyAsync(body).ConfigureAwait(false);
                    await output.WriteLineAsync(Encoding.UTF8.GetString(body)).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
            {
                await output.WriteLineAsync("#ERROR:" + ex.GetType().Name).ConfigureAwait(false);
                return 3;
            }
        }
    }
}
