using System.Net;
using System.Net.Http.Json;
using System.Security.Authentication;
using Underdome.Contracts.Agents;

namespace Underdome.Tools.FakeAgent;

/// <summary>Esito della registrazione del FakeAgent: riuscita (<see cref="Response"/>), rifiutata dal server
/// (<see cref="RejectedStatus"/>) o server non raggiungibile (<see cref="NetworkError"/>, mai con il codice).</summary>
internal sealed record EnrollmentOutcome(EnrollResponse? Response, HttpStatusCode? RejectedStatus, string? NetworkError)
{
    public bool Succeeded => Response is not null;

    public static EnrollmentOutcome Success(EnrollResponse response) => new(response, null, null);

    public static EnrollmentOutcome Rejected(HttpStatusCode status) => new(null, status, null);

    public static EnrollmentOutcome Unreachable(string message) => new(null, null, message);
}

/// <summary>Chiamata <c>POST /agent/enroll</c> del FakeAgent (piano 030, par. 5.3): gli errori di rete e di
/// certificato diventano un esito di errore senza stack trace; il codice di registrazione non compare mai nei
/// messaggi (SC-13).</summary>
// Req: SC-13
internal static class EnrollmentClient
{
    public static async Task<EnrollmentOutcome> EnrollAsync(HttpClient http, string code, string mac, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);

        try
        {
            using var response = await http.PostAsJsonAsync(
                new Uri(AgentProtocol.EnrollPath, UriKind.Relative),
                new EnrollRequest(code, mac, FakeAgentOptions.AgentVersion),
                ct).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return EnrollmentOutcome.Rejected(response.StatusCode);
            }

            var enrollment = await response.Content.ReadFromJsonAsync<EnrollResponse>(ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Risposta di registrazione vuota.");
            return EnrollmentOutcome.Success(enrollment);
        }
        catch (HttpRequestException ex)
        {
            return EnrollmentOutcome.Unreachable(Scrub(ex.Message, code));
        }
        catch (AuthenticationException ex)
        {
            return EnrollmentOutcome.Unreachable(Scrub(ex.Message, code));
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            // Timeout di HttpClient, non Ctrl+C.
            return EnrollmentOutcome.Unreachable(Scrub(ex.Message, code));
        }
    }

    /// <summary>Messaggio su stderr per il server non raggiungibile.</summary>
    public static string FormatUnreachable(Uri server, string message)
        => $"Server non raggiungibile su {server}: {message}. Controlla che il server sia avviato e che il certificato sia attendibile.";

    private static string Scrub(string message, string code)
        => message.Contains(code, StringComparison.Ordinal) ? message.Replace(code, "***", StringComparison.Ordinal) : message;
}
