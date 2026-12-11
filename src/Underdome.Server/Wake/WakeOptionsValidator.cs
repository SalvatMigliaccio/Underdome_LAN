using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace Underdome.Server.Wake;

/// <summary>Validazione all'avvio della sezione <c>Wake</c> (piano 014, par. 5.1; NF-09, D-30):
/// un valore non valido impedisce l'avvio (<c>OptionsValidationException</c> -> EventId 1002, codice 3).</summary>
// Req: WL-01, WL-02, WL-03, RT-04, NF-09
public sealed class WakeOptionsValidator : IValidateOptions<WakeOptions>
{
    public const int MaxPort = 65535;
    public const int MaxRepeat = 50;
    public const int MaxRepeatDelayMilliseconds = 60_000;
    public const int MaxScheduleCheckSeconds = 3600;
    public const int MaxScheduleGraceMinutes = 1440;
    public const int MaxMonitorIntervalSeconds = 3600;

    public ValidateOptionsResult Validate(string? name, WakeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (options.Port is < 1 or > MaxPort)
        {
            failures.Add($"NF-09: Wake:Port deve essere compreso tra 1 e {MaxPort}.");
        }

        if (options.Repeat is < 1 or > MaxRepeat)
        {
            failures.Add($"NF-09: Wake:Repeat deve essere compreso tra 1 e {MaxRepeat}.");
        }

        if (options.RepeatDelayMilliseconds is < 0 or > MaxRepeatDelayMilliseconds)
        {
            failures.Add($"NF-09: Wake:RepeatDelayMilliseconds deve essere compreso tra 0 e {MaxRepeatDelayMilliseconds}.");
        }

        if (options.ScheduleCheckSeconds is < 1 or > MaxScheduleCheckSeconds)
        {
            failures.Add($"NF-09: Wake:ScheduleCheckSeconds deve essere compreso tra 1 e {MaxScheduleCheckSeconds}.");
        }

        if (options.ScheduleGraceMinutes is < 1 or > MaxScheduleGraceMinutes)
        {
            failures.Add($"NF-09: Wake:ScheduleGraceMinutes deve essere compreso tra 1 e {MaxScheduleGraceMinutes}.");
        }

        if (options.MonitorIntervalSeconds is < 1 or > MaxMonitorIntervalSeconds)
        {
            failures.Add($"NF-09: Wake:MonitorIntervalSeconds deve essere compreso tra 1 e {MaxMonitorIntervalSeconds}.");
        }

        if (options.BroadcastAddresses is not null)
        {
            for (var i = 0; i < options.BroadcastAddresses.Count; i++)
            {
                var raw = options.BroadcastAddresses[i];
                if (!TryParseValidBroadcastIpv4(raw, out _))
                {
                    failures.Add($"NF-09: Wake:BroadcastAddresses[{i}] ('{raw}') non e' un indirizzo IPv4 valido.");
                }
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    internal static bool TryParseValidBroadcastIpv4(string? value, out IPAddress address)
    {
        address = IPAddress.None;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (!IPAddress.TryParse(trimmed, out var parsed)
            || parsed.AddressFamily != AddressFamily.InterNetwork
            || parsed.Equals(IPAddress.Any))
        {
            return false;
        }

        // Richiede notazione puntata completa (es. 192.168.1.255), evitando forme abbreviate ambigue (es. "10.1").
        if (!string.Equals(parsed.ToString(), trimmed, StringComparison.Ordinal))
        {
            return false;
        }

        // RT-04 / SV-04: solo broadcast limitato (255.255.255.255) o sottoreti LAN private/link-local (mai IP pubblici, multicast o loopback).
        if (!IsLanIpv4(parsed))
        {
            return false;
        }

        address = parsed;
        return true;
    }

    private static bool IsLanIpv4(IPAddress address)
    {
        if (address.Equals(IPAddress.Broadcast))
        {
            return true;
        }

        Span<byte> bytes = stackalloc byte[4];
        if (!address.TryWriteBytes(bytes, out var written) || written != 4)
        {
            return false;
        }

        return bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
            || (bytes[0] == 192 && bytes[1] == 168)
            || (bytes[0] == 169 && bytes[1] == 254);
    }
}
