using NetSim.Core.Common;   // EntityId

namespace NetSim.Core.Devices;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// A desktop computer.
// ": EndDevice" = it is an end device
public class Pc : EndDevice
{
    // Purpose: Builds a new Pc with a new id.
    // Input:   name - the device name.
    // Output:  none (a constructor). Passes the name and DeviceType.Pc on to EndDevice
    public Pc(string name)
        : base(name, DeviceType.Pc)
    {
    }

    // Purpose: Builds a Pc with a saved id - only for loading a saved network.
    // Input:   id - the saved id; name - the device name.
    // Output:  none (a constructor). "internal" = only code inside NetSim.Core (the device factory) can call it
    internal Pc(EntityId id, string name)
        : base(id, name, DeviceType.Pc)
    {
    }


    // Purpose:       Says what a PC does in a network (step 12 - its own answer to NetworkDevice's abstract question).
    // Precondition:  receives nothing.
    // Postcondition: returns the PC's sentence, shown under its name in the Device Properties panel.
    // "override" = this is the Pc's answer to the "abstract" RoleDescription - without it the build fails
    public override string RoleDescription =>
        "Desktop computer - an end device that sends and receives data for the person using it.";
}
