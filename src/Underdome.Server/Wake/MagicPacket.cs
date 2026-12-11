using System.Net.NetworkInformation;

namespace Underdome.Server.Wake;

/// <summary>Costruzione del magic packet Wake-on-LAN (piano 014, par. 5.1): 6 × <c>0xFF</c> seguiti da
/// 16 ripetizioni dell'indirizzo MAC unicast a 6 byte (102 byte totali).</summary>
// Req: WL-01
public static class MagicPacket
{
    public const int HeaderLength = 6;
    public const int MacLength = 6;
    public const int MacRepetitions = 16;
    public const int PacketLength = HeaderLength + (MacLength * MacRepetitions);

    /// <summary>Costruisce il magic packet per <paramref name="mac"/>. Rifiuta MAC di lunghezza diversa da 6,
    /// tutto zero o multicast/broadcast (<c>(bytes[0] &amp; 0x01) != 0</c>).</summary>
    public static byte[] Build(PhysicalAddress mac)
    {
        ArgumentNullException.ThrowIfNull(mac);
        var bytes = mac.GetAddressBytes();
        if (bytes.Length != MacLength)
        {
            throw new ArgumentException($"L'indirizzo MAC deve essere di {MacLength} byte (ricevuti {bytes.Length}).", nameof(mac));
        }

        var allZero = true;
        foreach (var b in bytes)
        {
            if (b != 0)
            {
                allZero = false;
                break;
            }
        }

        if (allZero)
        {
            throw new ArgumentException("L'indirizzo MAC non puo' essere tutto zero.", nameof(mac));
        }

        if ((bytes[0] & 0x01) != 0)
        {
            throw new ArgumentException("L'indirizzo MAC non puo' essere multicast o broadcast.", nameof(mac));
        }

        var packet = new byte[PacketLength];
        packet.AsSpan(0, HeaderLength).Fill(0xFF);
        for (var i = 0; i < MacRepetitions; i++)
        {
            bytes.CopyTo(packet, HeaderLength + (i * MacLength));
        }

        return packet;
    }

    /// <summary>Formatta un MAC a 6 byte come <c>AA-BB-CC-DD-EE-FF</c>.</summary>
    public static string Format(PhysicalAddress mac)
    {
        ArgumentNullException.ThrowIfNull(mac);
        var bytes = mac.GetAddressBytes();
        if (bytes.Length != MacLength)
        {
            throw new ArgumentException($"L'indirizzo MAC deve essere di {MacLength} byte.", nameof(mac));
        }

        return string.Join('-', bytes.Select(static b => b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
    }
}
