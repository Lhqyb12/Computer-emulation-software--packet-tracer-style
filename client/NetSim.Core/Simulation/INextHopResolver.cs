using NetSim.Core.Networking;   // NetworkInterface, IPv4Address

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 21: "where does something for this IP address go first?" - the decision every device makes before a letter goes
// into an envelope. Two kinds of device answer it in two ways:
//   - a PC, laptop or server (HostNextHopResolver): the same network -> straight to it; otherwise -> the default gateway;
//   - a router (RoutingTable): the most exact line of its routing table.
// 🧩 The IP code and the ARP code only know this interface - they work the same in a PC and in a router; the device
// decides which answer it gives them.
// "interface" = a list of WHAT can be done, without HOW
public interface INextHopResolver
{
    // Purpose:       Decides where something addressed to an IP address goes first.
    // Precondition:  receives ports - the device's ports; destination - the final destination's IP address.
    // Postcondition: returns the next hop (out of which port, to which IP address). Throws DomainException, with a
    //                clear reason, when there is no way (e.g. no connected port with an IP address; no gateway; no
    //                matching line in the routing table).
    NextHop ResolveNextHop(IEnumerable<NetworkInterface> ports, IPv4Address destination);
}
