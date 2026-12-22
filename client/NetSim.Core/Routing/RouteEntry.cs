using NetSim.Core.Networking;   // IPv4Address, SubnetMask, NetworkInterface

namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 21: one line of a router's routing table as it is SHOWN - a connected network, a static route or (step 25.2) a
// route learned from the neighbors, with its state.
// "sealed record" = a small class that only holds values
public sealed record RouteEntry(
    RouteKind Kind,             // C (connected), S (static) or R (RIP)
    IPv4Address Network,        // the destination network, e.g. 192.168.1.0
    SubnetMask Mask,            // its mask, e.g. /24
    NetworkInterface? Port,     // the port letters leave from - null when the next hop is not reachable now
    IPv4Address? NextHop,       // the next router - null for a connected network
    StaticRoute? Static,        // the static route itself (so the screen can remove it) - null for the other kinds
    int Metric = 0,             // step 25.2: how many routers are on the way (RIP) - 0 for the other kinds
    bool IsOverruled = false,   // step 25.2: true = a more trusted line knows the same network, so this one is not used
    TimeSpan? LastHeard = null) // step 25.4: when a learned line was last heard of (simulation time) - null for C and S
{
    // Can the line be used for routing right now? A connected line always can; another line only while its next hop is in
    // the network of a working port (otherwise it waits, greyed out)
    public bool IsActive => Port is not null;

    // Purpose:       Writes the line the way a Cisco router shows it ("show ip route").
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "C  192.168.1.0/24 is directly connected, G0/0", "S  172.16.0.0/24 via 10.0.0.2" or
    //                "R  172.16.0.0/24 [120/2] via 10.0.0.2" (trust number / number of routers on the way).
    public override string ToString() => Kind switch
    {
        RouteKind.Connected => $"C  {Network}/{Mask.PrefixLength} is directly connected, {Port!.ShortName}",
        RouteKind.Static => $"S  {Network}/{Mask.PrefixLength} via {NextHop}",
        _ => $"{Kind.Letter()}  {Network}/{Mask.PrefixLength} [{Kind.AdministrativeDistance()}/{Metric}] via {NextHop}",
    };
}
