using System.Reflection;
using System.Text.RegularExpressions;
using Underdome.Agent.Commands;
using Underdome.Agent.Launching;

namespace Underdome.Agent.Tests.Architecture;

// Req: PN-05, SC-10, NF-10 - piano 075 par. 5.2 (qa M6): ogni codice che l'agente puo' mandare come motivo di una pulizia fallita
// (CleanupFailed.errorCode) o come codice di un avviso AgentError deve avere un testo nel pannello
// (web/panel/src/i18n/it.ts, stations.alerts.reasons), salvo i codici elencati qui sotto come volutamente generici.
// Se uno dei piani 069-071 (o successivi) aggiunge un codice, questo test obbliga ad aggiornare la tabella del 075.
public sealed partial class PanelReasonCodesTests
{
    /// <summary>Codici dei comandi che non sono mai il motivo di una pulizia fallita (risposte ai comandi, piano 038).</summary>
    private static readonly HashSet<string> CommandOnlyCodes = new(StringComparer.Ordinal)
    {
        "malformed", "not-supported", "not-allowed-in-state", "agent-error", "unknown-item", "close-failed", "shutdown-failed",
    };

    /// <summary>
    /// Codici di avviso dell'agente fuori dalla tabella del 075 (piani 036, 041, 044, 047, 058): il pannello mostra il testo generico
    /// con "(codice: ...)", come previsto da 075 par. 5.2 per i codici sconosciuti.
    /// </summary>
    private static readonly HashSet<string> GenericAlertCodes = new(StringComparer.Ordinal)
    {
        "invalid-catalog", "invalid-catalog-item", "invalid-matcher", "game-without-matcher", "client-user-missing",
        "media-hash-mismatch", "launch-handler-invalid", "pipe-squatted", "clock-skew",
    };

    private static HashSet<string> PanelReasonCodes()
    {
        var text = File.ReadAllText(Path.Combine(RepoFiles.Root, "web", "panel", "src", "i18n", "it.ts"));
        var start = text.IndexOf("reasons: {", StringComparison.Ordinal);
        Assert.True(start >= 0, "Sezione stations.alerts.reasons non trovata in it.ts.");
        var end = text.IndexOf('}', start);
        var block = text[start..end];
        return [.. ReasonKey().Matches(block).Select(m => m.Groups[1].Value)];
    }

    private static IEnumerable<string> CommandErrorCodeValues() =>
        typeof(CommandErrorCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!);

    [Fact]
    [Trait("Req", "PN-05")]
    [Trait("Req", "SC-10")]
    public void EveryCleanupFailureCode_HasPanelText()
    {
        var reasons = PanelReasonCodes();
        var cleanupCodes = CommandErrorCodeValues().Where(c => !CommandOnlyCodes.Contains(c)).ToList();

        Assert.Contains("profile-remnants", cleanupCodes);
        var missing = cleanupCodes.Where(c => !reasons.Contains(c)).ToList();
        Assert.Empty(missing);
    }

    [Fact]
    [Trait("Req", "PN-05")]
    [Trait("Req", "NF-10")]
    public void EveryAgentAlertCodeInSources_HasPanelTextOrIsDeclaredGeneric()
    {
        var reasons = PanelReasonCodes();
        var sources = RepoFiles.StationSourceFiles(".cs").Where(f => f.Contains(Path.Combine("src", "Underdome.Agent") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        var literals = sources
            .Select(File.ReadAllText)
            .SelectMany(text => AlertLiteral().Matches(text).Concat(CatalogWarningLiteral().Matches(text)).Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        literals.Add(ProfileUnavailableException.Code);

        Assert.Contains("shell-adopted", literals);
        Assert.Contains("shell-unrestricted", literals);
        var missing = literals.Where(c => !reasons.Contains(c) && !GenericAlertCodes.Contains(c)).Order(StringComparer.Ordinal).ToList();
        Assert.Empty(missing);
    }

    [Fact]
    [Trait("Req", "PN-05")]
    public void PanelReasons_HaveNoStaleCodes()
    {
        // Ogni testo del pannello corrisponde a un codice che l'agente usa davvero (niente voci orfane dopo un cambio di nome).
        var sources = RepoFiles.StationSourceFiles(".cs")
            .Where(f => f.Contains(Path.Combine("src", "Underdome.Agent") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .Select(File.ReadAllText)
            .ToList();
        var known = CommandErrorCodeValues().ToHashSet(StringComparer.Ordinal);

        var stale = PanelReasonCodes()
            .Where(code => !known.Contains(code) && !sources.Any(s => s.Contains('"' + code + '"', StringComparison.Ordinal)))
            .ToList();

        Assert.Empty(stale);
    }

    [GeneratedRegex(@"'([a-z0-9-]{1,64})'\s*:")]
    private static partial Regex ReasonKey();

    [GeneratedRegex(@"Report\(\s*AgentAlertType\.AgentError\s*,\s*""([a-z0-9-]{1,64})""")]
    private static partial Regex AlertLiteral();

    // CatalogSync.WarnOnce(versione, voce, "codice", messaggio) inoltra il codice a Report(AgentError, ...).
    [GeneratedRegex(@"WarnOnce\([^;]*?,\s*""([a-z0-9-]{1,64})""\s*,")]
    private static partial Regex CatalogWarningLiteral();
}
