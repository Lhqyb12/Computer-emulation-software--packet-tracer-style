using NetSim.Core.Devices;      // NetworkDevice
using NetSim.Core.Networking;   // NetworkInterface

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 17: what happened to a frame - sent, received or dropped - and where. The engine raises its three events with this.
// Later the event table (step 26) and the message inspector (step 27) are built from exactly these details.
// "sealed" = no other class can be built on this one; ": EventArgs" = the standard base of the details of an event
public sealed class SimulationEventArgs : EventArgs
{
    // Purpose:       Builds the details of one event.
    // Precondition:  receives device - where it happened; port - the port involved (out-port for "sent", in-port for
    //                "received" / "dropped"); frame - the frame; reason - why it was dropped (null for the other events).
    // Postcondition: returns nothing (a constructor).
    public SimulationEventArgs(NetworkDevice device, NetworkInterface port, EthernetFrame frame, string? reason = null)
    {
        Device = device;   // where
        Port = port;       // through which port
        Frame = frame;     // which frame
        Reason = reason;   // why it was dropped, or null
    }

    // The device where it happened
    public NetworkDevice Device { get; }

    // The port involved
    public NetworkInterface Port { get; }

    // The frame
    public EthernetFrame Frame { get; }

    // Why the frame was dropped, in a few words - null when it was not dropped
    public string? Reason { get; }
}
