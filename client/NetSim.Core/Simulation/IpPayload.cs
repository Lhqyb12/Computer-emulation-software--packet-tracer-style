namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 20: the CONTENT of an IP packet - what is written inside the "letter". The packet only knows that it carries
// "some content"; each kind of content describes itself.
// 🧩 The same idea as FramePayload (step 17) one level deeper: today the only kind is an ICMP message (ping); TCP and
// UDP (step 25) will be more kinds - and the packet, the IP code and the engine will not change.
// "abstract" = nobody builds a plain IpPayload - only its kinds (IcmpEchoMessage, ...)
public abstract class IpPayload
{
    // Which protocol this content is - written in the packet, so the receiver knows how to read it
    public abstract IpProtocol Protocol { get; }

    // The protocol's short name, e.g. "ICMP" - for the status line and the list of frames (step 27)
    public abstract string ProtocolName { get; }

    // Purpose:       Says in one line what this content is.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "ICMP echo request (ping) seq=1".
    public abstract string Describe();

    // Purpose:       Step 27 - every layer of this content for the packet inspector (the IP layer itself is written by
    //                Ipv4Packet, which then asks its content for the rest).
    // Precondition:  receives nothing.
    // Postcondition: returns at least one layer. 🧩 "virtual" = ICMP, UDP, TCP and OSPF each write their own.
    public virtual IReadOnlyList<PacketLayer> InspectLayers() =>
        [new PacketLayer(4, ProtocolName, [new PacketField("Content", Describe())])];
}
