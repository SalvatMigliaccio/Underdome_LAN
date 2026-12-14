using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Panel.Auth;

/// <summary>Servizio di autenticazione e gestione degli operatori del pannello (piano 016, par. 5.5–5.7).</summary>
// Req: PN-14, SC-14, SC-13, NF-06
public sealed class OperatorService
{
    public const int MaxNameLength = 64;
    private const int SecurityStampBytes = 16;

    private readonly UnderdomeDbContext _db;
    private readonly IPinHasher _pinHasher;
    private readonly ISettingsStore _settings;
    private readonly IAuditWriter _audit;
    private readonly IOptions<PanelAuthOptions> _options;
    private readonly OperatorAuthLock _authLock;
    private readonly LoginSourceTracker _sources;
    private readonly TimeProvider _time;
    private readonly ILogger<OperatorService> _logger;

    public OperatorService(
        UnderdomeDbContext db,
        IPinHasher pinHasher,
        ISettingsStore settings,
        IAuditWriter audit,
        IOptions<PanelAuthOptions> options,
        OperatorAuthLock authLock,
        LoginSourceTracker sources,
        TimeProvider time,
        ILogger<OperatorService> logger)
    {
        _sources = sources;
        _db = db;
        _pinHasher = pinHasher;
        _settings = settings;
        _audit = audit;
        _options = options;
        _authLock = authLock;
        _time = time;
        _logger = logger;
    }

    /// <summary>Elenco pubblico (anonimo, solo LAN) degli operatori abilitati per la schermata di login (Q45).</summary>
    public async Task<IReadOnlyList<LoginOperatorSummary>> ListLoginOperatorsAsync(CancellationToken cancellationToken = default)
        => await _db.Operators.AsNoTracking()
            .Where(o => o.IsEnabled)
            .OrderBy(o => o.Name)
            .Select(o => new LoginOperatorSummary(o.Id, o.Name))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    /// <summary>Elenco completo degli operatori per l'amministratore e la CLI (mai hash o timbro).</summary>
    public async Task<IReadOnlyList<OperatorView>> ListAllAsync(CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow();
        var entities = await _db.Operators.AsNoTracking()
            .OrderBy(o => o.Name)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return entities.Select(o => ToView(o, now)).ToList();
    }

    /// <summary>Recupera i dati dell'operatore autenticato corrente e la scadenza di inattivita'.</summary>
    public async Task<(AuthenticatedOperator Operator, int InactivityMinutes)?> GetAuthenticatedAsync(
        Guid operatorId,
        CancellationToken cancellationToken = default)
    {
        var op = await _db.Operators.AsNoTracking()
            .Where(o => o.Id == operatorId && o.IsEnabled)
            .Select(o => new { o.Id, o.Name, o.Role })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (op is null)
        {
            return null;
        }

        var inactivityMinutes = Math.Max(1, await _settings.GetIntAsync(SettingKeys.PanelInactivityMinutes, cancellationToken).ConfigureAwait(false));
        return (new AuthenticatedOperator(op.Id, op.Name, op.Role.ToString()), inactivityMinutes);
    }

