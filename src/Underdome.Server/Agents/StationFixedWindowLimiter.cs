using System.Collections.Concurrent;

namespace Underdome.Server.Agents;

/// <summary>Esito di <see cref="StationFixedWindowLimiter.TryAcquire"/>: <see cref="Allowed"/> indica se il messaggio
/// rientra nel limite; <see cref="FirstRejection"/> e' vero solo per la prima esclusione della finestra corrente
/// (per registrare un solo riepilogo per finestra).</summary>
public readonly record struct FixedWindowDecision(bool Allowed, bool FirstRejection);

/// <summary>
/// Limitatore a finestra fissa per postazione (piano 013, spostato qui dal piano 030 par. 5.2). Usa l'ora
/// passata dal chiamante (orologio iniettato) per determinismo nei test; nessuno stato statico.
/// </summary>
// Req: NF-04, SC-13
public sealed class StationFixedWindowLimiter
{
    private readonly ConcurrentDictionary<Guid, StationWindow> _windows = new();

    public FixedWindowDecision TryAcquire(Guid stationId, DateTimeOffset now, int permitLimit, int windowSeconds)
    {
        var window = _windows.GetOrAdd(stationId, _ => new StationWindow(now));
        var duration = TimeSpan.FromSeconds(windowSeconds);
        lock (window)
        {
            if (now >= window.WindowStart + duration || now < window.WindowStart)
            {
                window.WindowStart = now;
                window.Count = 0;
                window.Rejected = false;
            }

            if (window.Count >= permitLimit)
            {
                var first = !window.Rejected;
                window.Rejected = true;
                return new FixedWindowDecision(Allowed: false, FirstRejection: first);
            }

            window.Count++;
            return new FixedWindowDecision(Allowed: true, FirstRejection: false);
        }
    }

    private sealed class StationWindow(DateTimeOffset windowStart)
    {
        public DateTimeOffset WindowStart { get; set; } = windowStart;

        public int Count { get; set; }

        public bool Rejected { get; set; }
    }
}
