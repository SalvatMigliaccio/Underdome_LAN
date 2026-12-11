using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Server.Tests.Support;
using Underdome.Server.Wake;

namespace Underdome.Server.Tests.Wake;

/// <summary>Mittente WoL finto per i test: non apre socket e non invia mai pacchetti sulla rete vera.</summary>
public sealed class FakeWakePacketSender : IWakePacketSender
{
    private readonly TimeProvider _time;
    private readonly ConcurrentQueue<SentWakePacket> _sent = new();

    public FakeWakePacketSender(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
    }

    public SocketError? FailWith { get; set; }

    public IReadOnlyList<SentWakePacket> Sent => [.. _sent];

    public void Clear()
    {
        while (_sent.TryDequeue(out _))
        {
        }
    }

    public Task SendAsync(ReadOnlyMemory<byte> packet, IPEndPoint target, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (FailWith is { } error)
        {
            throw new SocketException((int)error);
        }

        _sent.Enqueue(new SentWakePacket(packet.ToArray(), target, _time.GetUtcNow()));
        return Task.CompletedTask;
    }
}

public sealed record SentWakePacket(byte[] Packet, IPEndPoint Target, DateTimeOffset SentAt);

/// <summary>Elenco finto delle schede di rete IPv4 attive del server.</summary>
public sealed class FakeNetworkInterfaceProvider : INetworkInterfaceProvider
{
    private readonly IReadOnlyList<NetworkInterfaceSubnet> _subnets;

    public FakeNetworkInterfaceProvider(params NetworkInterfaceSubnet[] subnets)
    {
        _subnets = subnets;
    }

    public IReadOnlyList<NetworkInterfaceSubnet> GetActiveIpv4Subnets() => _subnets;
}

/// <summary>Helper per costruire un <see cref="UnderdomeServerFactory"/> con rete WoL falsificata.</summary>
internal static class WakeTestHost
{
    public static UnderdomeServerFactory Create(
        TimerTimeProvider time,
        FakeWakePacketSender sender,
        INetworkInterfaceProvider? interfaces = null,
        IDictionary<string, string?>? settings = null)
    {
        var merged = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            // Nei test con TimerTimeProvider il ritardo di 100 ms bloccherebbe WakeAsync senza Advance concorrente:
            // predefinito 0, sovrascrivibile dal test dedicato al ritardo.
            ["Wake:RepeatDelayMilliseconds"] = "0",
        };
        if (settings is not null)
        {
            foreach (var (key, value) in settings)
            {
                merged[key] = value;
            }
        }

        var provider = interfaces ?? new FakeNetworkInterfaceProvider(
            new NetworkInterfaceSubnet(IPAddress.Parse("192.168.1.5"), IPAddress.Parse("255.255.255.0")));

        return AgentTestHost.Create(time, merged)
            .WithServices(services =>
            {
                services.AddSingleton<IWakePacketSender>(sender);
                services.AddSingleton<INetworkInterfaceProvider>(provider);
            });
    }
}
