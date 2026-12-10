using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace Underdome.Server.Tls;

/// <summary>
/// Vincoli di nome della CA locale (D-32, correzione 2 della revisione del piano 008): estensione
/// <c>NameConstraints</c> critica con i soli <c>permittedSubtrees</c> (RFC 5280, par. 4.2.1.10), cioe' le
/// subnet della sala e i nomi DNS del tablet. Con la CA installata sul telefono del gestore, chi ne
/// rubasse la chiave potrebbe firmare solo per questi indirizzi, non per qualunque sito.
/// </summary>
/// <remarks>
/// Un nome DNS vincola se stesso e i suoi sottodomini (<c>sala.lan</c> ammette <c>tablet.sala.lan</c>).
/// Fuori da Development servono sia subnet sia nomi DNS: un tipo di nome assente dai vincoli resterebbe
/// libero (RFC 5280). Cambiare i vincoli richiede una nuova CA.
/// </remarks>
// Req: SC-13, D-24, D-32
public sealed class PermittedNames
{
    /// <summary>OID dell'estensione <c>id-ce-nameConstraints</c>.</summary>
    public const string ExtensionOid = "2.5.29.30";

    private static readonly Asn1Tag PermittedSubtreesTag = new(TagClass.ContextSpecific, 0, isConstructed: true);
    private static readonly Asn1Tag DnsNameTag = new(TagClass.ContextSpecific, 2);
    private static readonly Asn1Tag IpAddressTag = new(TagClass.ContextSpecific, 7);

    public PermittedNames(IEnumerable<IPNetwork> subnets, IEnumerable<string> dnsNames)
    {
        ArgumentNullException.ThrowIfNull(subnets);
        ArgumentNullException.ThrowIfNull(dnsNames);
        Subnets = subnets.Distinct().OrderBy(s => s.ToString(), StringComparer.Ordinal).ToList();
        DnsNames = dnsNames.Select(n => n.ToLowerInvariant()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    public IReadOnlyList<IPNetwork> Subnets { get; }

    public IReadOnlyList<string> DnsNames { get; }

    /// <summary>Nessun vincolo: la CA non ha l'estensione (ammesso solo in Development).</summary>
    public bool IsEmpty => Subnets.Count == 0 && DnsNames.Count == 0;

    /// <summary>Una subnet in notazione CIDR (<c>192.168.1.0/24</c>), senza bit dell'host impostati.</summary>
    public static bool TryParseSubnet(string? value, out IPNetwork subnet)
    {
        subnet = default;
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || !trimmed.Contains('/', StringComparison.Ordinal))
        {
            return false;
        }

        // Bit dell'host impostati (192.168.1.10/24) rifiutati: la subnet scritta e' quella firmata nella CA.
        var address = trimmed[..trimmed.IndexOf('/', StringComparison.Ordinal)];
        return IPNetwork.TryParse(trimmed, out subnet)
            && IPAddress.TryParse(address, out var written)
            && written.Equals(subnet.BaseAddress);
    }

    /// <summary>Un nome DNS valido (senza punto iniziale), in minuscolo.</summary>
    public static bool TryParseDnsName(string? value, out string dnsName)
    {
        dnsName = string.Empty;
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || IPAddress.TryParse(trimmed, out _) || Uri.CheckHostName(trimmed) != UriHostNameType.Dns)
        {
            return false;
        }

        dnsName = trimmed.ToLowerInvariant();
        return true;
    }

    /// <summary>Dalla configurazione; le voci non valide sono gia' state rifiutate da <see cref="TlsOptionsValidator"/>.</summary>
    public static PermittedNames FromOptions(TlsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var subnets = new List<IPNetwork>();
        foreach (var value in options.PermittedSubnets)
        {
            subnets.Add(TryParseSubnet(value, out var subnet)
                ? subnet
                : throw new ArgumentException($"Subnet non valida: '{value}'", nameof(options)));
        }

        var names = new List<string>();
        foreach (var value in options.PermittedDnsNames)
        {
            names.Add(TryParseDnsName(value, out var name)
                ? name
                : throw new ArgumentException($"Nome DNS non valido: '{value}'", nameof(options)));
        }

        return new PermittedNames(subnets, names);
    }

    /// <summary>L'indirizzo sta in una delle subnet (stessa famiglia).</summary>
    public bool Permits(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return Subnets.Any(s => s.Contains(address));
    }

