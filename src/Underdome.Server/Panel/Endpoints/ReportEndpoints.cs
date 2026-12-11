using System.Globalization;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Sessions;
using Underdome.Server.Time;

namespace Underdome.Server.Panel.Endpoints;

/// <summary>Endpoint REST per i resoconti di cassa (<c>/api/reports/*</c>; piano 018, par. 5.3; PN-07).</summary>
// Req: PN-07, TR-02
public static class ReportEndpoints
{
    public static RouteGroupBuilder MapReportEndpoints(this RouteGroupBuilder apiGroup)
    {
        ArgumentNullException.ThrowIfNull(apiGroup);

        var reports = apiGroup.MapGroup("/reports")
            .RequireAuthorization(PanelAuthentication.OperatorPolicy);

        reports.MapGet("/daily", GetDailyReportAsync);

        return reports;
    }

    private static async Task<IResult> GetDailyReportAsync(
        string? date,
        ISessionReportsService reports,
        ServerTimeZone timeZone,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        DateOnly targetDate;
        if (string.IsNullOrWhiteSpace(date))
        {
            targetDate = DateOnly.FromDateTime(timeZone.ToLocal(time.GetUtcNow()).Date);
        }
        else if (!DateOnly.TryParseExact(
            date.Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out targetDate))
        {
            return Results.Json(
                new { error = "Parametro 'date' non valido. Formato atteso: YYYY-MM-DD." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        var report = await reports.GetDailyReportAsync(targetDate, cancellationToken).ConfigureAwait(false);
        return Results.Ok(report);
    }
}
