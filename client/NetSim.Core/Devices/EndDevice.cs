using NetSim.Core.Common;       // EntityId
using NetSim.Core.Networking;   // NetworkInterface (step 17)
using NetSim.Core.Simulation;   // EthernetFrame, IFrameContext (step 17)

namespace NetSim.Core.Devices;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// The base of the "end" devices - the ones at the edge of the network that use it (PC, laptop, server),
// as opposed to devices that pass traffic between others (router, switch).
// "abstract" = nobody builds a plain EndDevice; ": NetworkDevice" = it is a network device;
// "IIpDevice" = it sends and receives IP packets - it can ping and answer a ping (step 20) - and so it also finds MAC
// addresses with ARP (IIpDevice is built on IArpDevice, step 19)
public abstract class EndDevice : NetworkDevice, IIpDevice
{
    // Step 20: the TTL every IP packet of an end device starts with - 128, like Windows
    public const int DefaultTtl = 128;

    // Step 20: this device's IP code - and, inside it, its ARP code and ARP table (step 19).
    // 🧩 Composition - the device HAS an IpHandler, which HAS an ArpHandler (the router has the same two)
    public IpHandler Ip { get; } = new(DefaultTtl);

    // Step 19: the ARP code - the one inside the IP code ("=>" = read it from there each time; there is only one)
    public ArpHandler Arp => Ip.Arp;

    // Purpose: Builds a new end device with a new id.
    // Input:   name - the device name; deviceType - Pc, Laptop or Server.
    // Output:  none (a constructor). ": base(...)" = pass both on to NetworkDevice
    protected EndDevice(string name, DeviceType deviceType)
        : base(name, deviceType)
    {
    }

    // Purpose: Builds an end device with a saved id - only for loading a saved network.
    // Input:   id - the saved id; name - the device name; deviceType - its kind.
    // Output:  none (a constructor).
    protected EndDevice(EntityId id, string name, DeviceType deviceType)
        : base(id, name, deviceType)
    {
    }


    // Purpose:       Says that end devices (PC, laptop, server) use a default gateway (step 12).
    // Precondition:  receives nothing.
    // Postcondition: returns true - an end device sends everything that is not in its own network to its gateway (the router).
    // "override" = replaces NetworkDevice's answer (false). "sealed" = Pc, Laptop and Server may NOT change it again -
    // every end device uses a gateway, so the answer is decided once, here, for all three
    public sealed override bool UsesDefaultGateway => true;

    // Purpose:       What an end device (PC, laptop, server) does with a frame that reached it (step 17 - its own answer
    //                to NetworkDevice's abstract ReceiveFrame).
    // Precondition:  receives inPort - the port it arrived on; frame - the frame; context - what it may do with it.
    // Postcondition: returns nothing. A frame with a VLAN tag is dropped (step 22). A frame for some other device is
    //                dropped. A frame meant for this port (its MAC
    //                address) or for everyone (broadcast):
    //                - an ARP message -> the ARP code (step 19 - it answers a question about this device and ignores the
    //                  rest); then letters that waited for that answer go out (step 20);
    //                - an IP packet -> the IP code (step 20 - it answers a ping, or reports a ping answer); a packet for
    //                  another IP address is dropped - an end device never passes packets on;
    //                - anything else is taken.
    //                An end device NEVER passes a frame on - it is the end of the road.
    // Why drop and not just ignore: a real network card does exactly this in hardware - it reads the destination address
    // first, and throws away frames that are not for it (they reach it e.g. when a switch does not know the way yet).
    // "sealed override" = the answer for all three end devices, decided once here - Pc, Laptop and Server can't change it
    protected internal sealed override void ReceiveFrame(NetworkInterface inPort, EthernetFrame frame, IFrameContext context)
    {
        // Step 22: a frame with a VLAN tag - only switches understand tags (it came out of a TRUNK port, which should lead
        // to another switch). "is { } tag" = it has a tag - keep it in "tag"
        if (frame.VlanTag is { } tag)
        {
            context.Drop(inPort, frame, $"a tagged frame (VLAN {tag}) - this device does not understand VLAN tags (is it plugged into a trunk port?)");
            return;
        }

        // For some other device -> throw it away
        if (!frame.IsBroadcast && frame.Destination != inPort.MacAddress)
        {
            context.Drop(inPort, frame, "not addressed to this device");
            return;
        }

        // Step 19: an ARP message inside? "is ArpPacket arp" = the payload IS an ARP message - keep it as one in "arp".
        // The ARP code decides (answer / remember / ignore)
        if (frame.Payload is ArpPacket arp)
        {
            Arp.Receive(inPort, frame, arp, context);
            Ip.SendWaiting(context.Now, context);   // step 20: it may have brought a MAC address a letter waits for
            return;
        }

        // Step 20: an IP packet (a "letter") inside? The IP code decides. "false" = it is for another IP address
        if (frame.Payload is Ipv4Packet packet)
        {
            if (!Ip.Receive(inPort, frame, packet, context))
                context.Drop(inPort, frame, $"the IP packet is for {packet.Destination} - not this device");
            return;
        }

        // Anything else for this port, or for everyone -> take it
        context.Accept(inPort, frame);
    }
}