    /// <summary>Il nome coincide con un nome dei vincoli o ne e' un sottodominio (RFC 5280).</summary>
    public bool Permits(string dnsName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dnsName);
        var name = dnsName.Trim().TrimEnd('.').ToLowerInvariant();
        return DnsNames.Any(c => name == c || name.EndsWith("." + c, StringComparison.Ordinal));
    }

    /// <summary>Stesse subnet e stessi nomi, in qualunque ordine.</summary>
    public bool SetEquals(PermittedNames other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Subnets.SequenceEqual(other.Subnets) && DnsNames.SequenceEqual(other.DnsNames, StringComparer.Ordinal);
    }

    /// <summary>Estensione critica con i soli <c>permittedSubtrees</c>.</summary>
    public X509Extension ToExtension()
    {
        if (IsEmpty)
        {
            throw new InvalidOperationException("Nessun vincolo da codificare.");
        }

        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence(PermittedSubtreesTag))
            {
                foreach (var subnet in Subnets)
                {
                    using (writer.PushSequence())
                    {
                        writer.WriteOctetString(AddressAndMask(subnet), IpAddressTag);
                    }
                }

                foreach (var name in DnsNames)
                {
                    using (writer.PushSequence())
                    {
                        writer.WriteCharacterString(UniversalTagNumber.IA5String, name, DnsNameTag);
                    }
                }
            }
        }

        return new X509Extension(ExtensionOid, writer.Encode(), critical: true);
    }

    /// <summary>I vincoli di un certificato: vuoti se l'estensione manca. Lancia <see cref="FormatException"/>
    /// se l'estensione non e' critica o contiene qualcosa che questo server non scrive (esclusioni, altri tipi di nome).</summary>
    public static PermittedNames Read(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        var extension = certificate.Extensions[ExtensionOid];
        if (extension is null)
        {
            return new PermittedNames([], []);
        }

        if (!extension.Critical)
        {
            throw new FormatException("estensione NameConstraints non critica");
        }

        var subnets = new List<IPNetwork>();
        var names = new List<string>();
        try
        {
            var outer = new AsnReader(extension.RawData, AsnEncodingRules.DER).ReadSequence();
            var permitted = outer.ReadSequence(PermittedSubtreesTag);
            if (outer.HasData)
            {
                throw new FormatException("NameConstraints con excludedSubtrees");
            }

            while (permitted.HasData)
            {
                var subtree = permitted.ReadSequence();
                var tag = subtree.PeekTag();
                if (tag.HasSameClassAndValue(IpAddressTag))
                {
                    subnets.Add(FromAddressAndMask(subtree.ReadOctetString(IpAddressTag)));
                }
                else if (tag.HasSameClassAndValue(DnsNameTag))
                {
                    names.Add(subtree.ReadCharacterString(UniversalTagNumber.IA5String, DnsNameTag));
                }
                else
                {
                    throw new FormatException("NameConstraints con un tipo di nome non gestito");
                }

                if (subtree.HasData)
                {
                    throw new FormatException("NameConstraints con minimum/maximum");
                }
            }
        }
        catch (AsnContentException ex)
        {
            throw new FormatException("estensione NameConstraints non leggibile", ex);
        }

        return new PermittedNames(subnets, names);
    }

    /// <summary>Per i log e i messaggi (valori pubblici).</summary>
    public override string ToString()
        => IsEmpty
            ? "nessun vincolo"
            : $"subnet [{string.Join(", ", Subnets)}], nomi DNS [{string.Join(", ", DnsNames)}]";

    private static byte[] AddressAndMask(IPNetwork subnet)
    {
        var address = subnet.BaseAddress.GetAddressBytes();
        var mask = new byte[address.Length];
        for (var bit = 0; bit < subnet.PrefixLength; bit++)
        {
            mask[bit / 8] |= (byte)(0x80 >> (bit % 8));
        }

        return [.. address, .. mask];
    }

    private static IPNetwork FromAddressAndMask(byte[] value)
    {
        if (value.Length != 8 && value.Length != 32)
        {
            throw new FormatException("vincolo iPAddress di lunghezza non valida");
        }

        var length = value.Length / 2;
        var address = new IPAddress(value.AsSpan(0, length));
        var mask = value.AsSpan(length);
        var prefix = 0;
        var ended = false;
        for (var bit = 0; bit < length * 8; bit++)
        {
            var set = (mask[bit / 8] & (0x80 >> (bit % 8))) != 0;
            if (set && ended)
            {
                throw new FormatException("maschera del vincolo iPAddress non contigua");
            }

            if (set)
            {
                prefix++;
            }
            else
            {
                ended = true;
            }
        }

        try
        {
            return new IPNetwork(address, prefix);
        }
        catch (ArgumentException ex)
        {
            throw new FormatException("vincolo iPAddress con bit dell'host impostati", ex);
        }
    }
}
