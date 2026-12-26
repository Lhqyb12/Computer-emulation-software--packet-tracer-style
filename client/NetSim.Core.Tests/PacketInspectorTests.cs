using NetSim.Core.Dhcp;          // DhcpMessage
using NetSim.Core.Dns;           // DnsMessage
using NetSim.Core.Networking;    // MacAddress, IPv4Address, SubnetMask
using NetSim.Core.Routing;       // RipMessage, RipRow, NetworkPrefix, OspfHello
using NetSim.Core.Simulation;    // EthernetFrame, Ipv4Packet, UdpDatagram, ArpPacket, IcmpEchoMessage, PacketInspector
using NetSim.Core.Tcp;           // TcpSegment, TcpFlags

namespace NetSim.Core.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 27: the tests of the packet inspector - every kind of message opens into the right layers, in the right order,
// with the right values.
public class PacketInspectorTests
{
    // Made-up addresses - every frame of these tests goes from A to B
    private static readonly MacAddress MacA = MacAddress.Parse("00:00:00:00:00:0A");
    private static readonly MacAddress MacB = MacAddress.Parse("00:00:00:00:00:0B");
    private static readonly IPv4Address IpA = IPv4Address.Parse("10.0.0.1");
    private static readonly IPv4Address IpB = IPv4Address.Parse("10.0.0.2");

    // Purpose:       Builds a frame A -> B that carries an IP packet with this content.
    // Precondition:  receives payload; ttl - the packet's TTL.
    // Postcondition: returns the frame.
    private static EthernetFrame Ip(IpPayload payload, int ttl = 128) => new(MacA, MacB, new Ipv4Packet(IpA, IpB, ttl, payload));

    // Purpose:       The value of a field in a layer (the test fails when there is no such field).
    // Precondition:  receives layer; name - the field's name.
    // Postcondition: returns its value.
    private static string Field(PacketLayer layer, string name) => Assert.Single(layer.Fields, f => f.Name == name).Value;

    [Fact]
    public void A_ping_opens_into_ethernet_ip_and_icmp()
    {
        var layers = PacketInspector.Inspect(Ip(IcmpEchoMessage.CreateRequest(7, 2), ttl: 127));

        // Three envelopes, from the outside in
        Assert.Equal(["Ethernet II", "IPv4", "ICMP"], layers.Select(l => l.Name));
        Assert.Equal([2, 3, 3], layers.Select(l => l.Level));

        Assert.Equal(MacB.ToString(), Field(layers[0], "Destination MAC"));
        Assert.Equal("0x0800 (IPv4)", Field(layers[0], "EtherType"));
        Assert.Equal("10.0.0.1", Field(layers[1], "Source IP"));
        Assert.StartsWith("127 ", Field(layers[1], "TTL"));
        Assert.Equal("1 (ICMP)", Field(layers[1], "Protocol"));
        Assert.StartsWith("8 (Echo Request", Field(layers[2], "Type"));
        Assert.StartsWith("2 ", Field(layers[2], "Sequence number"));
    }

    [Fact]
    public void An_arp_request_is_one_layer_inside_ethernet_and_says_the_target_mac_is_the_question()
    {
        var frame = new EthernetFrame(MacA, MacAddress.Broadcast, ArpPacket.CreateRequest(MacA, IpA, IpB));

        var layers = PacketInspector.Inspect(frame);

        Assert.Equal(["Ethernet II", "ARP"], layers.Select(l => l.Name));
        Assert.Contains("broadcast", Field(layers[0], "Destination MAC"));   // to everyone
        Assert.Equal("0x0806 (ARP)", Field(layers[0], "EtherType"));
        Assert.StartsWith("1 (Request", Field(layers[1], "Operation"));
        Assert.Contains("not known yet", Field(layers[1], "Target MAC"));
        Assert.Equal("10.0.0.2", Field(layers[1], "Target IP"));
    }

    [Fact]
    public void A_dns_query_opens_into_four_layers_with_the_ports_named()
    {
        var query = DnsMessage.Query(42, "web.school");
        var layers = PacketInspector.Inspect(Ip(new UdpDatagram(UdpPorts.DnsClient, UdpPorts.Dns, query)));

        Assert.Equal(["Ethernet II", "IPv4", "UDP", "DNS"], layers.Select(l => l.Name));
        Assert.Equal("17 (UDP)", Field(layers[1], "Protocol"));
        Assert.Equal("53 (DNS)", Field(layers[2], "Destination port"));
        Assert.Equal("49152 (DNS client)", Field(layers[2], "Source port"));
        Assert.Equal("Query (a question)", Field(layers[3], "Kind"));
        Assert.Equal("web.school", Field(layers[3], "Name"));
        Assert.DoesNotContain(layers[3].Fields, f => f.Name == "Address");   // a question has no answer yet
    }

