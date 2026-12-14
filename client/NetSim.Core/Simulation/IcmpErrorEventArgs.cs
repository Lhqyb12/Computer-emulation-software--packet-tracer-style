using NetSim.Core.Networking;   // IPv4Address

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 21: the details of an ICMP error that reached a device - IpHandler.IcmpErrorReceived carries them to whoever
// waits for an answer (a PingSession: "was it about MY ping?").
// "sealed" = no other class can be built on this one; ": EventArgs" = the standard base of the details of an event
public sealed class IcmpErrorEventArgs : EventArgs
{
    // Purpose:       Builds the details of one ICMP error.
    // Precondition:  receives source - who reported it (the router's address); message - the error; receivedAt - the
    //                simulation time it arrived.
    // Postcondition: returns nothing (a constructor).
    public IcmpErrorEventArgs(IPv4Address source, IcmpErrorMessage message, TimeSpan receivedAt)
    {
        Source = source;
        Message = message;
        ReceivedAt = receivedAt;
    }

    // Who reported the error - the router where the packet got stuck
    public IPv4Address Source { get; }

    // The error, with the packet that failed inside it
    public IcmpErrorMessage Message { get; }

    // The simulation time it arrived
    public TimeSpan ReceivedAt { get; }
}
