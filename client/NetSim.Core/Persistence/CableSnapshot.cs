using NetSim.Core.Networking;   // ConnectionType - the cable kind

namespace NetSim.Core.Persistence;   // the "address" of the saved-network classes; other files reach them with "using"

// One cable as it is written in a saved network (step 13).
// Each end is saved as "device id + port name" and NOT as the port's id: a port gets a new id every time it is
// built, but its name on its device never changes - so the cable can always find its two ports again
public sealed class CableSnapshot
{
    // The device at the first end of the cable
    public Guid DeviceAId { get; init; }

    // The port name on the first device, e.g. "FastEthernet0/1"
    public string PortAName { get; init; } = string.Empty;

    // The device at the second end of the cable
    public Guid DeviceBId { get; init; }

    // The port name on the second device
    public string PortBName { get; init; } = string.Empty;

    // The cable kind (straight-through, crossover...). It decides whether the link comes up (step 7)
    public ConnectionType ConnectionType { get; init; }
}