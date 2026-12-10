using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Server.Persistence;

namespace Underdome.Server.Agents;

/// <summary>Nomi dello schema, del criterio e dei claim delle postazioni (piano 010, par. 5.4).</summary>
// Req: SC-13
public static class AgentAuthentication
{
    public const string Scheme = "AgentToken";
    public const string PolicyName = "AgentPolicy";
    public const string StationIdClaim = "station_id";
    public const string StationNumberClaim = "station_number";

    /// <summary>Id della postazione autenticata: viene solo dal token, mai da un parametro.</summary>
    public static Guid StationId(ClaimsPrincipal? user)
        => Guid.Parse(user?.FindFirst(StationIdClaim)?.Value ?? throw new InvalidOperationException("SC-13: postazione non autenticata."),
            System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Numero della postazione autenticata.</summary>
    public static int StationNumber(ClaimsPrincipal? user)
        => int.Parse(user?.FindFirst(StationNumberClaim)?.Value ?? throw new InvalidOperationException("SC-13: postazione non autenticata."),
            System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Opzioni dello schema <c>AgentToken</c> (nessuna oltre a quelle di base).</summary>
public sealed class AgentTokenAuthenticationOptions : AuthenticationSchemeOptions;

/// <summary>Hash del token con cui la richiesta si e' autenticata: serve alla rivalidazione delle connessioni
/// (par. 5.6). E' una feature della richiesta, non un claim: non finisce nel principal.</summary>
public sealed record AgentTokenFeature(string TokenHash);

/// <summary>
/// Autenticazione delle postazioni (piano 010, par. 5.4): legge solo <c>Authorization: Bearer &lt;token&gt;</c>
/// (il token in query string non si considera: finirebbe nei log di accesso) e cerca lo SHA-256 nel database.
/// Token assente: nessun risultato. Token sconosciuto o postazione disabilitata: fallimento (401).
/// </summary>
// Req: SC-13
public sealed class AgentTokenAuthenticationHandler : AuthenticationHandler<AgentTokenAuthenticationOptions>
{
    private const string BearerPrefix = "Bearer ";
    private readonly UnderdomeDbContext _db;

    public AgentTokenAuthenticationHandler(
        IOptionsMonitor<AgentTokenAuthenticationOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        UnderdomeDbContext db)
        : base(options, logger, encoder)
    {
        _db = db;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? header = Request.Headers.Authorization;
        if (string.IsNullOrEmpty(header) || !header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        var token = header[BearerPrefix.Length..].Trim();
        if (token.Length == 0 || token.Length > AgentCredentials.MaxTokenLength)
        {
            return AuthenticateResult.Fail("SC-13: token non valido.");
        }

        var hash = AgentCredentials.HashToken(token);
        var station = await _db.Stations.AsNoTracking()
            .Where(s => s.AgentTokenHash == hash)
            .Select(s => new { s.Id, s.Number, s.IsEnabled })
            .FirstOrDefaultAsync(Context.RequestAborted)
            .ConfigureAwait(false);
        if (station is null || !station.IsEnabled)
        {
            return AuthenticateResult.Fail("SC-13: token sconosciuto, revocato o postazione disabilitata.");
        }

        Context.Features.Set(new AgentTokenFeature(hash));
        var identity = new ClaimsIdentity(
            [
                new Claim(AgentAuthentication.StationIdClaim, station.Id.ToString()),
                new Claim(AgentAuthentication.StationNumberClaim, station.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ],
            Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }
}