    [Fact]
    public void A_dns_answer_shows_the_address_and_how_long_to_remember_it()
    {
        var answer = DnsMessage.Answer(DnsMessage.Query(42, "web.school"), IpB, TimeSpan.FromMinutes(5));
        var layers = PacketInspector.Inspect(Ip(new UdpDatagram(UdpPorts.Dns, UdpPorts.DnsClient, answer)));

        Assert.Equal("10.0.0.2", Field(layers[3], "Address"));
        Assert.Equal("5 minute(s)", Field(layers[3], "Remember for"));
    }

    [Fact]
    public void A_dhcp_discover_shows_only_what_it_carries_and_an_offer_shows_the_addresses()
    {
        var discover = DhcpMessage.Discover(99, MacA);
        var offer = DhcpMessage.Offer(discover, IpA, IpB, SubnetMask.FromPrefixLength(24), IpB, null, TimeSpan.FromDays(1));

        var discoverLayer = PacketInspector.Inspect(Ip(new UdpDatagram(UdpPorts.DhcpClient, UdpPorts.DhcpServer, discover)))[3];
        var offerLayer = PacketInspector.Inspect(Ip(new UdpDatagram(UdpPorts.DhcpServer, UdpPorts.DhcpClient, offer)))[3];

        // A Discover: the type, the number and the client - no addresses at all
        Assert.Equal(["Message type", "Transaction ID", "Client MAC"], discoverLayer.Fields.Select(f => f.Name));

        // An Offer: the address, the mask, the gateway and the lease (no DNS server in this pool - so no DNS line)
        Assert.Equal("10.0.0.1", Field(offerLayer, "Your address"));
        Assert.Equal("255.255.255.0", Field(offerLayer, "Subnet mask"));
        Assert.Equal("10.0.0.2", Field(offerLayer, "Default gateway"));
        Assert.Equal("1 day(s)", Field(offerLayer, "Lease time"));
        Assert.DoesNotContain(offerLayer.Fields, f => f.Name == "DNS server");
    }

    [Fact]
    public void A_tcp_syn_has_no_http_layer_and_a_segment_with_data_has_one()
    {
        var syn = PacketInspector.Inspect(Ip(new TcpSegment(50001, 80, 4100, 0, TcpFlags.Syn)));
        var page = PacketInspector.Inspect(Ip(new TcpSegment(80, 50001, 9001, 4101, TcpFlags.Ack, "<h1>Hi</h1>")));

        Assert.Equal(["Ethernet II", "IPv4", "TCP"], syn.Select(l => l.Name));
        Assert.Equal("SYN", Field(syn[2], "Flags"));
        Assert.Equal("0 (no ACK yet)", Field(syn[2], "Acknowledgment number"));
        Assert.Equal("80 (HTTP - web server)", Field(syn[2], "Destination port"));
        Assert.Equal("50001 (temporary - the client's side)", Field(syn[2], "Source port"));

        Assert.Equal(["Ethernet II", "IPv4", "TCP", "HTTP"], page.Select(l => l.Name));
        Assert.StartsWith("4101 ", Field(page[2], "Acknowledgment number"));
        Assert.Equal("<h1>Hi</h1>", Field(page[3], "Data"));
    }

    [Fact]
    public void A_rip_update_lists_every_network_and_marks_16_as_unreachable()
    {
        var mask = SubnetMask.FromPrefixLength(24);
        var rip = new RipMessage([
            new RipRow(new NetworkPrefix(IPv4Address.Parse("10.0.1.0"), mask), 2),
            new RipRow(new NetworkPrefix(IPv4Address.Parse("10.0.9.0"), mask), 16),
        ]);

        var layer = PacketInspector.Inspect(Ip(new UdpDatagram(UdpPorts.Rip, UdpPorts.Rip, rip)))[3];

        Assert.Equal("RIP", layer.Name);
        Assert.StartsWith("metric 2", Field(layer, "10.0.1.0/24"));
        Assert.Equal("metric 16 (unreachable)", Field(layer, "10.0.9.0/24"));
    }

    [Fact]
    public void An_ospf_hello_sits_straight_on_ip_with_protocol_89()
    {
        var hello = new OspfHello(IPv4Address.Parse("1.1.1.1"), [IPv4Address.Parse("2.2.2.2")]);

        var layers = PacketInspector.Inspect(Ip(hello));

        Assert.Equal(["Ethernet II", "IPv4", "OSPF Hello"], layers.Select(l => l.Name));   // no UDP, no port
        Assert.Equal("89 (OSPF)", Field(layers[1], "Protocol"));
        Assert.Equal("2.2.2.2", Field(layers[2], "Neighbors it hears"));
    }

    [Fact]
    public void A_vlan_tag_is_shown_in_the_ethernet_layer()
    {
        var frame = new EthernetFrame(MacA, MacB, new TestPayload("PC1")).WithVlanTag(10);

        var layers = PacketInspector.Inspect(frame);

        Assert.Equal("10", Field(layers[0], "VLAN tag (802.1Q)"));
        Assert.Equal("PC1", Field(layers[1], "Sent by"));
        Assert.Equal("Layer 2: Ethernet II", layers[0].Title);
    }
}
