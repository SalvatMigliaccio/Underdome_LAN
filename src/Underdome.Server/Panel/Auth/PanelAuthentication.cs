using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Underdome.Domain.Stations;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Panel.Auth;

/// <summary>Costanti, helper e validazione sessione cookie per gli operatori del pannello
/// (piano 016, par. 5.3; PN-14, SC-14, Q39).</summary>
// Req: PN-14, SC-14, SC-13
public static class PanelAuthentication
{
    public const string Scheme = "PanelCookie";
    public const string OperatorPolicy = "PanelOperatorPolicy";
    public const string AdminPolicy = "PanelAdminPolicy";

    public const string OperatorIdClaim = "operator_id";
    public const string OperatorNameClaim = "operator_name";
    public const string OperatorRoleClaim = "operator_role";
    public const string SecurityStampClaim = "security_stamp";

    /// <summary>Claim con l'id della riga <c>PanelSessions</c> (piano 029, par. 5.2): non e' una credenziale.</summary>
    public const string SessionIdClaim = "panel_session_id";

    public const string ProductionCookieName = "__Host-underdome.panel";
    public const string DevelopmentCookieName = "underdome.panel";

    public const string ProductionCsrfCookieName = "__Host-underdome.csrf";
    public const string DevelopmentCsrfCookieName = "underdome.csrf";
    public const string CsrfHeaderName = "X-CSRF-TOKEN";

    /// <summary>Header inviato da polling/heartbeat di background per non estendere la scadenza per inattivita'.</summary>
    public const string BackgroundHeaderName = "X-Underdome-Background";

    /// <summary>Chiave in <see cref="AuthenticationProperties.Items"/> con i tick UTC dell'ultima attivita' interattiva.</summary>
    public const string LastActivityUtcItem = "last_activity_utc";

    /// <summary>Costruisce il <see cref="ClaimsPrincipal"/> per l'operatore autenticato (mai PIN o hash).</summary>
    public static ClaimsPrincipal CreatePrincipal(Operator op, Guid sessionId)
    {
        ArgumentNullException.ThrowIfNull(op);
        if (sessionId == Guid.Empty)
        {
            throw new ArgumentException("SC-14: id di sessione del pannello mancante.", nameof(sessionId));
        }

        var idString = op.Id.ToString("D", CultureInfo.InvariantCulture);
        Claim[] claims =
        [
            new(ClaimTypes.NameIdentifier, idString),
            new(OperatorIdClaim, idString),
            new(OperatorNameClaim, op.Name),
            new(OperatorRoleClaim, op.Role.ToString()),
            new(SecurityStampClaim, op.SecurityStamp),
            new(SessionIdClaim, sessionId.ToString("D", CultureInfo.InvariantCulture)),
        ];

        var identity = new ClaimsIdentity(claims, Scheme, OperatorNameClaim, OperatorRoleClaim);
        return new ClaimsPrincipal(identity);
    }

    /// <summary>Crea le proprieta' del ticket di sessione con scadenza per inattivita'.</summary>
    public static AuthenticationProperties CreateProperties(DateTimeOffset now, int inactivityMinutes)
    {
        var minutes = Math.Max(1, inactivityMinutes);
        var properties = new AuthenticationProperties
        {
            IsPersistent = false,
            IssuedUtc = now,
            ExpiresUtc = now.AddMinutes(minutes),
            AllowRefresh = true,
        };
        properties.Items[LastActivityUtcItem] = now.UtcTicks.ToString(CultureInfo.InvariantCulture);
        return properties;
    }

    /// <summary>Prova a leggere l'id dell'operatore autenticato dai claim.</summary>
    public static bool TryGetOperatorId(ClaimsPrincipal? user, out Guid operatorId)
    {
        var raw = user?.FindFirst(OperatorIdClaim)?.Value;
        return Guid.TryParse(raw, CultureInfo.InvariantCulture, out operatorId) && operatorId != Guid.Empty;
    }

    /// <summary>Prova a leggere l'id della sessione del pannello dai claim (piano 029).</summary>
    public static bool TryGetSessionId(ClaimsPrincipal? user, out Guid sessionId)
    {
        var raw = user?.FindFirst(SessionIdClaim)?.Value;
        return Guid.TryParse(raw, CultureInfo.InvariantCulture, out sessionId) && sessionId != Guid.Empty;
    }

