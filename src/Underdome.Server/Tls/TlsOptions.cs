using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.Extensions.Options;

namespace Underdome.Server.Tls;

/// <summary>Da dove viene il certificato HTTPS del server (piano 008, par. 5.2).</summary>
public enum TlsMode
{
    /// <summary>CA locale e certificato del server generati dal server stesso, cifrati con DPAPI (D-24).</summary>
    SelfSigned,

    /// <summary>Certificato di sviluppo di ASP.NET Core: ammesso solo nell'ambiente <c>Development</c>.</summary>
    DevelopmentCertificate,
}

/// <summary>Sezione <c>Tls</c> (piano 008, par. 5.2). Validata all'avvio.</summary>
// Req: SC-13, D-24, NF-09 - nomi, indirizzi e durate solo dalla configurazione.
public sealed class TlsOptions
{
    public const string SectionName = "Tls";

    public TlsMode Mode { get; set; } = TlsMode.SelfSigned;

    /// <summary>Cartella dei certificati, relativa a <c>Storage:DataDirectory</c> (o assoluta).</summary>
    [Required(AllowEmptyStrings = false)]
    public string CertificateDirectory { get; set; } = "certs";

    [Required(AllowEmptyStrings = false)]
    public string CommonName { get; set; } = "Underdome LAN Server";

    /// <summary>IP e nomi DNS con cui agenti e telefono raggiungono il tablet (Q15).</summary>
    public IReadOnlyList<string> SubjectAlternativeNames { get; set; } = [];

    [Range(1, 36500)]
    public int RootValidityDays { get; set; } = 3650;

    /// <summary>Al massimo 825 giorni: oltre, iOS e macOS rifiutano un certificato installato a mano.</summary>
    [Range(1, MaxServerValidityDays)]
    public int ServerValidityDays { get; set; } = 825;

    [Range(0, 36500)]
    public int RenewBeforeDays { get; set; } = 60;

    /// <summary>Subnet della sala (CIDR, es. <c>192.168.1.0/24</c>) per cui la CA puo' firmare (D-32).
    /// Obbligatorie fuori da Development; cambiarle richiede una nuova CA.</summary>
    public IReadOnlyList<string> PermittedSubnets { get; set; } = [];

    /// <summary>Nomi DNS (e sottodomini) del tablet per cui la CA puo' firmare (D-32).
    /// Obbligatori fuori da Development; cambiarli richiede una nuova CA.</summary>
    public IReadOnlyList<string> PermittedDnsNames { get; set; } = [];

    /// <summary>Giorni prima della scadenza della CA in cui compaiono Warning e avviso nel pannello
    /// (correzione 4 della revisione del piano 008).</summary>
    [Range(1, 36500)]
    public int RootExpiryWarningDays { get; set; } = 365;

    public const int MaxServerValidityDays = 825;
}

/// <summary>Controlli che le annotazioni non coprono: modalita' per ambiente e SAN.</summary>
// Req: SC-13, D-24 - fuori da Development il server non usa mai il certificato di sviluppo.
public sealed class TlsOptionsValidator : IValidateOptions<TlsOptions>
{
    private readonly IHostEnvironment _environment;

    public TlsOptionsValidator(IHostEnvironment environment)
    {
        _environment = environment;
    }

