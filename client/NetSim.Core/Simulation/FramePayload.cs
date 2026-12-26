namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 17: the CONTENT of a frame - the base of every kind of message the simulation will carry: the test message now,
// ARP (step 19), IPv4 with ping inside it (step 20), and later DHCP, DNS, TCP and UDP.
// 🧩 "abstract" = there is no "plain payload"; every real kind inherits from this class and fills in the three members
// below in its own way. The engine and the devices only ever talk to "a FramePayload" - so a new kind of message can be
// added later WITHOUT changing the engine (abstraction + inheritance + polymorphism).
public abstract class FramePayload
{
    // Which kind of content this is - written into the frame's EtherType field, so the receiver knows how to read it
    public abstract EtherType EtherType { get; }

    // A short name of the protocol for screens and logs, e.g. "TEST", "ARP", "ICMP"
    public abstract string Protocol { get; }

    // Purpose:       Describes the content in one short line, for the status line, the event table (step 26) and the
    //                message inspector (step 27).
    // Precondition:  receives nothing.
    // Postcondition: returns the line, e.g. "Test message from PC1". Each kind of content writes its own.
    public abstract string Describe();

    // Purpose:       Step 27 - every layer of this content for the packet inspector, from the outside in.
    // Precondition:  receives nothing.
    // Postcondition: returns at least one layer. 🧩 "virtual" = a kind MAY write its own (ARP, IPv4 and the test message
    //                all do); one that does not gets this plain layer with its one-line description.
    public virtual IReadOnlyList<PacketLayer> InspectLayers() =>
        [new PacketLayer(7, Protocol, [new PacketField("Content", Describe())])];
}
