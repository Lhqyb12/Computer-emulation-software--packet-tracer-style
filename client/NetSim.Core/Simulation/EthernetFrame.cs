using NetSim.Core.Common;              // EntityId
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Networking;          // MacAddress

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 17: an Ethernet frame - what really travels on a cable at layer 2 (the "data link" layer). It is an envelope:
//   - Source:      the MAC address of the port that sent it;
//   - Destination: the MAC address of the port it is meant for, or FF:FF:FF:FF:FF:FF = broadcast ("everyone");
//   - EtherType:   what kind of content is inside (taken from the payload);
//   - Payload:     the content itself (a test message, ARP, IPv4...).
// Step 22: on a TRUNK between switches it also carries a VLAN tag (VlanTag).
// A frame never changes after it is built (all its properties are read-only): a switch that passes it on passes on the
// SAME frame, exactly like a real switch does not touch the frames it forwards.
// "sealed" = no other class can be built on this one
public sealed class EthernetFrame
{
    // Purpose:       Builds a frame.
    // Precondition:  receives source - the sending port's MAC address (must be one port: unicast, not broadcast or
    //                multicast); destination - one port's MAC address or the broadcast address; payload - the content.
    // Postcondition: returns nothing (a constructor) - a new frame with a new id.
    //                Throws DomainException when the source is not a unicast address; ArgumentNullException without a payload.
    public EthernetFrame(MacAddress source, MacAddress destination, FramePayload payload)
    {
        // A frame always comes FROM one specific port - a broadcast or group address can't be a sender
        if (!source.IsUnicast || source.IsUnspecified)
        {
            throw new DomainException($"A frame's source must be one port's MAC address, not {source}.");
        }

        // A frame always has content
        ArgumentNullException.ThrowIfNull(payload);

        Id = EntityId.New();          // a new unique id - to follow one frame through the whole network (steps 26-27)
        Source = source;              // who sent it
        Destination = destination;    // who it is for
        Payload = payload;            // what is inside
    }

    // Purpose:       Step 22 - builds a COPY of a frame with another VLAN tag (or none). Private - use WithVlanTag.
    // Precondition:  receives original - the frame copied; vlanTag - the new tag, or null.
    // Postcondition: returns nothing (a constructor) - same id, addresses and content; only the tag differs.
    private EthernetFrame(EthernetFrame original, int? vlanTag)
    {
        Id = original.Id;                     // the SAME id - it is still the same frame on its way
        Source = original.Source;
        Destination = original.Destination;
        Payload = original.Payload;
        VlanTag = vlanTag;
    }

    // The frame's unique id
    public EntityId Id { get; }

    // Step 22: the VLAN tag (802.1Q) - the VLAN number a frame carries while it crosses a TRUNK between switches; null =
    // no tag (always so on an Access port and at a PC: a PC never sees a tag)
    public int? VlanTag { get; }

    // Purpose:       Step 22 - the same frame with a VLAN tag, or without one (a switch tags a frame going out on a trunk,
    //                and takes the tag off when it comes in). The frame itself never changes - a copy is made, with the
    //                SAME id (so the engine still counts the devices it passed - a switch loop is still caught).
    // Precondition:  receives vlanTag - a VLAN number (1 to 4094), or null for no tag.
    // Postcondition: returns this very frame when the tag is already that one; otherwise the copy. Throws DomainException
    //                when the number is not a VLAN.
    public EthernetFrame WithVlanTag(int? vlanTag)
    {
        if (vlanTag == VlanTag)
            return this;   // nothing to change

        if (vlanTag is { } vlan)
            Switching.VlanIds.Check(vlan);

        return new EthernetFrame(this, vlanTag);
    }

    // The MAC address of the port that sent the frame
    public MacAddress Source { get; }

    // The MAC address of the port the frame is meant for, or the broadcast address
    public MacAddress Destination { get; }

    // What kind of content is inside - read from the payload itself, so the two can never disagree
    public EtherType EtherType => Payload.EtherType;

    // The content
    public FramePayload Payload { get; }

    // true when the frame is for everyone (destination FF:FF:FF:FF:FF:FF)
    public bool IsBroadcast => Destination.IsBroadcast;

    // Purpose:       Describes the frame in one line, for logs and tests.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "02:1A:2B:3C:4D:5E -> FF:FF:FF:FF:FF:FF [TEST] Test message from PC1" (step 22: with
    //                " [VLAN 10]" after the addresses while the frame carries a tag).
    public override string ToString() =>
        $"{Source} -> {Destination}{(VlanTag is { } vlan ? $" [VLAN {vlan}]" : "")} [{Payload.Protocol}] {Payload.Describe()}";
}
