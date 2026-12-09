using NetSim.Core.Common;              // EntityId
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Devices;             // NetworkDevice, NetworkDeviceFactory
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address, Ipv4InterfaceConfiguration
using NetSim.Core.Topology;            // Network

namespace NetSim.Core.Persistence;   // the "address" of the saved-network classes; other files reach them with "using"

// Turns a NetworkSnapshot (plain data, read from JSON text) back into a real, living Network (step 13).
// Everything is rebuilt through the SAME methods the user's actions go through (factory, AddInterface, Connect...),
// so every rule is checked again - a broken or faked save can't sneak a bad network in.
// "static class" = no objects - just call NetworkSnapshotReader.FromSnapshot(...)
public static class NetworkSnapshotReader
{
    // Purpose:       Rebuilds the whole network from its snapshot.
    // Precondition:  receives snapshot - the saved network (not null).
    // Postcondition: returns a new Network with the saved id and name, every device (with its ports, addresses,
    //                gateways and own settings), every cable, and every switched-off port switched off again.
    //                Throws DomainException when the save is from a newer format, or breaks a rule
    //                (unknown port, two cables on one port, a bad address...).
    public static Network FromSnapshot(NetworkSnapshot snapshot)
    {
        // null is not allowed - stop right away with a clear error
        ArgumentNullException.ThrowIfNull(snapshot);

        // A save written by a NEWER version of the program may hold things this version doesn't understand - refuse it
        if (snapshot.FormatVersion > NetworkSnapshot.CurrentFormatVersion)
        {
            throw new DomainException(
                $"This network was saved in format {snapshot.FormatVersion}, but this program reads up to format {NetworkSnapshot.CurrentFormatVersion}.");
        }

        // An empty network with the saved id and name. "EntityId.FromValue" = wrap the saved Guid back into an EntityId
        var network = new Network(EntityId.FromValue(snapshot.Id), snapshot.Name);

        // 1) The devices. "?? []" = if the list is missing in the JSON (null), use an empty list instead of crashing
        foreach (var deviceSnapshot in snapshot.Devices ?? [])
        {
            // Build the device with its ports and settings, then put it in the network
            network.AddDevice(BuildDevice(deviceSnapshot));
        }

        // 2) The cables - only now, when all the devices they join are already in the network
        foreach (var cableSnapshot in snapshot.Cables ?? [])
        {
            // Find the port at each end
            var portA = FindPort(network, cableSnapshot.DeviceAId, cableSnapshot.PortAName);
            var portB = FindPort(network, cableSnapshot.DeviceBId, cableSnapshot.PortBName);

            // Plug the cable in. Connect checks all the cable rules and decides whether the link works (step 7)
            network.Connect(portA, portB, cableSnapshot.ConnectionType);
        }

        // 3) The switched-off ports - last, after the cables: a cable can't be plugged into a port that is off,
        //    and switching a port off through the network also brings its cable and the other end Down (step 11)
        foreach (var deviceSnapshot in snapshot.Devices ?? [])
        {
            // Every port of this device that was saved as off. "Where" = keep only the items for which this is true
            foreach (var portSnapshot in (deviceSnapshot.Ports ?? []).Where(p => !p.IsEnabled))
            {
                // Find the real port and switch it off through the network
                var port = FindPort(network, deviceSnapshot.Id, portSnapshot.Name);
                network.SetInterfaceEnabled(port, false);
            }
        }

        // The network is complete
        return network;
    }

    // Purpose:       Rebuilds one device: the right kind, its saved id and name, its ports with their addresses, and its own settings.
    // Precondition:  receives deviceSnapshot - one saved device (not null).
    // Postcondition: returns the device, ready to be added to the network (not added yet).
    //                Throws DomainException when a port name repeats or an address / gateway is not valid.
    private static NetworkDevice BuildDevice(DeviceSnapshot deviceSnapshot)
    {
        // The right class (Router, Switch, Pc...) with the saved id and name, and NO ports yet
        var device = NetworkDeviceFactory.RehydrateWithoutDefaults(
            EntityId.FromValue(deviceSnapshot.Id), deviceSnapshot.DeviceType, deviceSnapshot.Name);

        // Every saved port, in its saved order
        foreach (var portSnapshot in deviceSnapshot.Ports ?? [])
        {
            // Add the port to the device (checks that the name is not empty and not used twice)
            var port = device.AddInterface(portSnapshot.Name, portSnapshot.InterfaceType);

            // Step 17: put back the saved MAC address (AddInterface gave the port a new random one).
            // "MacAddress.Parse" = text -> address; it throws DomainException when the text is not a MAC address.
            // A save from before step 17 has none - then the port simply keeps its new random address
            if (portSnapshot.MacAddress is { } macText)
            {
                port.SetMacAddress(MacAddress.Parse(macText));
            }

            // The address: only when BOTH the address and the prefix were saved.
            // "is { } x" = it is not null - keep the value in x
            if (portSnapshot.IPv4Address is { } addressText && portSnapshot.PrefixLength is { } prefixLength)
            {
                // "IPv4Address.Parse" = text -> address (throws when the text is not an address);
                // "Create" = checks the address and the prefix together (step 10)
                port.SetIPv4Configuration(
                    Ipv4InterfaceConfiguration.Create(IPv4Address.Parse(addressText), prefixLength));
            }

            // The gateway - AFTER the address, because it is checked against the port's own network
            if (portSnapshot.DefaultGateway is { } gatewayText)
            {
                port.SetIPv4DefaultGateway(IPv4Address.Parse(gatewayText));
            }
        }

        // POLYMORPHISM (step 13): ask the device to read back its OWN special settings.
        // C# runs the version of the real kind: Router reads IpRouting, Switch reads MacAgingTimeSeconds,
        // PC / laptop / server read nothing. "?? new()" = an empty bag when the JSON had none
        device.LoadSettings(deviceSnapshot.Settings ?? new Dictionary<string, string>());

        // The device is ready
        return device;
    }

    // Purpose:       Finds a port in the network by its device's id and its name.
    // Precondition:  receives network - the network being built; deviceId - the device's saved id;
    //                portName - the port's name on that device.
    // Postcondition: returns the port. Throws DomainException when there is no such device, or no such port on it.
    private static NetworkInterface FindPort(Network network, Guid deviceId, string portName)
    {
        // Find the device. "is not { } device" = it was not found (null)
        if (network.GetDevice(EntityId.FromValue(deviceId)) is not { } device)
        {
            throw new DomainException($"The saved network points at a device that does not exist ({deviceId}).");
        }

        // Find the port by name, ignoring upper / lower case (the same way AddInterface compares names).
        // "FirstOrDefault" = the first port that matches, or null when none does
        var port = device.Interfaces.FirstOrDefault(
            i => i.Name.Equals(portName, StringComparison.OrdinalIgnoreCase));

        // No such port - the save is broken
        if (port is null)
        {
            throw new DomainException($"Device '{device.Name}' has no port named '{portName}'.");
        }

        // Found it
        return port;
    }
}