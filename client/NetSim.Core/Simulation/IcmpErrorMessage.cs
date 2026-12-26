namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 21: an ICMP ERROR message - a router tells the sender of a packet why it could not pass it on:
//   - Destination Unreachable (type 3, code 0 "net unreachable"): its routing table has no line for the destination;
//   - Time Exceeded (type 11, code 0 "TTL exceeded in transit"): the packet's TTL ran out on the way (e.g. a loop).
// Like a real one, it carries (a copy of) the packet that failed - so the sender knows WHICH of its packets it was
// (a ping finds its own identifier and sequence number in it).
// ": IpPayload" = it IS content of an IP packet (sent from the router to the original sender).
// "sealed" = no other class can be built on this one. It can't change after it is made (only "get")
public sealed class IcmpErrorMessage : IpPayload
{
    // Purpose:       Builds an error message. Private - use NetUnreachable or TtlExceeded.
    // Precondition:  receives type, code - the official numbers; originalPacket - the packet that failed (not null).
    // Postcondition: returns nothing (a constructor).
    private IcmpErrorMessage(IcmpType type, byte code, Ipv4Packet originalPacket)
    {
        ArgumentNullException.ThrowIfNull(originalPacket);   // null is not allowed
        Type = type;
        Code = code;
        OriginalPacket = originalPacket;
    }

    // Which error: DestinationUnreachable or TimeExceeded
    public IcmpType Type { get; }

    // The detail of the error - 0 in both kinds used here ("net unreachable" / "TTL exceeded in transit")
    public byte Code { get; }

    // The packet that could not be passed on - a real error message carries its start
    public Ipv4Packet OriginalPacket { get; }

    // Purpose:       Builds "no way to that network" about a packet.
    // Precondition:  receives originalPacket - the packet the router could not route (not null).
    // Postcondition: returns the message (type 3, code 0).
    public static IcmpErrorMessage NetUnreachable(Ipv4Packet originalPacket) =>
        new(IcmpType.DestinationUnreachable, 0, originalPacket);

    // Purpose:       Builds "the TTL ran out on the way" about a packet.
    // Precondition:  receives originalPacket - the packet whose TTL ran out (not null).
    // Postcondition: returns the message (type 11, code 0).
    public static IcmpErrorMessage TtlExceeded(Ipv4Packet originalPacket) =>
        new(IcmpType.TimeExceeded, 0, originalPacket);

    // The official protocol number of ICMP (1) and its name
    public override IpProtocol Protocol => IpProtocol.Icmp;
    public override string ProtocolName => "ICMP";

    // The words Windows' ping writes after "Reply from <router>: " for this error
    public string PingText => Type == IcmpType.TimeExceeded ? "TTL expired in transit." : "Destination net unreachable.";

    // Purpose:       Says in one line what this message is.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "ICMP destination net unreachable (about 10.9.9.9)".
    public override string Describe() => Type == IcmpType.TimeExceeded
        ? $"ICMP TTL expired in transit (about {OriginalPacket.Destination})"
        : $"ICMP destination net unreachable (about {OriginalPacket.Destination})";

    // Purpose:       Step 27 - the ICMP layer of an error message for the packet inspector.
    // Precondition:  receives nothing.
    // Postcondition: returns one layer: what went wrong, and which packet it is about.
    public override IReadOnlyList<PacketLayer> InspectLayers() =>
    [
        new PacketLayer(3, "ICMP", [
            new("Type", Type == IcmpType.TimeExceeded
                ? "11 (Time Exceeded - the TTL ran out on the way)"
                : "3 (Destination Unreachable - no route to that network)"),
            new("Code", PacketInspector.Number(Code)),
            new("About the packet", $"{OriginalPacket.Source} -> {OriginalPacket.Destination} ({OriginalPacket.Payload.ProtocolName})"),
        ]),
    ];
}
