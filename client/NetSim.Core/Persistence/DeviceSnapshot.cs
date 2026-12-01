using NetSim.Core.Devices;   // DeviceType - the device kind

namespace NetSim.Core.Persistence;   // the "address" of the saved-network classes; other files reach them with "using"

// One device as it is written in a saved network (step 13).
// Only data. The real device is rebuilt from it through NetworkDeviceFactory when a network is loaded.
public sealed class DeviceSnapshot
{
    // The device's id. It is kept so cables (and later the server and the canvas) can point at this device
    public Guid Id { get; init; }

    // Which kind of device it is - the factory builds the right class (Router, Switch, Pc...) by it
    public DeviceType DeviceType { get; init; }

    // The device name, e.g. "PC1"
    public string Name { get; init; } = string.Empty;

    // Where the device sits on the canvas (its top-left corner). Core never uses these two numbers -
    // it only carries them, so the canvas can put every device back in its place after loading
    public double X { get; init; }
    public double Y { get; init; }

    // All the device's ports, in their order on the device. "[]" = starts as an empty list
    public List<PortSnapshot> Ports { get; init; } = [];

    // The device's own special settings (name -> value as text). Each kind of device writes and reads its own
    // entries here (step 13.2 - polymorphism), so this class never has to know what a router or a switch keeps
    public Dictionary<string, string> Settings { get; init; } = [];
}