    /// <summary>Verifica PIN, gestisce blocco progressivo per coppia operatore + IP e globale, e audit
    /// (SC-14; piano 031, Q57 = B).
    /// Serializzato per <paramref name="operatorId"/> tramite <see cref="OperatorAuthLock"/> per impedire
    /// race condition su <c>FailedAttempts</c>/<c>LockedUntil</c> ed evitare PBKDF2 paralleli.</summary>
    public async Task<LoginAttemptResult> AuthenticateAsync(
        Guid operatorId,
        string pin,
        string? remoteIp,
        CancellationToken cancellationToken = default)
    {
        using var loginGate = await _authLock.AcquireLoginLockAsync(operatorId, cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var op = await _db.Operators
            .FirstOrDefaultAsync(o => o.Id == operatorId, cancellationToken)
            .ConfigureAwait(false);

        // Piano 031: chiave della sorgente (operatore + IP normalizzato, IPv6 → /64, assente → "unknown"),
        // ricavata subito perche' audit e log di tutti i percorsi di errore usino lo stesso valore (NF-06).
        var sourceKey = LoginSourceKey.Create(operatorId, remoteIp);
        var sourceIp = sourceKey.RemoteIp;

        if (op is null || !op.IsEnabled)
        {
            // Evita timing oracle su operatore inesistente o disabilitato.
            _pinHasher.DummyVerify(pin);
            var reason = op is null ? "unknown" : "disabled";
            await _audit.WriteAsync(
                Actor.System,
                AuditActions.OperatorLoginFailed,
                "Operator",
                operatorId.ToString("D"),
                new { remoteIp = sourceIp, reason },
                cancellationToken).ConfigureAwait(false);
            PanelAuthLog.LoginFailed(_logger, operatorId, sourceIp, reason);
            return LoginAttemptResult.InvalidCredentials();
        }

        if (op.LockedUntil is { } lockedUntil && lockedUntil > now)
        {
            var retryAfter = Math.Max(1, (int)Math.Ceiling((lockedUntil - now).TotalSeconds));
            await _audit.WriteAsync(
                Actor.Operator(op.Id),
                AuditActions.OperatorLoginFailed,
                "Operator",
                op.Id.ToString("D"),
                new { remoteIp = sourceIp, reason = "locked", retryAfterSeconds = retryAfter },
                cancellationToken).ConfigureAwait(false);
            PanelAuthLog.LoginBlockedByLockout(_logger, op.Id, sourceIp, retryAfter);
            return LoginAttemptResult.LockedOut(retryAfter);
        }

        // Piano 031, par. 5.3: blocco della sola sorgente (coppia operatore + IP); il PIN non viene verificato.
        // Q57 criterio 4, opzione A: un timbro cambiato anche da un altro processo (admin reset-pin) azzera le coppie.
        _sources.ObserveSecurityStamp(op.Id, op.SecurityStamp);
        if (_sources.TryGetLock(sourceKey, now) is { } sourceRetryAfter)
        {
            await _audit.WriteAsync(
                Actor.Operator(op.Id),
                AuditActions.OperatorLoginFailed,
                "Operator",
                op.Id.ToString("D"),
                new { remoteIp = sourceIp, reason = "source-locked", retryAfterSeconds = sourceRetryAfter },
                cancellationToken).ConfigureAwait(false);
            PanelAuthLog.LoginBlockedBySourceLockout(_logger, op.Id, sourceIp, sourceRetryAfter);
            return LoginAttemptResult.LockedOut(sourceRetryAfter);
        }

        bool valid;
        if (!_pinHasher.IsValidPinFormat(pin))
        {
            _pinHasher.DummyVerify(pin);
            valid = false;
        }
        else
        {
            valid = _pinHasher.VerifyPin(pin, op.PinHash);
        }

        if (!valid)
        {
            var opts = _options.Value;
            var sourceLockoutMinutes = _sources.RegisterFailure(sourceKey, now, opts);

            // Blocco globale dell'operatore: rete di sicurezza contro gli attacchi da piu' IP (piano 031).
            op.FailedAttempts++;
            op.UpdatedAt = now;

            int? lockoutMinutes = null;
            if (op.FailedAttempts >= opts.OperatorMaxFailedAttempts)
            {
                var stepIndex = Math.Min(op.FailedAttempts - opts.OperatorMaxFailedAttempts, opts.OperatorLockoutMinutesSteps.Count - 1);
                lockoutMinutes = opts.OperatorLockoutMinutesSteps[stepIndex];
                op.LockedUntil = now.AddMinutes(lockoutMinutes.Value);
            }

            await _audit.WriteAsync(
                Actor.Operator(op.Id),
                AuditActions.OperatorLoginFailed,
                "Operator",
                op.Id.ToString("D"),
                new { remoteIp = sourceIp, failedAttempts = op.FailedAttempts },
                cancellationToken).ConfigureAwait(false);

            if (lockoutMinutes is { } minutes)
            {
                await _audit.WriteAsync(
                    Actor.Operator(op.Id),
                    AuditActions.OperatorLockedOut,
                    "Operator",
                    op.Id.ToString("D"),
                    new { remoteIp = sourceIp, failedAttempts = op.FailedAttempts, lockoutMinutes = minutes, lockedUntil = op.LockedUntil },
                    cancellationToken).ConfigureAwait(false);
                PanelAuthLog.OperatorLockedOut(_logger, op.Id, op.Name, minutes, op.FailedAttempts, sourceIp);
            }

            if (sourceLockoutMinutes is { } sourceMinutes)
            {
                var sourceFailures = _sources.GetFailures(sourceKey);
                await _audit.WriteAsync(
                    Actor.Operator(op.Id),
                    AuditActions.OperatorSourceLockedOut,
                    "Operator",
                    op.Id.ToString("D"),
                    new { remoteIp = sourceIp, failures = sourceFailures, lockoutMinutes = sourceMinutes },
                    cancellationToken).ConfigureAwait(false);
                PanelAuthLog.OperatorSourceLockedOut(_logger, op.Id, sourceIp, sourceMinutes, sourceFailures);
            }

            if (lockoutMinutes is null && sourceLockoutMinutes is null)
            {
                PanelAuthLog.LoginFailed(_logger, op.Id, sourceIp, "invalid-pin");
            }

            return LoginAttemptResult.InvalidCredentials();
        }

        op.FailedAttempts = 0;
        op.LockedUntil = null;
        op.UpdatedAt = now;
        _sources.Reset(sourceKey);

        var inactivityMinutes = Math.Max(1, await _settings.GetIntAsync(SettingKeys.PanelInactivityMinutes, cancellationToken).ConfigureAwait(false));

        // Piano 029, par. 5.2: pulizia delle sessioni scadute dell'operatore e nuova sessione registrata,
        // salvata insieme all'audit del login.
        var expiredBefore = now.AddMinutes(-inactivityMinutes);
        await _db.PanelSessions
            .Where(s => s.OperatorId == op.Id && s.LastSeenAt <= expiredBefore)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        var session = new PanelSession
        {
            Id = Guid.CreateVersion7(now),
            OperatorId = op.Id,
            CreatedAt = now,
            LastSeenAt = now,
        };
        _db.PanelSessions.Add(session);

        await _audit.WriteAsync(
            Actor.Operator(op.Id),
            AuditActions.OperatorLoginSucceeded,
            "Operator",
            op.Id.ToString("D"),
            new { remoteIp, sessionId = session.Id },
            cancellationToken).ConfigureAwait(false);
        PanelAuthLog.LoginSucceeded(_logger, op.Id, op.Name, op.Role, remoteIp);

        return LoginAttemptResult.Succeeded(op, inactivityMinutes, session.Id);
    }

    /// <summary>Crea un nuovo operatore (da pannello Admin o da CLI).</summary>
    public async Task<OperatorMutationResult> CreateAsync(
        string name,
        string pin,
        OperatorRole role,
        Actor actor,
        string via,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!TryNormalizeName(name, out var normalizedName))
        {
            return OperatorMutationResult.Fail(OperatorMutationStatus.InvalidInput, "Nome operatore non valido (1–64 caratteri).");
        }

        if (!Enum.IsDefined(role))
        {
            return OperatorMutationResult.Fail(OperatorMutationStatus.InvalidInput, "Ruolo operatore non valido.");
        }

        if (!_pinHasher.IsValidPinFormat(pin))
        {
            var opts = _options.Value;
            return OperatorMutationResult.Fail(
                OperatorMutationStatus.InvalidInput,
                $"Il PIN deve contenere solo cifre ({opts.MinPinLength}–{opts.MaxPinLength} cifre).");
        }

        var exists = await _db.Operators.AsNoTracking()
            .AnyAsync(o => o.Name == normalizedName, cancellationToken)
            .ConfigureAwait(false);
        if (exists)
        {
            return OperatorMutationResult.Fail(OperatorMutationStatus.Conflict, "Esiste gia' un operatore con questo nome.");
        }

        var now = _time.GetUtcNow();
        var op = new Operator
        {
            Id = Guid.CreateVersion7(now),
            Name = normalizedName,
            PinHash = _pinHasher.HashPin(pin),
            Role = role,
            IsEnabled = true,
            FailedAttempts = 0,
            LockedUntil = null,
            SecurityStamp = GenerateSecurityStamp(),
            CreatedAt = now,
            UpdatedAt = now,
        };

        _db.Operators.Add(op);
        try
        {
            await _audit.WriteAsync(
                actor,
                AuditActions.OperatorCreated,
                "Operator",
                op.Id.ToString("D"),
                new { name = op.Name, role = op.Role.ToString(), via },
                cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            return OperatorMutationResult.Fail(OperatorMutationStatus.Conflict, "Esiste gia' un operatore con questo nome.");
        }

        PanelAuthLog.OperatorCreated(_logger, op.Id, op.Name, op.Role, via);
        return OperatorMutationResult.Ok(ToView(op, now));
    }

    /// <summary>Aggiorna nome, ruolo, stato, PIN o sblocco di un operatore dal pannello Admin.
    /// Serializzato e transazionale per garantire la protezione dell'ultimo <c>Admin</c> attivo e l'atomicita' dell'audit.</summary>
    public async Task<OperatorMutationResult> UpdateAsync(
        Guid operatorId,
        UpdateOperatorCommand command,
        Actor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(actor);

        using var mutationGate = await _authLock.AcquireMutationLockAsync(cancellationToken).ConfigureAwait(false);
        var tx = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (tx.ConfigureAwait(false))
        {
            var op = await _db.Operators
                .FirstOrDefaultAsync(o => o.Id == operatorId, cancellationToken)
                .ConfigureAwait(false);
            if (op is null)
            {
                return OperatorMutationResult.Fail(OperatorMutationStatus.NotFound, "Operatore non trovato.");
            }

            string? normalizedName = null;
            if (command.Name is not null)
            {
                if (!TryNormalizeName(command.Name, out normalizedName))
                {
                    return OperatorMutationResult.Fail(OperatorMutationStatus.InvalidInput, "Nome operatore non valido (1–64 caratteri).");
                }

                if (!string.Equals(op.Name, normalizedName, StringComparison.OrdinalIgnoreCase))
                {
                    var duplicate = await _db.Operators.AsNoTracking()
                        .AnyAsync(o => o.Id != operatorId && o.Name == normalizedName, cancellationToken)
                        .ConfigureAwait(false);
                    if (duplicate)
                    {
                        return OperatorMutationResult.Fail(OperatorMutationStatus.Conflict, "Esiste gia' un operatore con questo nome.");
                    }
                }
            }

            if (command.Role is { } requestedRole && !Enum.IsDefined(requestedRole))
            {
                return OperatorMutationResult.Fail(OperatorMutationStatus.InvalidInput, "Ruolo operatore non valido.");
            }

            if (command.NewPin is not null && !_pinHasher.IsValidPinFormat(command.NewPin))
            {
                var opts = _options.Value;
                return OperatorMutationResult.Fail(
                    OperatorMutationStatus.InvalidInput,
                    $"Il PIN deve contenere solo cifre ({opts.MinPinLength}–{opts.MaxPinLength} cifre).");
            }

            // Protezione atomica ultimo Admin attivo (criterio 7, PN-14).
            var targetRole = command.Role ?? op.Role;
            var targetEnabled = command.IsEnabled ?? op.IsEnabled;
            if (op.IsEnabled && op.Role == OperatorRole.Admin && (!targetEnabled || targetRole != OperatorRole.Admin))
            {
                var otherActiveAdmins = await _db.Operators.AsNoTracking()
                    .CountAsync(o => o.Id != op.Id && o.IsEnabled && o.Role == OperatorRole.Admin, cancellationToken)
                    .ConfigureAwait(false);
                if (otherActiveAdmins == 0)
                {
                    return OperatorMutationResult.Fail(
                        OperatorMutationStatus.Conflict,
                        "Impossibile disabilitare o declassare l'ultimo amministratore attivo.");
                }
            }

            var now = _time.GetUtcNow();
            var updatedProfile = false;
            var pinChanged = false;
            var unlocked = false;
            var rotateStamp = false;

            if (normalizedName is not null && !string.Equals(op.Name, normalizedName, StringComparison.Ordinal))
            {
                op.Name = normalizedName;
                updatedProfile = true;
            }

            if (command.Role is { } newRole && newRole != op.Role)
            {
                op.Role = newRole;
                updatedProfile = true;
                rotateStamp = true;
            }

            if (command.IsEnabled is { } newEnabled && newEnabled != op.IsEnabled)
            {
                op.IsEnabled = newEnabled;
                updatedProfile = true;
                if (!newEnabled)
                {
                    rotateStamp = true;
                }
            }

            if (command.NewPin is not null)
            {
                op.PinHash = _pinHasher.HashPin(command.NewPin);
                pinChanged = true;
                rotateStamp = true;
            }

            if (command.Unlock == true)
            {
                op.FailedAttempts = 0;
                op.LockedUntil = null;
                unlocked = true;
            }

            if (rotateStamp)
            {
                op.SecurityStamp = GenerateSecurityStamp();

                // Piano 029, par. 5.4: la rotazione del timbro cancella anche tutte le sessioni registrate.
                await _db.PanelSessions
                    .Where(s => s.OperatorId == op.Id)
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            if (updatedProfile || pinChanged || unlocked)
            {
                op.UpdatedAt = now;
                var targetId = op.Id.ToString("D");
                if (updatedProfile)
                {
                    _db.AuditEntries.Add(CreateAuditEntry(
                        actor,
                        AuditActions.OperatorUpdated,
                        targetId,
                        new { name = op.Name, role = op.Role.ToString(), isEnabled = op.IsEnabled },
                        now));
                }

                if (pinChanged)
                {
                    _db.AuditEntries.Add(CreateAuditEntry(
                        actor,
                        AuditActions.OperatorPinChanged,
                        targetId,
                        new { name = op.Name, via = "panel" },
                        now));
                }

                if (unlocked)
                {
                    _db.AuditEntries.Add(CreateAuditEntry(
                        actor,
                        AuditActions.OperatorUnlocked,
                        targetId,
                        new { name = op.Name },
                        now));
                }

                try
                {
                    await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
                {
                    return OperatorMutationResult.Fail(OperatorMutationStatus.Conflict, "Esiste gia' un operatore con questo nome.");
                }

                if (updatedProfile)
                {
                    PanelAuthLog.OperatorUpdated(_logger, op.Id, op.Name);
                }

                if (pinChanged)
                {
                    PanelAuthLog.OperatorPinChanged(_logger, op.Id, "panel");
                }

                if (unlocked)
                {
                    _sources.ResetOperator(op.Id);
                    PanelAuthLog.OperatorUnlocked(_logger, op.Id);
                }
            }

            return OperatorMutationResult.Ok(ToView(op, now));
        }
    }

    /// <summary>Reimposta il PIN per nome dalla CLI, sblocca eventuale lockout e ruota <c>SecurityStamp</c>.</summary>
    public async Task<OperatorMutationResult> ResetPinByNameAsync(
        string name,
        string newPin,
        Actor actor,
        string via,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!TryNormalizeName(name, out var normalizedName))
        {
            return OperatorMutationResult.Fail(OperatorMutationStatus.InvalidInput, "Nome operatore non valido.");
        }

        if (!_pinHasher.IsValidPinFormat(newPin))
        {
            var opts = _options.Value;
            return OperatorMutationResult.Fail(
                OperatorMutationStatus.InvalidInput,
                $"Il PIN deve contenere solo cifre ({opts.MinPinLength}–{opts.MaxPinLength} cifre).");
        }

        var op = await _db.Operators
            .FirstOrDefaultAsync(o => o.Name == normalizedName, cancellationToken)
            .ConfigureAwait(false);
        if (op is null)
        {
            return OperatorMutationResult.Fail(OperatorMutationStatus.NotFound, $"Operatore '{normalizedName}' non trovato.");
        }

        var now = _time.GetUtcNow();
        op.PinHash = _pinHasher.HashPin(newPin);
        op.FailedAttempts = 0;
        op.LockedUntil = null;
        op.SecurityStamp = GenerateSecurityStamp();
        op.UpdatedAt = now;

        // Piano 029, par. 5.4: timbro ruotato e sessioni registrate cancellate nella stessa transazione.
        var tx = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (tx.ConfigureAwait(false))
        {
            await _db.PanelSessions
                .Where(s => s.OperatorId == op.Id)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);
            await _audit.WriteAsync(
                actor,
                AuditActions.OperatorPinChanged,
                "Operator",
                op.Id.ToString("D"),
                new { name = op.Name, via },
                cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        _sources.ResetOperator(op.Id);
        PanelAuthLog.OperatorPinChanged(_logger, op.Id, via);

        return OperatorMutationResult.Ok(ToView(op, now));
    }

    /// <summary>Logout esplicito (piano 029, par. 5.4): cancella la sessione registrata di questo dispositivo
    /// e scrive l'audit <c>OperatorLogout</c> con l'id di sessione (mai il valore del cookie).</summary>
    public async Task RecordLogoutAsync(Guid operatorId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        await _db.PanelSessions
            .Where(s => s.Id == sessionId && s.OperatorId == operatorId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _audit.WriteAsync(
            Actor.Operator(operatorId),
            AuditActions.OperatorLogout,
            "Operator",
            operatorId.ToString("D"),
            new { sessionId },
            cancellationToken).ConfigureAwait(false);
        PanelAuthLog.Logout(_logger, operatorId, sessionId);
    }

    public static bool TryParseRole(string? raw, out OperatorRole role)
    {
        role = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        // Rifiuta valori numerici (es. "0", "1"): si accettano solo i nomi testuali.
        if (char.IsDigit(trimmed[0]) || trimmed[0] is '+' or '-')
        {
            return false;
        }

        return Enum.TryParse(trimmed, ignoreCase: true, out role) && Enum.IsDefined(role);
    }

    public static bool TryNormalizeName(string? raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxNameLength)
        {
            return false;
        }

        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
            {
                return false;
            }
        }

        normalized = trimmed;
        return true;
    }

    public static string GenerateSecurityStamp()
        => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(SecurityStampBytes));

    private static OperatorView ToView(Operator op, DateTimeOffset now)
        => new(
            op.Id,
            op.Name,
            op.Role.ToString(),
            op.IsEnabled,
            op.FailedAttempts,
            op.LockedUntil is { } until && until > now ? until : null,
            op.CreatedAt);

    private static AuditEntry CreateAuditEntry(Actor actor, string action, string targetId, object? details, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        OccurredAt = now,
        ActorType = actor.Type,
        ActorId = actor.Id,
        Action = action,
        TargetType = "Operator",
        TargetId = targetId,
        DetailsJson = JsonDefaults.Serialize(details),
    };

    private static bool IsUniqueConstraintViolation(DbUpdateException ex)
        => ex.InnerException is SqliteException { SqliteErrorCode: 19 };
}

/// <summary>Voce anonima per la selezione operatore sul tablet (Q45): mai ruoli, hash o stato blocco.</summary>
public sealed record LoginOperatorSummary(Guid Id, string Name);

/// <summary>Identita' dell'operatore autenticato restituita da login e <c>/api/auth/me</c>.</summary>
public sealed record AuthenticatedOperator(Guid Id, string Name, string Role);

/// <summary>Vista completa di un operatore per l'amministratore (mai hash o timbro di sicurezza).</summary>
public sealed record OperatorView(
    Guid Id,
    string Name,
    string Role,
    bool IsEnabled,
    int FailedAttempts,
    DateTimeOffset? LockedUntil,
    DateTimeOffset CreatedAt);

public sealed record UpdateOperatorCommand(
    string? Name = null,
    OperatorRole? Role = null,
    bool? IsEnabled = null,
    string? NewPin = null,
    bool? Unlock = null);

public enum LoginAttemptStatus
{
    Succeeded,
    InvalidCredentials,
    LockedOut,
}

public sealed record LoginAttemptResult(
    LoginAttemptStatus Status,
    Operator? Operator,
    int InactivityMinutes,
    int RetryAfterSeconds,
    Guid? SessionId)
{
    public static LoginAttemptResult Succeeded(Operator op, int inactivityMinutes, Guid sessionId)
        => new(LoginAttemptStatus.Succeeded, op, inactivityMinutes, 0, sessionId);

    public static LoginAttemptResult InvalidCredentials()
        => new(LoginAttemptStatus.InvalidCredentials, null, 0, 0, null);

    public static LoginAttemptResult LockedOut(int retryAfterSeconds)
        => new(LoginAttemptStatus.LockedOut, null, 0, retryAfterSeconds, null);
}

public enum OperatorMutationStatus
{
    Ok,
    InvalidInput,
    NotFound,
    Conflict,
}

public sealed record OperatorMutationResult(
    OperatorMutationStatus Status,
    OperatorView? Operator,
    string? Error)
{
    public static OperatorMutationResult Ok(OperatorView op) => new(OperatorMutationStatus.Ok, op, null);

    public static OperatorMutationResult Fail(OperatorMutationStatus status, string error) => new(status, null, error);
}
