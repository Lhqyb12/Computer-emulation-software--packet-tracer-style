using NetSim.Core.Networking;   // NetworkInterface

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 23: a program that LISTENS on a UDP port of a device (a DHCP server on 67, a DHCP client on 68; step 25 adds
// more). The device's IP code hands it every datagram that arrives for its port.
// "interface" = a list of WHAT can be done, without HOW
public interface IUdpService
{
    // Purpose:       Handles a datagram that arrived for this program's port.
    // Precondition:  receives inPort - the port it came in on; packet - the IP packet (source / destination addresses);
    //                datagram - the UDP datagram inside it; context - what the device may do (send, the time).
    // Postcondition: returns nothing - the program reacted (e.g. answered).
    void Receive(NetworkInterface inPort, Ipv4Packet packet, UdpDatagram datagram, IFrameContext context);
}
