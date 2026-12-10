using NetSim.Core.Simulation;   // ArpHandler

namespace NetSim.Core.Devices;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 19: a device that speaks IP, and so finds MAC addresses with ARP - PCs, laptops, servers (EndDevice) and routers.
// A switch is NOT one: it works with MAC addresses only.
// 🧩 An interface lets the screen and the services ask "can this device do ARP?" ("is IArpDevice") without listing the
// kinds of devices - a new kind that speaks IP only has to implement it.
// "interface" = a list of WHAT a class promises to have, without HOW
public interface IArpDevice
{
    // The device's ARP code and its ARP table
    ArpHandler Arp { get; }
}
