using NetSim.Core.Networking;   // IPv4Address, MacAddress, NetworkInterface

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 19: ONE line of a device's ARP table: "this IP address belongs to this MAC address, reached through this port of
// mine, as learned at this time".
// "sealed record" = a small class that only holds values; it never changes - a refreshed line is a NEW line in its place
// (like MacTableEntry, step 18)
public sealed record ArpCacheEntry(
    IPv4Address IpAddress,     // the address that was asked about (or that asked us)
    MacAddress MacAddress,     // its MAC address - what goes on the frame as the destination
    NetworkInterface Port,     // this device's own port it was learned on - frames to it go out of this port
    TimeSpan LearnedAt);       // the simulation time it was learned (or last refreshed)
