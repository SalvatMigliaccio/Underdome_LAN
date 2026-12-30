using System.Collections.Frozen;

namespace Underdome.Agent.Cleanup;

/// <summary>Percorso di pulizia (piano 038, par. 5.4). Restituisce vero se la postazione e' tornata Pronta.</summary>
// Req: CV-02, SC-10
internal interface ICleanupRunner
{
    Task<bool> RunAsync(CancellationToken cancellationToken);
}

/// <summary>Esito di un passo della pulizia.</summary>
internal readonly record struct CleanupStepResult(bool Succeeded, string? ErrorCode)
{
    public static CleanupStepResult Success { get; } = new(true, null);

    public static CleanupStepResult Failure(string errorCode) => new(false, errorCode);
}

/// <summary>Passo della pulizia (piano 038, par. 5.4): il 045 aggiunge <c>CloseClientApplications</c>, M6 profilo e launcher.</summary>
// Req: AG-05, SC-10
internal interface ICleanupStep
{
    /// <summary>Nome usato in <c>Agent:Cleanup:Steps</c> (uno di <see cref="CleanupStepNames.Known"/>).</summary>
    string Name { get; }

    Task<CleanupStepResult> RunAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Elenco chiuso dei passi di pulizia disponibili in questa versione dell'agente (piano 045 e piano 071, Q116 = A), in ordine
/// canonico. Un nome non in elenco in <c>Agent:Cleanup:Steps</c> o un ordine diverso da <see cref="CanonicalOrder"/> e'
/// configurazione non valida (codice 3).
/// </summary>
// Req: NF-09, SC-10, AG-05
internal static class CleanupStepNames
{
    /// <summary>Chiusura di tutte le applicazioni del cliente (piano 045, par. 5.2): processi rimasti = <c>apps-still-running</c>.</summary>
    public const string CloseClientApplications = "CloseClientApplications";

    /// <summary>Cartelle e variabili del cliente reindirizzate fuori dal profilo (piano 071, Q118): <c>profile-redirected</c>.</summary>
    public const string InspectProfileRedirections = "InspectProfileRedirections";

    /// <summary>Logout di tutte le sessioni del cliente (piano 071): <c>logoff-failed</c>.</summary>
    public const string LogoffClientSession = "LogoffClientSession";

    /// <summary>Eliminazione del profilo del cliente (piano 071): <c>profile-delete-failed</c>, <c>profile-remnants</c>.</summary>
    public const string DeleteClientProfile = "DeleteClientProfile";

    /// <summary>File dei launcher fuori dal profilo (piano 071, par. 5.4): <c>launcher-clean-failed</c>.</summary>
    public const string CleanLauncherData = "CleanLauncherData";

    /// <summary>Nuovo accesso automatico con profilo nuovo (piano 071, Q117): <c>fresh-session-timeout</c>, <c>temporary-profile</c>.</summary>
    public const string AwaitFreshClientSession = "AwaitFreshClientSession";

    /// <summary>Ordine canonico dei passi (piano 071, par. 5.2).</summary>
    public static IReadOnlyList<string> CanonicalOrder { get; } =
    [
        CloseClientApplications,
        InspectProfileRedirections,
        LogoffClientSession,
        DeleteClientProfile,
        CleanLauncherData,
        AwaitFreshClientSession,
    ];

    public static FrozenSet<string> Known { get; } = CanonicalOrder.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// Insieme completo (piano 071, par. 5.3): se <c>Agent:Cleanup:Steps</c> li contiene tutti, in <c>Wts</c>, la pulizia riuscita
    /// porta a Pronta senza il consenso <c>PartialCleanupAcknowledged</c>.
    /// </summary>
    public static FrozenSet<string> CompleteSet { get; } = Known;

