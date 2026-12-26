namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 23: a UDP datagram - the content of an IP packet when one PROGRAM sends a short message to another program.
// The IP address says which DEVICE; the PORT says which program on it: e.g. port 67 = the DHCP server, 68 = the DHCP
// client (like a building's street address, and the flat number inside it).
// This is the small version DHCP needs; step 25 builds the rest of UDP (and TCP) on it.
// ": IpPayload" = it IS content of an IP packet. "sealed" = no other class can be built on this one.
// It can't change after it is made (only "get")
public sealed class UdpDatagram : IpPayload
{
    // Purpose:       Builds a datagram.
    // Precondition:  receives sourcePort - the sending program's port; destinationPort - the receiving program's port;
    //                payload - the content (not null).
    // Postcondition: returns nothing (a constructor).
    public UdpDatagram(ushort sourcePort, ushort destinationPort, UdpPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);   // null is not allowed
        SourcePort = sourcePort;
        DestinationPort = destinationPort;
        Payload = payload;
    }

    // Which program sent it, and which program it is for. "ushort" = 0 to 65,535 (2 bytes, like in a real header)
    public ushort SourcePort { get; }
    public ushort DestinationPort { get; }

    // What the program sent
    public UdpPayload Payload { get; }

    // The official protocol number of UDP (17)
    public override IpProtocol Protocol => IpProtocol.Udp;

    // The name of what is inside, e.g. "DHCP" - more useful in a list of frames than just "UDP"
    public override string ProtocolName => Payload.ProtocolName;

    // Purpose:       Says in one line what this datagram is.
    // Precondition:  receives nothing.
    // Postcondition: returns the content's line and the ports, e.g. "DHCP Discover from 00:AA:... (UDP 68 -> 67)".
    public override string Describe() => $"{Payload.Describe()} (UDP {SourcePort} -> {DestinationPort})";

    // Purpose:       Step 27 - the UDP layer for the packet inspector, and then the program's message.
    // Precondition:  receives nothing.
    // Postcondition: returns the UDP layer (the two ports) and the layer of its content (DHCP, DNS, RIP).
    public override IReadOnlyList<PacketLayer> InspectLayers() =>
    [
        new PacketLayer(4, "UDP", [
            new("Source port", PacketInspector.PortName(SourcePort)),
            new("Destination port", PacketInspector.PortName(DestinationPort)),
        ]),
        Payload.InspectLayer(),   // the content describes itself (polymorphism)
    ];
}
