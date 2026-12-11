using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Underdome.Server.Wake;

namespace Underdome.Server.Tests.Wake;

// Req: WL-01 - magic packet di 102 byte (6 x 0xFF + 16 x MAC) e rifiuto di MAC non validi (piano 014, criterio 1).
public sealed class MagicPacketTests
{
    [Fact]
    [Trait("Req", "WL-01")]
    public void Build_ValidUnicastMac_Returns102BytesWithExpectedLayout()
    {
        var mac = PhysicalAddress.Parse("AA-BB-CC-DD-EE-FF");

        var packet = MagicPacket.Build(mac);

        Assert.Equal(102, packet.Length);
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal(0xFF, packet[i]);
        }

        var expectedMac = new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF };
        for (var rep = 0; rep < 16; rep++)
        {
            var slice = packet.AsSpan(6 + (rep * 6), 6);
            Assert.True(slice.SequenceEqual(expectedMac), $"Ripetizione {rep} non corrispondente.");
        }
    }

    [Fact]
    [Trait("Req", "WL-01")]
    public void Build_FiveByteMac_ThrowsArgumentException()
    {
        var shortMac = new PhysicalAddress([0xAA, 0xBB, 0xCC, 0xDD, 0xEE]);

        Assert.Throws<ArgumentException>(() => MagicPacket.Build(shortMac));
    }

    [Fact]
    [Trait("Req", "WL-01")]
    public void Build_AllZeroMac_ThrowsArgumentException()
    {
        var zeroMac = PhysicalAddress.Parse("00-00-00-00-00-00");

        Assert.Throws<ArgumentException>(() => MagicPacket.Build(zeroMac));
    }

    [Theory]
    [Trait("Req", "WL-01")]
    [InlineData("01-00-5E-00-00-01")]
    [InlineData("FF-FF-FF-FF-FF-FF")]
    public void Build_MulticastOrBroadcastMac_ThrowsArgumentException(string macText)
    {
        var multicastMac = PhysicalAddress.Parse(macText);

        Assert.Throws<ArgumentException>(() => MagicPacket.Build(multicastMac));
    }

    [Fact]
    [Trait("Req", "WL-01")]
    public async Task UdpWakePacketSender_LoopbackEphemeralPort_DeliversExactPacketWithoutBroadcast()
    {
        // Par. 8: test opzionale su 127.0.0.1 con porta effimera (nessun broadcast sulla LAN).
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port;
        var packet = MagicPacket.Build(PhysicalAddress.Parse("AA-BB-CC-DD-EE-01"));
        var sender = new UdpWakePacketSender();

        var receiveTask = receiver.ReceiveAsync(TestContext.Current.CancellationToken);
        await sender.SendAsync(packet, new IPEndPoint(IPAddress.Loopback, port), TestContext.Current.CancellationToken);

        var received = await receiveTask;
        Assert.Equal(packet, received.Buffer);
    }
}
