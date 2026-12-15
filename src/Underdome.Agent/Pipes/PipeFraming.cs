using System.Buffers.Binary;
using System.Text.Json;
using Underdome.Contracts.Shell;

namespace Underdome.Agent.Pipes;

/// <summary>Violazione del formato della pipe: la connessione si chiude (piano 041, par. 5.3).</summary>
internal sealed class PipeProtocolException : Exception
{
    public PipeProtocolException()
    {
    }

    public PipeProtocolException(string message)
        : base(message)
    {
    }

    public PipeProtocolException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Formato dei messaggi sulla pipe (piano 041, par. 5.3): prefisso di lunghezza di 4 byte little-endian, lunghezza
/// 1..<see cref="ShellProtocol.MaxMessageBytes"/>, poi JSON UTF-8.
/// </summary>
// Req: SC-01, AG-07
internal static class PipeFraming
{
    private const int HeaderBytes = 4;

    /// <summary>Legge un messaggio; <see langword="null"/> se la shell ha chiuso la pipe tra un messaggio e l'altro.</summary>
    /// <exception cref="PipeProtocolException">Lunghezza fuori intervallo o messaggio troncato.</exception>
    public static async Task<byte[]?> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var header = new byte[HeaderBytes];
        var read = await ReadAtLeastAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (read == 0)
        {
            return null;
        }

        if (read < HeaderBytes)
        {
            throw new PipeProtocolException("Truncated length prefix.");
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 1 || length > ShellProtocol.MaxMessageBytes)
        {
            throw new PipeProtocolException("Message length out of range.");
        }

        var payload = new byte[length];
        if (await ReadAtLeastAsync(stream, payload, cancellationToken).ConfigureAwait(false) < length)
        {
            throw new PipeProtocolException("Truncated message.");
        }

        return payload;
    }

    /// <summary>Scrive un messaggio con il suo prefisso di lunghezza.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Messaggio vuoto o più grande del massimo.</exception>
    public static async Task WriteFrameAsync(Stream stream, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (payload.Length < 1 || payload.Length > ShellProtocol.MaxMessageBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(payload), "Message length out of range.");
        }

        var frame = new byte[HeaderBytes + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, payload.Length);
        payload.CopyTo(frame.AsMemory(HeaderBytes));
        await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> ReadAtLeastAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken) =>
        await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
}

/// <summary>
/// JSON dei messaggi della pipe (piano 034, par. 5.1; fixture d'oro <c>tests/fixtures/shell-protocol/</c>): opzioni web,
/// discriminatore <c>type</c>, campi obbligatori e non nulli rispettati. In ingresso sono ammessi solo i tipi shell → agente.
/// </summary>
// Req: AG-07, SC-01
internal static class ShellMessageCodec
{
    /// <summary>Tipi che la shell può mandare all'agente: elenco chiuso.</summary>
    public static readonly IReadOnlySet<Type> InboundTypes = new HashSet<Type>
    {
        typeof(ShellHello),
        typeof(GetSnapshot),
        typeof(RequestAccess),
        typeof(CancelAccessRequest),
        typeof(LaunchItem),
        typeof(CloseItem),
        typeof(EndSession),
        typeof(CallStaff),
        typeof(ForegroundReport),
        typeof(CloseWindowsDone),
    };

    public static JsonSerializerOptions Options { get; } = Create();

    /// <summary>Interpreta un messaggio in ingresso. Falso, con il motivo (per il log, mai il contenuto), se non ammesso.</summary>
    public static bool TryDecodeInbound(byte[] payload, out ShellMessage? message, out string reason)
    {
        message = null;
        try
        {
            message = JsonSerializer.Deserialize<ShellMessage>(payload, Options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
        {
            reason = "invalid-json-or-unknown-type";
            return false;
        }

        if (message is null)
        {
            reason = "null-message";
            return false;
        }

        if (!InboundTypes.Contains(message.GetType()))
        {
            reason = "wrong-direction";
            message = null;
            return false;
        }

        reason = string.Empty;
        return true;
    }

    public static byte[] Encode(ShellMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, Options);

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            AllowOutOfOrderMetadataProperties = true,
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
