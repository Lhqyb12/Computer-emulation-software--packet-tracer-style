using NetSim.Core.Networking;   // IPv4Address, SubnetMask, NetworkInterface

namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 21: one line of a router's routing table as it is SHOWN - a connected network or a static route, with its state.
// "sealed record" = a small class that only holds values
public sealed record RouteEntry(
    RouteKind Kind,           // C (connected) or S (static)
    IPv4Address Network,      // the destination network, e.g. 192.168.1.0
    SubnetMask Mask,          // its mask, e.g. /24
    NetworkInterface? Port,   // the port letters leave from - null for a static route whose next hop is not reachable
    IPv4Address? NextHop,     // the next router (static) - null for a connected network
    StaticRoute? Static)      // the static route itself (so the screen can remove it) - null for a connected network
{
    // Is the line used for routing right now? A connected line always is; a static line only while its next hop is in
    // the network of a working port (otherwise it waits, greyed out)
    public bool IsActive => Port is not null;

    // Purpose:       Writes the line the way a Cisco router shows it ("show ip route").
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "C  192.168.1.0/24 is directly connected, G0/0" or "S  172.16.0.0/24 via 10.0.0.2".
    public override string ToString() => Kind == RouteKind.Connected
        ? $"C  {Network}/{Mask.PrefixLength} is directly connected, {Port!.ShortName}"
        : $"S  {Network}/{Mask.PrefixLength} via {NextHop}";
}
