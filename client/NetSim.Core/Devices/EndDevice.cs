using NetSim.Core.Common;       // EntityId
using NetSim.Core.Networking;   // NetworkInterface (step 17)
using NetSim.Core.Simulation;   // EthernetFrame, IFrameContext (step 17)

namespace NetSim.Core.Devices;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// The base of the "end" devices - the ones at the edge of the network that use it (PC, laptop, server),
// as opposed to devices that pass traffic between others (router, switch).
// "abstract" = nobody builds a plain EndDevice; ": NetworkDevice" = it is a network device
public abstract class EndDevice : NetworkDevice
{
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
    // Postcondition: returns nothing. The frame is taken when it is meant for this port (its MAC address) or for
    //                everyone (broadcast); otherwise it is dropped. An end device NEVER passes a frame on - it is the end
    //                of the road.
    // Why drop and not just ignore: a real network card does exactly this in hardware - it reads the destination address
    // first, and throws away frames that are not for it (they reach it e.g. when a switch does not know the way yet).
    // "sealed override" = the answer for all three end devices, decided once here - Pc, Laptop and Server can't change it
    protected internal sealed override void ReceiveFrame(NetworkInterface inPort, EthernetFrame frame, IFrameContext context)
    {
        // For everyone, or for this very port -> take it
        if (frame.IsBroadcast || frame.Destination == inPort.MacAddress)
        {
            context.Accept(inPort, frame);
        }
        // For some other device -> throw it away
        else
        {
            context.Drop(inPort, frame, "not addressed to this device");
        }
    }
}
