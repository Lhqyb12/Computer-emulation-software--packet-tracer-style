using NetSim.Core.Routing;   // OspfMessage
using NetSim.Core.Tcp;       // TcpSegment

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 26: what KIND of message a frame carries - for the event table of the simulation mode (its filter boxes) and for
// the color of the envelope that moves on the cable. One kind per protocol the simulator speaks.
// "enum" = a fixed list of named choices
public enum PacketKind
{
    Arp,     // "who has this IP address?" (step 19)
    Icmp,    // ping and its error messages (step 20)
    Dhcp,    // getting an address by itself (step 23) - UDP 67 / 68
    Dns,     // a name -> an address (step 24) - UDP 53
    Rip,     // a RIP update (step 25.2) - UDP 520
    Tcp,     // a TCP segment with no data: SYN, ACK, FIN, RST (step 25)
    Http,    // a TCP segment WITH data - a web request or a piece of a page (step 25)
    Ospf,    // an OSPF Hello or Update (steps 25.5-25.6) - IP protocol 89
    Other,   // anything else (the test message of step 17, another UDP port)
}

// Step 26: works out the kind of a frame, and the short name of each kind.
// "static class" = only shared methods, nobody builds one
public static class PacketKinds
{
    // Every kind, in the order the filter boxes are shown
    public static IReadOnlyList<PacketKind> All { get; } = Enum.GetValues<PacketKind>();

    // Purpose:       Works out what kind of message a frame carries, by looking inside it layer by layer.
    // Precondition:  receives frame (not null).
    // Postcondition: returns its kind - Other when it is none of the known ones.
    public static PacketKind Of(EthernetFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);   // null is not allowed

        // "switch" on the CONTENT: the first pattern that fits wins. "{ Payload: X x }" = its content is an X - keep it in x
        return frame.Payload switch
        {
            ArpPacket => PacketKind.Arp,
            Ipv4Packet { Payload: IcmpEchoMessage or IcmpErrorMessage } => PacketKind.Icmp,
            Ipv4Packet { Payload: OspfMessage } => PacketKind.Ospf,
            Ipv4Packet { Payload: TcpSegment segment } => segment.Data.Length > 0 ? PacketKind.Http : PacketKind.Tcp,
            Ipv4Packet { Payload: UdpDatagram datagram } => OfUdp(datagram),
            _ => PacketKind.Other,   // "_" = anything else
        };
    }

    // Purpose:       Works out the kind of a UDP datagram by its port numbers (the port says which program it is for).
    // Precondition:  receives datagram.
    // Postcondition: returns Dhcp, Dns, Rip, or Other.
    private static PacketKind OfUdp(UdpDatagram datagram)
    {
        // A small helper inside this method: is one of these ports on EITHER side? (an answer comes FROM the server's
        // port). "params" = the ports are written one after the other, e.g. Uses(67, 68)
        bool Uses(params ushort[] ports) => ports.Contains(datagram.SourcePort) || ports.Contains(datagram.DestinationPort);

        if (Uses(UdpPorts.DhcpServer, UdpPorts.DhcpClient))
            return PacketKind.Dhcp;
        if (Uses(UdpPorts.Dns))
            return PacketKind.Dns;
        if (Uses(UdpPorts.Rip))
            return PacketKind.Rip;

        return PacketKind.Other;
    }

    // Purpose:       The short name of a kind, for the event table and the filter boxes.
    // Precondition:  receives kind. "this PacketKind" = an extension method: it is called as kind.Label().
    // Postcondition: returns e.g. "ARP", "ICMP", "HTTP". Throws ArgumentOutOfRangeException for an unknown kind.
    public static string Label(this PacketKind kind) => kind switch
    {
        PacketKind.Arp => "ARP",
        PacketKind.Icmp => "ICMP",
        PacketKind.Dhcp => "DHCP",
        PacketKind.Dns => "DNS",
        PacketKind.Rip => "RIP",
        PacketKind.Tcp => "TCP",
        PacketKind.Http => "HTTP",
        PacketKind.Ospf => "OSPF",
        PacketKind.Other => "Other",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