    /// <summary>Vero se la richiesta non e' interattiva e quindi non deve rinnovare la sessione (piano 016 par. 5.3,
    /// piano 029 par. 5.3): header <c>X-Underdome-Background: 1</c>, <c>GET /api/media/*</c> o qualunque richiesta
    /// verso <c>/hubs/panel</c> (negoziazione, upgrade WebSocket, SSE, long polling: i browser non possono
    /// aggiungere header personalizzati all'upgrade WebSocket, quindi la regola e' sul percorso).</summary>
    public static bool IsNonInteractiveRequest(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var isBackground = string.Equals(
            request.Headers[BackgroundHeaderName].ToString().Trim(),
            "1",
            StringComparison.Ordinal);
        if (isBackground)
        {
            return true;
        }

        if (HttpMethods.IsGet(request.Method)
            && request.Path.StartsWithSegments("/api/media", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return request.Path.StartsWithSegments(PanelHub.HubPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Id dell'operatore autenticato: viene solo dal cookie validato, mai dal corpo della richiesta.</summary>
    public static Guid GetOperatorId(ClaimsPrincipal? user)
        => TryGetOperatorId(user, out var id)
            ? id
            : throw new InvalidOperationException("SC-14: operatore non autenticato.");

    /// <summary>Autore <see cref="Actor"/> dell'operatore autenticato per il registro audit.</summary>
    public static Actor GetOperatorActor(ClaimsPrincipal? user)
        => Actor.Operator(GetOperatorId(user));

    /// <summary>Valida sessione registrata, inattivita', stato abilitato e <c>SecurityStamp</c> dell'operatore a ogni
    /// richiesta; rinnova la scadenza scorrevole e <c>LastSeenAt</c> solo per le richieste interattive (piano 029).</summary>
    internal static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        var services = context.HttpContext.RequestServices;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PanelAuthentication).FullName!);
        var time = services.GetRequiredService<TimeProvider>();
        var ct = context.HttpContext.RequestAborted;

        if (!TryGetOperatorId(context.Principal, out var operatorId))
        {
            await RejectAsync(context, logger, Guid.Empty, "claim-missing").ConfigureAwait(false);
            return;
        }

        var stamp = context.Principal?.FindFirst(SecurityStampClaim)?.Value;
        if (string.IsNullOrEmpty(stamp))
        {
            await RejectAsync(context, logger, operatorId, "stamp-missing").ConfigureAwait(false);
            return;
        }

        if (!TryGetSessionId(context.Principal, out var sessionId))
        {
            await RejectAsync(context, logger, operatorId, "session-missing").ConfigureAwait(false);
            return;
        }

        var now = time.GetUtcNow();
        var settings = services.GetRequiredService<ISettingsStore>();
        var inactivityMinutes = Math.Max(1, await settings.GetIntAsync(SettingKeys.PanelInactivityMinutes, ct).ConfigureAwait(false));
        var inactivityWindow = TimeSpan.FromMinutes(inactivityMinutes);

        var lastActivity = ReadLastActivity(context.Properties);
        if (lastActivity is null || (now - lastActivity.Value) >= inactivityWindow)
        {
            await RejectAsync(context, logger, operatorId, "inactivity-expired").ConfigureAwait(false);
            return;
        }

        // Una sola query: sessione registrata + stato dell'operatore (piano 029, par. 5.3).
        var db = services.GetRequiredService<UnderdomeDbContext>();
        var current = await db.PanelSessions.AsNoTracking()
            .Where(s => s.Id == sessionId && s.OperatorId == operatorId)
            .Join(
                db.Operators.AsNoTracking(),
                s => s.OperatorId,
                o => o.Id,
                (s, o) => new { s.LastSeenAt, o.IsEnabled, o.SecurityStamp })
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        if (current is null)
        {
            await RejectAsync(context, logger, operatorId, "session-revoked").ConfigureAwait(false);
            return;
        }

        if (!current.IsEnabled)
        {
            await RejectAsync(context, logger, operatorId, "operator-disabled").ConfigureAwait(false);
            return;
        }

        if (!ConstantTimeEqualsUtf8(current.SecurityStamp, stamp))
        {
            await RejectAsync(context, logger, operatorId, "security-stamp-changed").ConfigureAwait(false);
            return;
        }

        // Il server non si fida solo del cookie: scadenza autoritativa da LastSeenAt.
        if ((now - current.LastSeenAt) >= inactivityWindow)
        {
            await RejectAsync(context, logger, operatorId, "inactivity-expired").ConfigureAwait(false);
            return;
        }

        if (!IsNonInteractiveRequest(context.HttpContext.Request))
        {
            context.Properties.IssuedUtc = now;
            context.Properties.ExpiresUtc = now.Add(inactivityWindow);
            context.Properties.Items[LastActivityUtcItem] = now.UtcTicks.ToString(CultureInfo.InvariantCulture);
            context.ShouldRenew = true;
            await db.PanelSessions
                .Where(s => s.Id == sessionId && s.LastSeenAt < now)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.LastSeenAt, now), ct)
                .ConfigureAwait(false);
        }
    }

    private static DateTimeOffset? ReadLastActivity(AuthenticationProperties properties)
    {
        if (properties.Items.TryGetValue(LastActivityUtcItem, out var raw)
            && long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks)
            && ticks > 0)
        {
            return new DateTimeOffset(ticks, TimeSpan.Zero);
        }

        return properties.IssuedUtc;
    }

    private static bool ConstantTimeEqualsUtf8(string a, string b)
    {
        var bytesA = Encoding.UTF8.GetBytes(a);
        var bytesB = Encoding.UTF8.GetBytes(b);
        return CryptographicOperations.FixedTimeEquals(bytesA, bytesB);
    }

    private static async Task RejectAsync(CookieValidatePrincipalContext context, ILogger logger, Guid operatorId, string reason)
    {
        PanelAuthLog.SessionInvalidated(logger, operatorId, reason);
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(Scheme).ConfigureAwait(false);
    }
}
