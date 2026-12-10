using System.Globalization;
using Microsoft.Extensions.Options;
using Underdome.Server.Persistence;

namespace Underdome.Server.Backup;

/// <summary>Controlli all'avvio della sezione <c>Backup</c> (piano 015, par. 5.1): un valore non valido
/// impedisce l'avvio (<c>OptionsValidationException</c> → codice di uscita 3).</summary>
// Req: NF-09, SV-03
public sealed class BackupOptionsValidator : IValidateOptions<BackupOptions>
{
    /// <summary>Storico minimo sulla destinazione esterna imposto da SV-03.</summary>
    public const int MinimumRetentionDays = 30;

    public ValidateOptionsResult Validate(string? name, BackupOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (!TryParseDailyAt(options.DailyAtLocalTime, out _))
        {
            failures.Add($"NF-09: Backup:DailyAtLocalTime '{options.DailyAtLocalTime}' non e' un orario HH:mm valido.");
        }

        if (!string.IsNullOrWhiteSpace(options.Destination))
        {
            var expanded = Environment.ExpandEnvironmentVariables(options.Destination);
            if (!Path.IsPathFullyQualified(expanded) || expanded.Contains('%', StringComparison.Ordinal))
            {
                failures.Add("SV-03: Backup:Destination deve essere un percorso assoluto (es. E:\\UnderdomeBackup) oppure vuoto.");
            }
        }

        if (options.RetentionDays < MinimumRetentionDays)
        {
            failures.Add($"SV-03: Backup:RetentionDays = {options.RetentionDays}: servono almeno {MinimumRetentionDays} giorni di storico.");
        }

        if (options.LocalRetentionDays < 1)
        {
            failures.Add("NF-09: Backup:LocalRetentionDays deve essere almeno 1.");
        }

        if (options.PreMigrationRetentionDays < 1)
        {
            failures.Add("NF-09: Backup:PreMigrationRetentionDays deve essere almeno 1.");
        }

        if (options.CatchUpAfterHours < 1)
        {
            failures.Add("NF-09: Backup:CatchUpAfterHours deve essere almeno 1.");
        }

        if (options.StartupDelaySeconds < 0)
        {
            failures.Add("NF-09: Backup:StartupDelaySeconds non puo' essere negativo.");
        }

        if (options.IncludeMedia && string.IsNullOrWhiteSpace(options.MediaDirectory))
        {
            failures.Add("NF-09: Backup:MediaDirectory e' obbligatorio con Backup:IncludeMedia = true.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    /// <summary>Orario <c>HH:mm</c> (o <c>H:mm</c>), 00:00–23:59.</summary>
    public static bool TryParseDailyAt(string? value, out TimeOnly time)
        => TimeOnly.TryParseExact(value, ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
}
