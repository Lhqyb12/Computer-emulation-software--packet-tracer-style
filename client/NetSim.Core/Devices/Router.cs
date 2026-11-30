using NetSim.Core.Common;   // EntityId

namespace NetSim.Core.Devices;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// A router - connects different networks and passes packets between them.
// Its routing table is added later (Part 4, routing).
// ": NetworkDevice" = it is a network device (not an end device - it passes traffic between others)
public class Router : NetworkDevice
{
    // Purpose: Builds a new Router with a new id.
    // Input:   name - the device name.
    // Output:  none (a constructor). Passes the name and DeviceType.Router on to NetworkDevice
    public Router(string name)
        : base(name, DeviceType.Router)
    {
    }

    // Purpose: Builds a Router with a saved id - only for loading a saved network.
    // Input:   id - the saved id; name - the device name.
    // Output:  none (a constructor). "internal" = only code inside NetSim.Core (the device factory) can call it
    internal Router(EntityId id, string name)
        : base(id, name, DeviceType.Router)
    {
    }


    // Purpose:       Says what a router does in a network (step 12 - its own answer to NetworkDevice's abstract question).
    // Precondition:  receives nothing.
    // Postcondition: returns the router's sentence, shown under its name in the Device Properties panel.
    // A router does NOT override CanHaveIPv4Address (true - one address per port) or UsesDefaultGateway (false - it is
    // the gateway of the others), so it keeps NetworkDevice's answers to both
    public override string RoleDescription =>
        "Router - connects different networks and passes data between them. It is the default gateway of the devices in each network.";
}
