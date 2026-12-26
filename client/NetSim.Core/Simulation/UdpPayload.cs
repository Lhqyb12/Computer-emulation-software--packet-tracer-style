namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 23: the CONTENT of a UDP datagram - what a program sends to another program (today: a DHCP message; step 25 adds
// more). One more level of "envelope inside envelope": frame -> IP packet -> UDP datagram -> this.
// "abstract" = nobody builds a plain UdpPayload - only its kinds (DhcpMessage, ...)
public abstract class UdpPayload
{
    // The protocol's short name, e.g. "DHCP" - for the status line and the list of frames (step 27)
    public abstract string ProtocolName { get; }

    // Purpose:       Says in one line what this content is.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "DHCP Discover from 00:AA:BB:CC:DD:EE".
    public abstract string Describe();

    // Purpose:       Step 27 - the layer of this content for the packet inspector (the program's own message).
    // Precondition:  receives nothing.
    // Postcondition: returns the layer. "virtual" = DHCP, DNS and RIP each write their own.
    public virtual PacketLayer InspectLayer() =>
        new(7, ProtocolName, [new PacketField("Content", Describe())]);
}
