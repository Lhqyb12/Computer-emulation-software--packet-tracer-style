using NetSim.Core.Networking;   // IPv4Address, MacAddress

namespace NetSim.Core.Dhcp;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 23: one LEASE a DHCP server gave: "this address belongs to this client (MAC address), from this pool, until then".
// The router window shows them as the bindings table. Not saved - like the ARP table, it is learned again.
// "sealed record" = a small class that only holds values
public sealed record DhcpBinding(
    IPv4Address Address,   // the address handed out
    MacAddress ClientMac,  // to whom
    string PoolName,       // from which pool
    TimeSpan ExpiresAt);   // the simulation time the lease ends (unless the client extends it before)
