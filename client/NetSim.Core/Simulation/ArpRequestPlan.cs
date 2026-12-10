using NetSim.Core.Networking;   // IPv4Address, NetworkInterface

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 19: what ArpHandler.Start decided, when a device wants the MAC address of an IP address:
//   - Known is not null   -> the answer is already in the ARP table - nothing has to be sent;
//   - Request is not null -> this question must be sent (to everyone) out of Port.
// AskedIp is the address actually asked about: the target itself when it is in the port's own network, or the port's
// DEFAULT GATEWAY when the target is in another network (then ViaGateway is true) - the router is the next step there.
// "sealed record" = a small class that only holds values
public sealed record ArpRequestPlan(
    NetworkInterface Port,          // the device's port the question goes out of (or the known line was learned on)
    IPv4Address AskedIp,            // the address asked about: the target, or the default gateway
    bool ViaGateway,                // true = the target is in another network, so the gateway is asked about instead
    ArpCacheEntry? Known,           // the line from the ARP table, when the answer is already known - otherwise null
    EthernetFrame? Request);        // the question to send, when it is not known - otherwise null
