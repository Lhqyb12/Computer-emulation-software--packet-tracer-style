using NetSim.Core.Networking;    // MacAddress, IPv4Address
using NetSim.Core.Simulation;    // EthernetFrame, Ipv4Packet, UdpDatagram, ArpPacket, IcmpEchoMessage, PacketKind, PacketKinds
using NetSim.Core.Tcp;           // TcpSegment, TcpFlags

namespace NetSim.Core.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 26: the tests of PacketKinds.Of - the kind of message a frame carries, which picks its envelope's color and its
// filter box in the simulation mode.
public class PacketKindTests
{
    // Two made-up addresses - every frame of these tests goes from A to B
    private static readonly MacAddress MacA = MacAddress.Parse("00:00:00:00:00:0A");
    private static readonly MacAddress MacB = MacAddress.Parse("00:00:00:00:00:0B");
    private static readonly IPv4Address IpA = IPv4Address.Parse("10.0.0.1");
    private static readonly IPv4Address IpB = IPv4Address.Parse("10.0.0.2");

    // A UDP content that is not DHCP / DNS / RIP - only its ports say what it is
    private sealed class AnyUdpContent : UdpPayload
    {
        public override string ProtocolName => "Test";   // its name
        public override string Describe() => "test";      // its one line
    }

    // Purpose:       Builds a frame that carries an IP packet with this content.
    // Precondition:  receives payload - the content of the IP packet.
    // Postcondition: returns the frame A -> B.
    private static EthernetFrame Ip(IpPayload payload) => new(MacA, MacB, new Ipv4Packet(IpA, IpB, 64, payload));

    // Purpose:       Builds a frame that carries a UDP datagram between these ports.
    // Precondition:  receives sourcePort, destinationPort.
    // Postcondition: returns the frame A -> B.
    private static EthernetFrame Udp(ushort sourcePort, ushort destinationPort) =>
        Ip(new UdpDatagram(sourcePort, destinationPort, new AnyUdpContent()));

    [Fact]
    public void An_arp_request_is_arp()
    {
        var frame = new EthernetFrame(MacA, MacAddress.Broadcast, ArpPacket.CreateRequest(MacA, IpA, IpB));

        Assert.Equal(PacketKind.Arp, PacketKinds.Of(frame));
    }

    [Fact]
    public void A_ping_is_icmp()
    {
        Assert.Equal(PacketKind.Icmp, PacketKinds.Of(Ip(IcmpEchoMessage.CreateRequest(1, 1))));
    }

    // "Theory" = the same test with several values; every "InlineData" is one run
    [Theory]
    [InlineData((ushort)68, (ushort)67, PacketKind.Dhcp)]      // a PC asks the DHCP server
    [InlineData((ushort)67, (ushort)68, PacketKind.Dhcp)]      // the server answers
    [InlineData((ushort)49152, (ushort)53, PacketKind.Dns)]    // a question to the DNS server
    [InlineData((ushort)53, (ushort)49152, PacketKind.Dns)]    // its answer
    [InlineData((ushort)520, (ushort)520, PacketKind.Rip)]     // a RIP update between routers
    [InlineData((ushort)5000, (ushort)9999, PacketKind.Other)] // no port we know
    public void A_udp_datagram_is_named_by_its_ports(ushort sourcePort, ushort destinationPort, PacketKind expected)
    {
        Assert.Equal(expected, PacketKinds.Of(Udp(sourcePort, destinationPort)));
    }

    [Fact]
    public void A_tcp_segment_without_data_is_tcp_and_with_data_is_http()
    {
        var handshake = Ip(new TcpSegment(49152, 80, 0, 0, TcpFlags.Syn));
        var page = Ip(new TcpSegment(80, 49152, 1, 1, TcpFlags.Ack, "<h1>Hello</h1>"));

        Assert.Equal(PacketKind.Tcp, PacketKinds.Of(handshake));   // SYN - only opening the connection
        Assert.Equal(PacketKind.Http, PacketKinds.Of(page));       // it carries part of a web page
    }

    [Fact]
    public void A_test_message_is_other()
    {
        Assert.Equal(PacketKind.Other, PacketKinds.Of(new EthernetFrame(MacA, MacB, new TestPayload("PC1"))));
    }

    [Fact]
    public void Every_kind_has_a_label()
    {
        // "All" = every kind; none of them has an empty name in the event table
        Assert.All(PacketKinds.All, kind => Assert.False(string.IsNullOrWhiteSpace(kind.Label())));
    }
}
