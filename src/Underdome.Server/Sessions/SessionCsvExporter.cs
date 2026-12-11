using System.Globalization;
using System.Text;
using Underdome.Server.Time;

namespace Underdome.Server.Sessions;

/// <summary>
/// Esportatore CSV delle sessioni per Excel su Windows italiano (piano 018, par. 5.2 e Q48; PN-08).
/// Codifica UTF-8 con BOM, separatore <c>;</c>, fine riga <c>\r\n</c>, orari in <see cref="ServerTimeZone"/>,
/// importi in euro con virgola (<c>3,60</c>) piu' colonna intera <c>ImportoCentesimi</c> (solo <c>long</c>/<c>decimal</c>),
/// e protezione contro CSV formula injection.
/// </summary>
// Req: PN-08, TR-02
public static class SessionCsvExporter
{
    public const string HeaderLine =
        "SessioneId;Postazione;NomePostazione;ApertaIl;InizioTempo;ChiusaIl;DurataEffettivaMin;DurataFatturataMin;MinimoApplicato;PauseMin;TariffaEuroOra;ImportoEuro;ImportoCentesimi;StatoPagamento;PagataIl;Rettificata;NoteRettifica";

    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);
    private static readonly CultureInfo ItalianCulture = CultureInfo.GetCultureInfo("it-IT");

    public static byte[] ExportToUtf8BomBytes(
        IReadOnlyList<SessionCsvRow> rows,
        ServerTimeZone timeZone)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(timeZone);

        var content = ExportToString(rows, timeZone);
        var preamble = Utf8WithBom.GetPreamble();
        var body = Utf8WithBom.GetBytes(content);
        var result = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, result, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, result, preamble.Length, body.Length);
        return result;
    }

    public static string ExportToString(
        IReadOnlyList<SessionCsvRow> rows,
        ServerTimeZone timeZone)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(timeZone);

        var sb = new StringBuilder(HeaderLine.Length + (rows.Count * 160));
        sb.Append(HeaderLine).Append("\r\n");

        foreach (var row in rows)
        {
            sb.Append(row.SessionId.ToString("D")).Append(';');
            sb.Append(row.StationNumber.ToString(CultureInfo.InvariantCulture)).Append(';');
            sb.Append(EscapeText(row.StationDisplayName)).Append(';');
            sb.Append(FormatLocal(row.OpenedAt, timeZone)).Append(';');
            sb.Append(FormatLocal(row.TimeStartedAt, timeZone)).Append(';');
            sb.Append(FormatLocal(row.ClosedAt, timeZone)).Append(';');
            sb.Append(FormatMinutes(row.EffectiveSeconds)).Append(';');
            sb.Append(FormatMinutes(row.BilledSeconds)).Append(';');
            sb.Append(row.MinimumApplied ? "Si" : "No").Append(';');
            sb.Append(FormatMinutes(row.PausedSeconds)).Append(';');
            sb.Append(FormatCentsAsItalianEuro(row.RateCentsPerHour)).Append(';');
            sb.Append(FormatCentsAsItalianEuro(row.AmountCents)).Append(';');
            sb.Append(row.AmountCents.ToString(CultureInfo.InvariantCulture)).Append(';');
            sb.Append(row.PaymentStatus.ToString()).Append(';');
            sb.Append(FormatLocal(row.PaidAt, timeZone)).Append(';');
            sb.Append(row.HasAdjustments ? "Si" : "No").Append(';');
            sb.Append(EscapeText(row.AdjustmentNotes)).Append("\r\n");
        }

        return sb.ToString();
    }

    /// <summary>Formatta centesimi interi in euro con separatore virgola (es. <c>360</c> -> <c>3,60</c>). Mai <c>double</c>.</summary>
    internal static string FormatCentsAsItalianEuro(long cents)
    {
        var negative = cents < 0;
        var abs = negative ? checked(-cents) : cents;
        var euros = abs / 100;
        var rem = abs % 100;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{(negative ? "-" : string.Empty)}{euros},{rem:D2}");
    }

    /// <summary>Formatta secondi interi in minuti (intero esatto se multiplo di 60, altrimenti <c>decimal</c> a 2 cifre).</summary>
    internal static string FormatMinutes(long seconds)
    {
        if (seconds % 60 == 0)
        {
            return (seconds / 60).ToString(CultureInfo.InvariantCulture);
        }

        var minutes = Math.Round(seconds / 60m, 2, MidpointRounding.AwayFromZero);
        return minutes.ToString("0.##", ItalianCulture);
    }

    /// <summary>
    /// Neutralizza CSV formula injection (<c>=</c>, <c>+</c>, <c>-</c>, <c>@</c>, <c>\t</c>, <c>\r</c> anche dopo spazi iniziali)
    /// e applica escaping RFC 4180 per <c>;</c>, <c>"</c> e newline.
    /// </summary>
    public static string EscapeText(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var text = value;
        var firstNonSpaceIndex = 0;
        while (firstNonSpaceIndex < text.Length && text[firstNonSpaceIndex] == ' ')
        {
            firstNonSpaceIndex++;
        }

        if ((firstNonSpaceIndex < text.Length && IsFormulaTrigger(text[firstNonSpaceIndex]))
            || IsFormulaTrigger(text[0]))
        {
            text = "'" + text;
        }

        if (text.Contains(';', StringComparison.Ordinal)
            || text.Contains('"', StringComparison.Ordinal)
            || text.Contains('\r', StringComparison.Ordinal)
            || text.Contains('\n', StringComparison.Ordinal))
        {
            return "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        }

        return text;
    }

    private static bool IsFormulaTrigger(char c) =>
        c is '=' or '+' or '-' or '@' or '\t' or '\r';

    private static string FormatLocal(DateTimeOffset? utc, ServerTimeZone timeZone) =>
        utc is { } value
            ? timeZone.ToLocal(value).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            : string.Empty;
}
