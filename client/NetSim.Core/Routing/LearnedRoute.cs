using NetSim.Core.Networking;   // IPv4Address

namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25.2: one route a router learned from a neighbor - "this network, through that neighbor, so many routers away".
// Step 25.3: a route can also be UNREACHABLE (distance 16) for a while before it is removed - so the router can tell its
// neighbors "this way does not work any more".
// "sealed record" = a small class that only holds values
public sealed record LearnedRoute(
    NetworkPrefix Prefix,                    // the destination network, with its mask
    IPv4Address NextHop,                     // the neighbor that told us - letters for the network go to it
    int Metric,                              // how many routers are on the way (16 = unreachable)
    TimeSpan LastHeard,                      // when the neighbor last told us about it (simulation time)
    TimeSpan? UnreachableSince = null)       // step 25.3: when it became unreachable - null while it works
{
    // Step 25.3: is the route unreachable now (waiting to be removed)?
    public bool IsUnreachable => UnreachableSince is not null;
}
