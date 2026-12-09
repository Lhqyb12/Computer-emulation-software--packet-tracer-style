using NetSim.Core.Networking;   // InterfaceType - the port kind

namespace NetSim.Core.Persistence;   // the "address" of the saved-network classes; other files reach them with "using"

// One port as it is written in a saved network (step 13).
// Only data - no checks and no behaviour. The real NetworkInterface is rebuilt from it when a network is loaded.
// "sealed" = no other class can be built on this one.
// "{ get; init; }" = the value can be set only while the object is being built (also by the JSON reader), never after
public sealed class PortSnapshot
{
    // The port name, e.g. "FastEthernet0/1". A cable finds its port by this name, so it must be saved
    public string Name { get; init; } = string.Empty;

    // The port kind (FastEthernet, GigabitEthernet, Serial...)
    public InterfaceType InterfaceType { get; init; }

    // true = the port is switched on, false = the user switched it off (step 11)
    public bool IsEnabled { get; init; } = true;

    // The IPv4 address as text, e.g. "192.168.1.10". "?" = may be null - the port has no address
    public string? IPv4Address { get; init; }

    // The mask as a prefix length, e.g. 24 for 255.255.255.0. null when the port has no address
    public int? PrefixLength { get; init; }

    // The default gateway as text, e.g. "192.168.1.1". null when none is set
    public string? DefaultGateway { get; init; }

    // Step 17: the port's MAC (physical) address as text, e.g. "02:1A:2B:3C:4D:5E". Saved so a port keeps the SAME
    // address after loading - the simulation sends frames to MAC addresses, and the switches learn them (step 18).
    // null = a port with no MAC address (Serial), or a save from before step 17 (then the port keeps its new random one)
    public string? MacAddress { get; init; }
}