    /// <summary>Passi che toccano sessione, profilo o file del cliente: in <c>CurrentUser</c> (sviluppo) si saltano sempre (Q70).</summary>
    public static FrozenSet<string> WtsOnly { get; } = new[]
    {
        InspectProfileRedirections,
        LogoffClientSession,
        DeleteClientProfile,
        CleanLauncherData,
        AwaitFreshClientSession,
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Vero se i nomi noti di <paramref name="steps"/> rispettano l'ordine canonico (sottoinsiemi ammessi).</summary>
    public static bool IsCanonicalOrder(IEnumerable<string> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var last = -1;
        foreach (var step in steps)
        {
            var index = IndexOf(step);
            if (index < 0)
            {
                continue;
            }

            if (index < last)
            {
                return false;
            }

            last = index;
        }

        return true;
    }

    private static int IndexOf(string step)
    {
        for (var i = 0; i < CanonicalOrder.Count; i++)
        {
            if (string.Equals(CanonicalOrder[i], step, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>
/// Stato della pulizia in corso condiviso tra i passi (piano 071): istante d'inizio della pulizia e del passo
/// <c>DeleteClientProfile</c>, da cui <c>AwaitFreshClientSession</c> riconosce un profilo nuovo; salto del controllo dei
/// reindirizzamenti chiesto dal gestore (piano 078, par. 5.2), valido per una sola pulizia. Solo in memoria, mai nel journal: dopo
/// un riavvio la pulizia si ripete da capo con tutti i controlli (CV-02).
/// </summary>
// Req: CV-02, SC-07, D-22
internal sealed class CleanupRunState
{
    private readonly Lock _lock = new();
    private DateTimeOffset? _cleanupStarted;
    private DateTimeOffset? _profileDeletionStarted;
    private Guid? _skipRequested;
    private Guid? _skipCurrent;

    /// <summary>Inizio della pulizia in corso (impostato dal percorso a ogni avvio).</summary>
    public DateTimeOffset? CleanupStartedUtc
    {
        get
        {
            lock (_lock)
            {
                return _cleanupStarted;
            }
        }
    }

    /// <summary>Inizio del passo <c>DeleteClientProfile</c> della pulizia in corso, o <see langword="null"/>.</summary>
    public DateTimeOffset? ProfileDeletionStartedUtc
    {
        get
        {
            lock (_lock)
            {
                return _profileDeletionStarted;
            }
        }
    }

    /// <summary>
    /// Comando <c>RetryCleanup</c> che ha chiesto di saltare <c>InspectProfileRedirections</c> nella pulizia in corso (piano 078,
    /// par. 5.2), o <see langword="null"/> se il controllo va fatto.
    /// </summary>
    public Guid? RedirectionCheckSkipCommandId
    {
        get
        {
            lock (_lock)
            {
                return _skipCurrent;
            }
        }
    }

    /// <summary>
    /// Salto del controllo dei reindirizzamenti chiesto dal comando <paramref name="commandId"/> (piano 078, par. 5.2): vale per la
    /// prossima pulizia che parte davvero (<see cref="BeginCleanup"/>), poi si azzera.
    /// </summary>
    public void RequestRedirectionCheckSkip(Guid commandId)
    {
        lock (_lock)
        {
            _skipRequested = commandId;
        }
    }

    /// <summary>
    /// Fine (o mancato avvio) di una pulizia: il salto richiesto e non usato si scarta e quello della pulizia corrente si azzera
    /// (piano 078, par. 5.2: una sola esecuzione).
    /// </summary>
    public void DiscardRedirectionCheckSkip()
    {
        lock (_lock)
        {
            _skipRequested = null;
            _skipCurrent = null;
        }
    }

    /// <summary>
    /// Nuova pulizia: azzera l'inizio dell'eliminazione del profilo e sposta l'eventuale salto richiesto nella pulizia corrente,
    /// azzerando la richiesta (piano 078, par. 5.2).
    /// </summary>
    public void BeginCleanup(DateTimeOffset now)
    {
        lock (_lock)
        {
            _cleanupStarted = now;
            _profileDeletionStarted = null;
            _skipCurrent = _skipRequested;
            _skipRequested = null;
        }
    }

    public void MarkProfileDeletionStarted(DateTimeOffset now)
    {
        lock (_lock)
        {
            _profileDeletionStarted = now;
        }
    }
}

/// <summary>
/// Tempi dei passi che attendono (piano 071): ogni passo smette di attendere poco prima del suo tempo massimo, cosi' restituisce
/// il proprio codice (<c>logoff-failed</c>, <c>profile-delete-failed</c>, <c>fresh-session-timeout</c>) invece di
/// <c>step-timeout</c>.
/// </summary>
internal static class CleanupTiming
{
    /// <summary>Margine lasciato al percorso prima del suo tempo massimo.</summary>
    public static TimeSpan Margin { get; } = TimeSpan.FromSeconds(2);

    /// <summary>Tempo di attesa del passo dato il suo tempo massimo.</summary>
    public static TimeSpan Budget(TimeSpan timeout) => timeout > Margin * 2 ? timeout - Margin : timeout / 2;
}
