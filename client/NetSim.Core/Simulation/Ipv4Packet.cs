using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Networking;          // IPv4Address

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 20: an IP packet - the "letter" inside the frame (the "envelope").
// The frame carries MAC addresses and only travels inside one network; the packet carries IP addresses and travels all
// the way to the final destination. Its IP addresses NEVER change on the way - a router (step 21) puts the same packet
// into a new frame, and only takes 1 off its TTL.
// 🧩 It is one more kind of FramePayload (like the test message and ARP) - the engine and the switch pass it on without
// looking inside. And it has content of its own: an IpPayload (today: an ICMP echo message).
// "sealed" = no other class can be built on this one. It can't change after it is made (only "get")
public sealed class Ipv4Packet : FramePayload
{
    // The highest TTL a packet may carry - the field in a real packet is one byte (0-255)
    public const int MaxTtl = 255;

    // Purpose:       Builds an IP packet.
    // Precondition:  receives source - the sender's IP address (0.0.0.0 only to 255.255.255.255 - step 23); destination - the final destination's IP
    //                address; ttl - how many routers it may still pass (1 to 255); payload - the content (not null).
    // Postcondition: returns nothing (a constructor). Throws DomainException when the source is 0.0.0.0 to a single device, or the TTL is out
    //                of range.
    public Ipv4Packet(IPv4Address source, IPv4Address destination, int ttl, IpPayload payload)
    {
        // A packet must say who sent it, so the answer can come back. Step 23: except a device that has NO address yet
        // (a DHCP client) - it may send from 0.0.0.0, but only to everyone in its network (255.255.255.255)
        if (source.IsUnspecified && !destination.IsLimitedBroadcast)
            throw new DomainException("An IP packet must have the sender's IP address, not 0.0.0.0 (only a broadcast to 255.255.255.255 may come from 0.0.0.0).");

        // 0 = it would be thrown away at once; above 255 does not fit in the field
        if (ttl < 1 || ttl > MaxTtl)
            throw new DomainException($"The TTL of an IP packet must be from 1 to {MaxTtl}.");

        ArgumentNullException.ThrowIfNull(payload);   // null is not allowed

        Source = source;
        Destination = destination;
        Ttl = ttl;
        Payload = payload;
    }

    // Who sent the letter - and where the answer goes
    public IPv4Address Source { get; }

    // The FINAL destination - not the next device on the way (that is only on the envelope)
    public IPv4Address Destination { get; }

    // "Time To Live": every router takes 1 off; at 0 the packet is thrown away - so a packet can never go round forever
    public int Ttl { get; }

    // What is written inside the letter
    public IpPayload Payload { get; }

    // The official EtherType of IPv4 (0x0800) - written in the frame, so a device knows an IP packet is inside
    // Purpose:       Step 21 - the same packet with another TTL (a router takes 1 off before passing it on). The packet
    //                itself never changes - a NEW one is made.
    // Precondition:  receives ttl - the new TTL (1 to 255).
    // Postcondition: returns the new packet (same addresses and content). Throws DomainException when ttl is out of range.
    public Ipv4Packet WithTtl(int ttl) => new(Source, Destination, ttl, Payload);

    public override EtherType EtherType => EtherType.IPv4;

    // The name of what is inside, e.g. "ICMP" - more useful in a list of frames than just "IPv4"
    public override string Protocol => Payload.ProtocolName;

    // Purpose:       Says in one line what this packet is (for the status line).
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "ICMP echo request (ping) seq=1, 192.168.1.10 -> 192.168.1.20".
    public override string Describe() => $"{Payload.Describe()}, {Source} -> {Destination}";

    // Purpose:       Step 27 - the IP layer for the packet inspector, and then the layers of its content.
    // Precondition:  receives nothing.
    // Postcondition: returns the IPv4 layer first; the content (ICMP, UDP, TCP, OSPF) adds its own after it.
    public override IReadOnlyList<PacketLayer> InspectLayers() =>
    [
        new PacketLayer(3, "IPv4", [
            new("Source IP", Source.ToString()),
            new("Destination IP", Destination.ToString()),
            new("TTL", $"{PacketInspector.Number(Ttl)} (every router takes 1 off; at 0 the packet is thrown away)"),
            new("Protocol", $"{PacketInspector.Number((byte)Payload.Protocol)} ({Payload.Protocol.ToString().ToUpperInvariant()})"),
        ]),
        .. Payload.InspectLayers(),   // ".." = and then every layer of the content (polymorphism - each kind writes its own)
    ];
}
