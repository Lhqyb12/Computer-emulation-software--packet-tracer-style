using NetSim.Core.Simulation;   // IpHandler

namespace NetSim.Core.Devices;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 20: a device that sends and receives IP packets (the "letters") - so it can ping and answer a ping: PCs, laptops,
// servers (EndDevice) and routers. A switch is NOT one: it only reads the envelopes (MAC addresses).
// ": IArpDevice" = 🧩 an interface built on another interface: every IP device is also an ARP device (a letter can't go
// into an envelope before the next device's MAC address is known). Its IpHandler holds its ArpHandler.
// "interface" = a list of WHAT a class promises to have, without HOW
public interface IIpDevice : IArpDevice
{
    // The device's IP code (and, inside it, its ARP code)
    IpHandler Ip { get; }
}
