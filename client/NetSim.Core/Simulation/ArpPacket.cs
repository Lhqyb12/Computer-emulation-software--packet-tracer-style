using NetSim.Core.Networking;   // MacAddress, IPv4Address

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 19: an ARP message - what travels inside a frame when a device asks "who has this IP address?", or answers it.
// 🧩 It is one more kind of FramePayload (step 17): the engine and the switch pass it on exactly like the test message,
// without knowing what is inside. Only the devices that speak IP (PCs, laptops, servers, routers) open it.
// Like a real ARP message it carries four addresses: the sender's IP and MAC, and the target's IP and MAC (in a question
// the target's MAC is unknown - that is the whole point - so it is all zeros).
// "sealed" = no other class can be built on this one. It can't change after it is made (only "get"), like the frame
public sealed class ArpPacket : FramePayload
{
    // Purpose:       Builds an ARP message. Private - use CreateRequest or CreateReply, which fill it the right way.
    // Precondition:  receives the operation and the four addresses.
    // Postcondition: returns nothing (a constructor).
    private ArpPacket(ArpOperation operation, MacAddress senderMac, IPv4Address senderIp, MacAddress targetMac, IPv4Address targetIp)
    {
        Operation = operation;
        SenderMac = senderMac;
        SenderIp = senderIp;
        TargetMac = targetMac;
        TargetIp = targetIp;
    }

    // A question (Request) or an answer (Reply)
    public ArpOperation Operation { get; }

    // Who sends this message: its MAC address and its IP address
    public MacAddress SenderMac { get; }
    public IPv4Address SenderIp { get; }

    // Who it is about: in a question - the IP address being asked about (and a MAC of all zeros: unknown);
    // in an answer - the one who asked
    public MacAddress TargetMac { get; }
    public IPv4Address TargetIp { get; }

    // Purpose:       Builds an ARP QUESTION: "who has targetIp? tell senderIp (at senderMac)".
    // Precondition:  receives senderMac, senderIp - the asking port's addresses; targetIp - the address being asked about.
    // Postcondition: returns the message (its TargetMac is all zeros - not known yet).
    public static ArpPacket CreateRequest(MacAddress senderMac, IPv4Address senderIp, IPv4Address targetIp) =>
        new(ArpOperation.Request, senderMac, senderIp, MacAddress.Zero, targetIp);

    // Purpose:       Builds an ARP ANSWER: "senderIp is at senderMac" - sent back to the one who asked.
    // Precondition:  receives senderMac, senderIp - the answering port's addresses; targetMac, targetIp - the asker's.
    // Postcondition: returns the message.
    public static ArpPacket CreateReply(MacAddress senderMac, IPv4Address senderIp, MacAddress targetMac, IPv4Address targetIp) =>
        new(ArpOperation.Reply, senderMac, senderIp, targetMac, targetIp);

    // The official EtherType of ARP (0x0806) - written in the frame, so a device knows an ARP message is inside
    public override EtherType EtherType => EtherType.Arp;

    // The protocol's short name, e.g. for a list of frames (step 27)
    public override string Protocol => "ARP";

    // Purpose:       Says in one line what this message is (for the status line).
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "ARP: who has 192.168.1.20? Tell 192.168.1.10" (a question) or
    //                "ARP: 192.168.1.20 is at 00:AA:BB:CC:DD:EE" (an answer).
    public override string Describe() => Operation == ArpOperation.Request
        ? $"ARP: who has {TargetIp}? Tell {SenderIp}"
        : $"ARP: {SenderIp} is at {SenderMac}";

    // Purpose:       Step 27 - the ARP layer for the packet inspector.
    // Precondition:  receives nothing.
    // Postcondition: returns one layer: question or answer, and the addresses of both sides.
    public override IReadOnlyList<PacketLayer> InspectLayers() =>
    [
        new PacketLayer(2, "ARP", [
            new("Operation", Operation == ArpOperation.Request
                ? "1 (Request - who has this IP address?)"
                : "2 (Reply - that IP address is mine)"),
            new("Sender MAC", SenderMac.ToString()),
            new("Sender IP", SenderIp.ToString()),
            new("Target MAC", Operation == ArpOperation.Request
                ? $"{TargetMac} (not known yet - that is the question)"
                : TargetMac.ToString()),
            new("Target IP", TargetIp.ToString()),
        ]),
    ];
}
