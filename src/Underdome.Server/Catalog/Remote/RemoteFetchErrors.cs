using System.Globalization;

namespace Underdome.Server.Catalog.Remote;

/// <summary>Codici di esito dell'importazione da indirizzo (piano 048, par. 5.8).</summary>
// Req: D-35, NF-10
public enum RemoteFetchError
{
    InvalidUrl,
    HttpsRequired,
    CredentialsInUrl,
    PortNotAllowed,
    HostNotAllowed,
    AddressNotAllowed,
    RemoteFetchDisabled,
    TooLarge,
    NotAnImage,
    UnsupportedFormat,
    RateLimited,
    Busy,
    HttpError,
    TooManyRedirects,
    DnsFailed,
    TlsFailed,
    ConnectionFailed,
    NoInternet,
    Timeout,
}

/// <summary>Unica tabella di codici, stati HTTP e messaggi in italiano (piano 048, par. 5.8). I messaggi non riportano mai
/// l'IP risolto ne' dettagli interni; <c>address-not-allowed</c> non distingue un IP diretto da uno dopo un redirect.</summary>
// Req: D-35, NF-10, SC-13
public static class RemoteFetchErrors
{
    public static string Code(RemoteFetchError error) => error switch
    {
        RemoteFetchError.InvalidUrl => "invalid-url",
        RemoteFetchError.HttpsRequired => "https-required",
        RemoteFetchError.CredentialsInUrl => "credentials-in-url",
        RemoteFetchError.PortNotAllowed => "port-not-allowed",
        RemoteFetchError.HostNotAllowed => "host-not-allowed",
        RemoteFetchError.AddressNotAllowed => "address-not-allowed",
        RemoteFetchError.RemoteFetchDisabled => "remote-fetch-disabled",
        RemoteFetchError.TooLarge => "too-large",
        RemoteFetchError.NotAnImage => "not-an-image",
        RemoteFetchError.UnsupportedFormat => "unsupported-format",
        RemoteFetchError.RateLimited => "rate-limited",
        RemoteFetchError.Busy => "busy",
        RemoteFetchError.HttpError => "http-error",
        RemoteFetchError.TooManyRedirects => "too-many-redirects",
        RemoteFetchError.DnsFailed => "dns-failed",
        RemoteFetchError.TlsFailed => "tls-failed",
        RemoteFetchError.ConnectionFailed => "connection-failed",
        RemoteFetchError.NoInternet => "no-internet",
        RemoteFetchError.Timeout => "timeout",
        _ => throw new ArgumentOutOfRangeException(nameof(error)),
    };

    public static int HttpStatus(RemoteFetchError error) => error switch
    {
        RemoteFetchError.InvalidUrl
            or RemoteFetchError.HttpsRequired
            or RemoteFetchError.CredentialsInUrl
            or RemoteFetchError.PortNotAllowed
            or RemoteFetchError.HostNotAllowed
            or RemoteFetchError.AddressNotAllowed => StatusCodes.Status400BadRequest,
        RemoteFetchError.RemoteFetchDisabled => StatusCodes.Status403Forbidden,
        RemoteFetchError.TooLarge => StatusCodes.Status413PayloadTooLarge,
        RemoteFetchError.NotAnImage or RemoteFetchError.UnsupportedFormat => StatusCodes.Status422UnprocessableEntity,
        RemoteFetchError.RateLimited or RemoteFetchError.Busy => StatusCodes.Status429TooManyRequests,
        RemoteFetchError.HttpError
            or RemoteFetchError.TooManyRedirects
            or RemoteFetchError.DnsFailed
            or RemoteFetchError.TlsFailed
            or RemoteFetchError.ConnectionFailed => StatusCodes.Status502BadGateway,
        RemoteFetchError.NoInternet => StatusCodes.Status503ServiceUnavailable,
        RemoteFetchError.Timeout => StatusCodes.Status504GatewayTimeout,
        _ => throw new ArgumentOutOfRangeException(nameof(error)),
    };

    /// <param name="maxMediaBytes">Per <c>too-large</c>: <c>Catalog:MaxMediaBytes</c>, mostrato in MB.</param>
    /// <param name="upstreamStatus">Per <c>http-error</c>: lo stato HTTP del sito remoto.</param>
    public static string Message(RemoteFetchError error, long maxMediaBytes = 0, int? upstreamStatus = null) => error switch
    {
        RemoteFetchError.InvalidUrl => "L'indirizzo non è valido. Incolla l'indirizzo completo dell'immagine, che inizia con https://.",
        RemoteFetchError.HttpsRequired => "Sono ammessi solo indirizzi sicuri (https://), anche dopo un reindirizzamento.",
        RemoteFetchError.CredentialsInUrl => "L'indirizzo non può contenere nome utente o password.",
        RemoteFetchError.PortNotAllowed => "L'indirizzo usa una porta non ammessa.",
        RemoteFetchError.HostNotAllowed => "Questo sito non è ammesso per scaricare immagini.",
        RemoteFetchError.AddressNotAllowed => "L'indirizzo porta a un computer della rete locale o a un indirizzo riservato: non è ammesso.",
        RemoteFetchError.RemoteFetchDisabled => "Lo scaricamento di immagini da internet è disattivato nella configurazione del server. Carica l'immagine da file.",
        RemoteFetchError.TooLarge => string.Create(
            CultureInfo.GetCultureInfo("it-IT"),
            $"L'immagine supera la dimensione massima consentita di {FormatMegabytes(maxMediaBytes)} MB."),
        RemoteFetchError.NotAnImage => "L'indirizzo porta a una pagina web, non a un'immagine. Apri l'immagine, tieni premuto (o tasto destro) e scegli \"Copia indirizzo immagine\".",
        RemoteFetchError.UnsupportedFormat => "Il file scaricato non è un'immagine PNG, JPEG o WebP valida. Scegli un'altra immagine o salvala e convertila.",
        RemoteFetchError.RateLimited => "Troppi scaricamenti in poco tempo. Riprova tra qualche secondo.",
        RemoteFetchError.Busy => "È già in corso un altro scaricamento. Riprova tra qualche secondo.",
        RemoteFetchError.HttpError => string.Create(
            CultureInfo.InvariantCulture,
            $"Il sito ha risposto con un errore ({upstreamStatus?.ToString(CultureInfo.InvariantCulture) ?? "?"}). Controlla l'indirizzo o scegli un'altra immagine."),
        RemoteFetchError.TooManyRedirects => "Il sito ha fatto troppi reindirizzamenti. Prova con l'indirizzo diretto dell'immagine.",
        RemoteFetchError.DnsFailed => "Il nome del sito non è stato trovato. Controlla l'indirizzo; se è corretto, il tablet potrebbe non essere collegato a internet.",
        RemoteFetchError.TlsFailed => "La connessione sicura con il sito non è riuscita (certificato non valido).",
        RemoteFetchError.ConnectionFailed => "Non è stato possibile collegarsi al sito. Riprova più tardi.",
        RemoteFetchError.NoInternet => "Il tablet non riesce a collegarsi a internet. Controlla la connessione oppure carica l'immagine da file.",
        RemoteFetchError.Timeout => "Il sito non ha risposto in tempo. Riprova o carica l'immagine da file.",
        _ => throw new ArgumentOutOfRangeException(nameof(error)),
    };

    private static string FormatMegabytes(long bytes)
    {
        var mb = bytes / (1024m * 1024m);
        return mb == decimal.Truncate(mb)
            ? decimal.Truncate(mb).ToString(CultureInfo.InvariantCulture)
            : mb.ToString("0.#", CultureInfo.GetCultureInfo("it-IT"));
    }
}
