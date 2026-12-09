using NetSim.Core.Common;       // EntityId
using NetSim.Core.Devices;      // NetworkDevice
using NetSim.Core.Networking;   // NetworkInterface, Connection
using NetSim.Core.Topology;     // Network

namespace NetSim.Core.Persistence;   // the "address" of the saved-network classes; other files reach them with "using"

// Turns a real, living Network into a NetworkSnapshot - plain data that can become JSON text (step 13).
// It only READS the network; it never changes it.
// "static class" = no objects - just call NetworkSnapshotWriter.ToSnapshot(...)
public static class NetworkSnapshotWriter
{
    // Purpose:       Takes a "photo" of the whole network: every device, port and cable, plus where each device sits on the canvas.
    // Precondition:  receives network - the network to save (not null);
    //                positions - device id -> its (X, Y) on the canvas (not null). Core does not know the canvas,
    //                so the caller hands the positions in. A device missing from it is saved at (0, 0).
    // Postcondition: returns a new NetworkSnapshot with all the network's data. The network itself is not changed.
    public static NetworkSnapshot ToSnapshot(
        Network network,
        IReadOnlyDictionary<EntityId, (double X, double Y)> positions)
    {
        // null is not allowed - stop right away with a clear error
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(positions);

        // Build the snapshot. "new NetworkSnapshot { ... }" = create it and fill its "init" properties in one go
        return new NetworkSnapshot
        {
            Id = network.Id.Value,     // the network's id (the Guid inside the EntityId)
            Name = network.Name,       // the network name

            // Every device -> its snapshot. "Select" = do this for each item; "ToList" = collect the results in a list
            Devices = network.Devices.Select(device => ToDeviceSnapshot(device, positions)).ToList(),

            // Every cable -> its snapshot
            Cables = network.Connections.Select(ToCableSnapshot).ToList(),
        };
    }

    // Purpose:       Takes the photo of one device.
    // Precondition:  receives device - a device of the network; positions - device id -> canvas position.
    // Postcondition: returns its DeviceSnapshot, with its ports and its own special settings.
    private static DeviceSnapshot ToDeviceSnapshot(
        NetworkDevice device,
        IReadOnlyDictionary<EntityId, (double X, double Y)> positions)
    {
        // Find the device's place on the canvas. "TryGetValue" = true and the place goes into "position" when it is there.
        // "? :" = when it is not there, use (0, 0)
        var position = positions.TryGetValue(device.Id, out var found) ? found : (X: 0d, Y: 0d);

        // An empty settings "bag" for this device
        var settings = new Dictionary<string, string>();

        // POLYMORPHISM (step 13): ask the device to write its OWN special settings into the bag.
        // No "is Router" / "is Switch" here - C# runs the version of the real kind of device:
        // Router writes IpRouting, Switch writes MacAgingTimeSeconds, PC / laptop / server write nothing
        device.SaveSettings(settings);

        // Build the device's snapshot
        return new DeviceSnapshot
        {
            Id = device.Id.Value,                                    // its id
            DeviceType = device.DeviceType,                          // its kind
            Name = device.Name,                                      // its name
            X = position.X,                                          // where it sits on the canvas - left
            Y = position.Y,                                          // and top
            Ports = device.Interfaces.Select(ToPortSnapshot).ToList(),   // every port -> its snapshot
            Settings = settings,                                     // the bag the device filled itself
        };
    }

    // Purpose:       Takes the photo of one port.
    // Precondition:  receives port - a port of a device in the network.
    // Postcondition: returns its PortSnapshot. The address, prefix and gateway are null when the port has none.
    private static PortSnapshot ToPortSnapshot(NetworkInterface port)
    {
        // The port's address settings, or null. Kept in a short name because it is used twice below
        var ipv4 = port.IPv4Configuration;

        // Build the port's snapshot
        return new PortSnapshot
        {
            Name = port.Name,                                   // its name - cables find the port by it
            InterfaceType = port.InterfaceType,                 // its kind
            IsEnabled = port.IsEnabled,                         // switched on or off (step 11)

            // "?." = when ipv4 is null the whole thing is null; otherwise take the address as text, e.g. "192.168.1.10"
            IPv4Address = ipv4?.Address.ToString(),
            PrefixLength = ipv4?.PrefixLength,                  // e.g. 24, or null

            // The gateway as text, or null when there is none
            DefaultGateway = port.IPv4DefaultGateway?.ToString(),

            // Step 17: the MAC address as text ("02:1A:..."), or null when the port has none
            MacAddress = port.MacAddress?.ToString(),
        };
    }

    // Purpose:       Takes the photo of one cable.
    // Precondition:  receives connection - a cable of the network.
    // Postcondition: returns its CableSnapshot: each end as "device id + port name", and the cable kind.
    private static CableSnapshot ToCableSnapshot(Connection connection)
    {
        // Build the cable's snapshot
        return new CableSnapshot
        {
            DeviceAId = connection.EndpointA.Device.Id.Value,   // the device at the first end
            PortAName = connection.EndpointA.Name,              // the port name there
            DeviceBId = connection.EndpointB.Device.Id.Value,   // the device at the second end
            PortBName = connection.EndpointB.Name,              // the port name there
            ConnectionType = connection.ConnectionType,         // the cable kind
        };
    }
}