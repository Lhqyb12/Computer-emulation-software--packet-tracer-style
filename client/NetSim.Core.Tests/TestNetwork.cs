using NetSim.Core.Devices;       // NetworkDeviceFactory, DeviceType, NetworkDevice
using NetSim.Core.Networking;    // NetworkInterface, ConnectionType, MacAddress, IPv4Address, Ipv4InterfaceConfiguration
using NetSim.Core.Simulation;    // EthernetFrame, TestPayload
using NetSim.Core.Topology;      // Network

namespace NetSim.Core.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 19: the helpers every test file uses to build small networks - in ONE place (until step 18 each test file had its
// own copy). A test file uses them by name after "using static NetSim.Core.Tests.TestNetwork;".
// "static class" = only static methods - nobody builds a TestNetwork object
internal static class TestNetwork
{
    // Purpose:       Adds a device of the given kind to the network.
    // Precondition:  receives network; kind; name.
    // Postcondition: returns the new device, with its starting ports.
    public static NetworkDevice Add(Network network, DeviceType kind, string name)
    {
        var device = NetworkDeviceFactory.Create(kind, name);
        network.AddDevice(device);
        return device;
    }

    // Purpose:       Finds a device's first free Ethernet port (one that has a MAC address and no cable yet).
    // Precondition:  receives device.
    // Postcondition: returns the port (the test fails if there is none).
    public static NetworkInterface FreePort(NetworkDevice device) =>
        device.Interfaces.First(p => p.MacAddress is not null && !p.IsConnected);

    // Purpose:       Connects two devices with a cable of the right kind, so the link is up.
    // Precondition:  receives network; a, b - the devices; crossover - true for two devices of the same kind (PC-PC,
    //                switch-switch) and for a PC and a router.
    // Postcondition: returns the two ports that were used (a's, b's).
    public static (NetworkInterface A, NetworkInterface B) Cable(Network network, NetworkDevice a, NetworkDevice b, bool crossover = false)
    {
        var portA = FreePort(a);
        var portB = FreePort(b);
        network.Connect(portA, portB, crossover ? ConnectionType.CopperCrossover : ConnectionType.CopperStraightThrough);
        return (portA, portB);
    }

    // Purpose:       Builds a frame from a port to everyone (broadcast), with a test message.
    // Precondition:  receives from - the sending port.
    // Postcondition: returns the frame.
    public static EthernetFrame Broadcast(NetworkInterface from) =>
        new(from.MacAddress!.Value, MacAddress.Broadcast, new TestPayload(from.Device.Name));

    // Purpose:       Builds a frame from one port to another port's MAC address (to ONE device), with a test message.
    // Precondition:  receives from - the sending port; to - the port whose address is the destination.
    // Postcondition: returns the frame.
    public static EthernetFrame To(NetworkInterface from, NetworkInterface to) =>
        new(from.MacAddress!.Value, to.MacAddress!.Value, new TestPayload(from.Device.Name));

    // Purpose:       Step 19 - gives a port an IP address and a mask (and, optionally, a default gateway).
    // Precondition:  receives port; cidr - the address and the mask length, e.g. "192.168.1.10/24"; gateway - e.g.
    //                "192.168.1.1", or null for none.
    // Postcondition: returns nothing - the port has the address (and the gateway).
    public static void SetIp(NetworkInterface port, string cidr, string? gateway = null)
    {
        var parts = cidr.Split('/');   // "192.168.1.10/24" -> "192.168.1.10" and "24"
        port.SetIPv4Configuration(Ipv4InterfaceConfiguration.Create(IPv4Address.Parse(parts[0]), int.Parse(parts[1])));

        if (gateway is not null)
            port.SetIPv4DefaultGateway(IPv4Address.Parse(gateway));
    }
}
