using NetSim.Core.Networking;   // IPv4Address

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 20: the details of an echo reply (a ping answer) that reached a device - IpHandler.EchoReplyReceived carries them
// to whoever is waiting for it (a PingSession).
// "sealed" = no other class can be built on this one; ": EventArgs" = the standard base of the details of an event
public sealed class EchoReplyEventArgs : EventArgs
{
    // Purpose:       Builds the details of one echo reply.
    // Precondition:  receives source - who answered (the packet's source IP); ttl - the TTL the packet arrived with;
    //                message - the answer itself; receivedAt - the simulation time it arrived.
    // Postcondition: returns nothing (a constructor).
    public EchoReplyEventArgs(IPv4Address source, int ttl, IcmpEchoMessage message, TimeSpan receivedAt)
    {
        Source = source;
        Ttl = ttl;
        Message = message;
        ReceivedAt = receivedAt;
    }

    // Who answered
    public IPv4Address Source { get; }

    // The TTL the answer arrived with (128 = it passed no router on the way from a PC)
    public int Ttl { get; }

    // The answer - its Identifier and SequenceNumber say which question it belongs to
    public IcmpEchoMessage Message { get; }

    // The simulation time it arrived - the round trip is counted up to it
    public TimeSpan ReceivedAt { get; }
}
