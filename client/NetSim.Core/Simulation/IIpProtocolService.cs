using NetSim.Core.Networking;   // NetworkInterface

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25.5: a program that takes every IP packet of one PROTOCOL number (e.g. OSPF = 89) - for protocols that ride
// straight on IP, without UDP and without a port. The device's IP code hands it every such packet addressed to it.
// (Like IUdpService of step 23, one level lower: there the PORT says who gets it, here the protocol number.)
// "interface" = a list of WHAT can be done, without HOW
public interface IIpProtocolService
{
    // Purpose:       Handles a packet of this program's protocol.
    // Precondition:  receives inPort - the port it came in on; packet - the IP packet; context - what the device may do.
    // Postcondition: returns nothing - the program reacted.
    void Receive(NetworkInterface inPort, Ipv4Packet packet, IFrameContext context);
}
