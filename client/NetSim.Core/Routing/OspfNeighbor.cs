using NetSim.Core.Networking;   // IPv4Address, NetworkInterface

namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25.5: how far getting to know a neighbor went.
// "enum" = a fixed list of named choices
public enum OspfNeighborState
{
    Init,   // we hear its Hello, but it does not list us yet - it may not hear us
    Full,   // we hear each other, and we gave each other our maps - its links count
}

// Step 25.5: one OSPF neighbor - its Router ID, its address on our cable, behind which port, when it last said Hello.
// "sealed record" = a small class that only holds values
public sealed record OspfNeighbor(
    IPv4Address RouterId,       // its fixed name on the map
    IPv4Address Address,        // its address on our cable - letters for networks behind it go here
    NetworkInterface Port,      // our port it is behind
    TimeSpan LastHeard,         // when its last Hello arrived (simulation time)
    OspfNeighborState State);   // Init or Full