    public ValidateOptionsResult Validate(string? name, TlsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new List<string>();

        if (!Enum.IsDefined(options.Mode))
        {
            errors.Add("SC-13: Tls:Mode non valido");
        }

        if (options.Mode == TlsMode.DevelopmentCertificate && !_environment.IsDevelopment())
        {
            errors.Add("SC-13: Tls:Mode=DevelopmentCertificate e' ammesso solo nell'ambiente Development");
        }

        if (options.Mode == TlsMode.SelfSigned)
        {
            if (options.SubjectAlternativeNames.Count == 0)
            {
                errors.Add("SC-13: Tls:SubjectAlternativeNames vuoto: indicare IP e nome del tablet (D-24)");
            }

            foreach (var san in options.SubjectAlternativeNames)
            {
                if (!SubjectAlternativeNames.TryParse(san, out _))
                {
                    errors.Add($"SC-13: Tls:SubjectAlternativeNames contiene una voce non valida: '{san}'");
                }
            }

            if (options.RenewBeforeDays >= options.ServerValidityDays)
            {
                errors.Add("SC-13: Tls:RenewBeforeDays deve essere minore di Tls:ServerValidityDays");
            }

            if (options.ServerValidityDays > options.RootValidityDays)
            {
                errors.Add("SC-13: Tls:ServerValidityDays non puo' superare Tls:RootValidityDays");
            }

            if (options.RootExpiryWarningDays >= options.RootValidityDays)
            {
                errors.Add("SC-13: Tls:RootExpiryWarningDays deve essere minore di Tls:RootValidityDays");
            }

            ValidatePermittedNames(options, errors);
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    // Req: SC-13, D-32 - vincoli della CA presenti fuori da Development e SAN dentro i vincoli.
    private void ValidatePermittedNames(TlsOptions options, List<string> errors)
    {
        var valid = true;
        foreach (var subnet in options.PermittedSubnets)
        {
            if (!PermittedNames.TryParseSubnet(subnet, out _))
            {
                errors.Add($"SC-13: Tls:PermittedSubnets contiene una voce non valida: '{subnet}' (atteso CIDR senza bit dell'host, es. 192.168.1.0/24)");
                valid = false;
            }
        }

        foreach (var name in options.PermittedDnsNames)
        {
            if (!PermittedNames.TryParseDnsName(name, out _))
            {
                errors.Add($"SC-13: Tls:PermittedDnsNames contiene una voce non valida: '{name}'");
                valid = false;
            }
        }

        if (!_environment.IsDevelopment() && (options.PermittedSubnets.Count == 0 || options.PermittedDnsNames.Count == 0))
        {
            errors.Add("SC-13: Tls:PermittedSubnets e Tls:PermittedDnsNames sono obbligatori: subnet della sala e nomi del tablet (D-32)");
        }

        if (!valid)
        {
            return;
        }

        var permitted = PermittedNames.FromOptions(options);
        if (permitted.IsEmpty)
        {
            return;
        }

        foreach (var san in options.SubjectAlternativeNames)
        {
            if (!SubjectAlternativeNames.TryParse(san, out var parsed))
            {
                continue;
            }

            var inside = parsed.Ip is { } ip ? permitted.Permits(ip) : permitted.Permits(parsed.Dns!);
            if (!inside)
            {
                errors.Add($"SC-13: Tls:SubjectAlternativeNames contiene '{san}', fuori dai vincoli della CA (Tls:PermittedSubnets, Tls:PermittedDnsNames; D-32)");
            }
        }
    }
}

/// <summary>Insieme normalizzato di SAN: indirizzi IP e nomi DNS (senza distinzione di maiuscole).</summary>
public sealed record SubjectAlternativeNames(IReadOnlySet<IPAddress> IpAddresses, IReadOnlySet<string> DnsNames)
{
    /// <summary>Una voce e' un IP (v4 o v6) oppure un nome DNS valido.</summary>
    public static bool TryParse(string? value, out (IPAddress? Ip, string? Dns) parsed)
    {
        parsed = default;
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        if (IPAddress.TryParse(trimmed, out var ip))
        {
            parsed = (ip, null);
            return true;
        }

        if (Uri.CheckHostName(trimmed) == UriHostNameType.Dns)
        {
            parsed = (null, trimmed.ToLowerInvariant());
            return true;
        }

        return false;
    }

    /// <summary>Dalla configurazione; le voci non valide sono gia' state rifiutate da <see cref="TlsOptionsValidator"/>.</summary>
    public static SubjectAlternativeNames FromConfiguration(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var ips = new HashSet<IPAddress>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in values)
        {
            if (!TryParse(value, out var parsed))
            {
                throw new ArgumentException($"Voce SAN non valida: '{value}'", nameof(values));
            }

            if (parsed.Ip is { } ip)
            {
                ips.Add(ip);
            }
            else
            {
                names.Add(parsed.Dns!);
            }
        }

        return new SubjectAlternativeNames(ips, names);
    }

    /// <summary>Stessi IP e stessi nomi, in qualunque ordine.</summary>
    public bool SetEquals(SubjectAlternativeNames other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return IpAddresses.SetEquals(other.IpAddresses)
            && DnsNames.Count == other.DnsNames.Count
            && DnsNames.All(n => other.DnsNames.Contains(n, StringComparer.OrdinalIgnoreCase));
    }
}
