using NetSim.Core.Networking;   // IPv4Address, NetworkInterface

namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25.4: one neighbor router a router heard RIP updates from - who it is, behind which port, and when it last spoke.
// "sealed record" = a small class that only holds values
public sealed record RipNeighbor(
    IPv4Address Address,      // the neighbor's address (the source of its updates)
    NetworkInterface Port,    // our port it is behind
    TimeSpan LastHeard);      // when its last update arrived (simulation time)
