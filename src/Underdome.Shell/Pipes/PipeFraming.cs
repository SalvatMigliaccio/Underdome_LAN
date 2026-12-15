using System.IO;
using System.Buffers.Binary;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Underdome.Contracts.Shell;

namespace Underdome.Shell.Pipes;

/// <summary>Violazione del formato della pipe: la connessione si chiude.</summary>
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
/// Formato dei messaggi sulla pipe, uguale a quello dell'agente (piani 041 par. 5.3 e 042 par. 5.4): prefisso di lunghezza
/// di 4 byte little-endian, lunghezza 1..<see cref="ShellProtocol.MaxMessageBytes"/>, poi JSON UTF-8.
/// </summary>
// Req: SC-01, AG-07
internal static class PipeFraming
{
    private const int HeaderBytes = 4;

    /// <summary>Legge un messaggio; <see langword="null"/> se l'agente ha chiuso la pipe tra un messaggio e l'altro.</summary>
    /// <exception cref="PipeProtocolException">Lunghezza fuori intervallo o messaggio troncato.</exception>
    public static async Task<byte[]?> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var header = new byte[HeaderBytes];
        var read = await stream.ReadAtLeastAsync(header, HeaderBytes, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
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
        if (await stream.ReadAtLeastAsync(payload, length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false) < length)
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
}

/// <summary>
/// JSON dei messaggi della pipe e del ponte (piano 034, par. 5.1; fixture d'oro <c>tests/fixtures/shell-protocol/</c>):
/// stesse opzioni dell'agente, discriminatore <c>type</c>, elenco chiuso dei tipi.
/// </summary>
// Req: AG-07, SC-01
internal static class ShellMessageCodec
{
    private static readonly Dictionary<Type, string> TypeNames = typeof(ShellMessage)
        .GetCustomAttributes<JsonDerivedTypeAttribute>()
        .ToDictionary(a => a.DerivedType, a => (string)a.TypeDiscriminator!);

    /// <summary>Tipi che l'agente può mandare alla shell: quelli per il frontend più <see cref="CloseWindows"/>.</summary>
    public static readonly IReadOnlySet<string> FromAgentTypes =
        new HashSet<string>(ShellMessageRouting.AgentToFrontendTypes.Append(ShellMessageTypes.CloseWindows), StringComparer.Ordinal);

    public static JsonSerializerOptions Options { get; } = Create();

    /// <summary>Valore del discriminatore <c>type</c> di un messaggio.</summary>
    public static string TypeName(ShellMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return TypeNames[message.GetType()];
    }

    /// <summary>Interpreta un messaggio; <see langword="null"/> se JSON non valido o tipo sconosciuto.</summary>
    public static ShellMessage? TryDecode(ReadOnlySpan<byte> payload)
    {
        try
        {
            return JsonSerializer.Deserialize<ShellMessage>(payload, Options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Interpreta un messaggio dell'agente: solo i tipi di <see cref="FromAgentTypes"/>.</summary>
    public static ShellMessage? TryDecodeFromAgent(ReadOnlySpan<byte> payload) =>
        TryDecode(payload) is { } message && FromAgentTypes.Contains(TypeName(message)) ? message : null;

    public static byte[] Encode(ShellMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, Options);

    public static string EncodeToString(ShellMessage message) => JsonSerializer.Serialize(message, Options);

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
