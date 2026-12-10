using NetSim.Core.Networking;   // NetworkInterface, IPv4Address

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 20: where a device sends something addressed to an IP address - the answer of ArpHandler.ResolveNextHop:
//   - Port: the device's own port it goes out of;
//   - Address: the IP address whose MAC address goes on the envelope - the destination itself when it is in the port's
//     network, or the port's DEFAULT GATEWAY when it is in another network (then ViaGateway is true).
// (Until step 19 this decision was inside ArpHandler.Start; now ping uses it too, so it is one method with one answer.)
// "sealed record" = a small class that only holds values
public sealed record NextHop(
    NetworkInterface Port,   // the device's port it goes out of
    IPv4Address Address,     // the IP address of the next device: the destination, or the default gateway
    bool ViaGateway);        // true = the destination is in another network, so it goes to the gateway first
