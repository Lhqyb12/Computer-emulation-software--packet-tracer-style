using NetSim.Core.Common;              // EntityId, Guard
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Networking;          // NetworkInterface, InterfaceType
using NetSim.Core.Simulation;          // EthernetFrame, IFrameContext (step 17)

namespace NetSim.Core.Devices;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// The base of every device in a network (PC, laptop, server, router, switch).
// Holds what every device has: an id, a name, a type, on/off, and its list of network ports.
// "abstract" = nobody builds a plain NetworkDevice - only a real kind built on it (Pc, Router...)
public abstract class NetworkDevice
{
    // The real list of ports. Private: outside code can't add or remove ports directly -
    // only through AddInterface / RemoveInterface below. "[]" = start with an empty list
    private readonly List<NetworkInterface> _interfaces = [];

    // Purpose: Builds a brand-new device with a new id.
    // Input:   name - the device name; deviceType - which kind of device.
    // Output:  none (a constructor). "protected" = only the device kinds built on this class can call it.
    //          ": this(...)" = pass on to the second constructor below, with a new id
    protected NetworkDevice(string name, DeviceType deviceType)
        : this(EntityId.New(), name, deviceType)
    {
    }

    // Purpose: Builds a device with an id that already exists - only for loading a saved network.
    // Input:   id - the saved id; name - the device name; deviceType - which kind of device.
    // Output:  none (a constructor). Throws DomainException when the name is empty.
    protected NetworkDevice(EntityId id, string name, DeviceType deviceType)
    {
        Id = id;                                                    // keep the id
        Name = Guard.AgainstNullOrWhiteSpace(name, nameof(name));   // check the name and keep it clean
        DeviceType = deviceType;                                    // keep the kind
        OperationalState = DeviceOperationalState.PoweredOff;       // every new device starts switched off
    }

    // The device's unique id
    public EntityId Id { get; }

    // Events: "a port was added / removed". The network (step 1.9) listens to them so its
    // list of all ports stays up to date. "?" = may have no listeners
    public event EventHandler<NetworkInterface>? InterfaceAdded;
    public event EventHandler<NetworkInterface>? InterfaceRemoved;

    // The device name. "private set" = everyone can read it, only this class can change it (through Rename)
    public string Name { get; private set; }

    // Which kind of device (Router, Switch, Pc...). Never changes
    public DeviceType DeviceType { get; }

    // Switched on or off
    public DeviceOperationalState OperationalState { get; private set; }

    // The ports, read-only: outside code can look at them and loop over them, but not change the list
    public IReadOnlyCollection<NetworkInterface> Interfaces => _interfaces.AsReadOnly();


    // ----- What each kind of device is and can do (step 12 - polymorphism) -----

    // Purpose:       A short sentence that says what this kind of device does in a network (shown in the Device Properties panel).
    // Precondition:  receives nothing.
    // Postcondition: returns the sentence, e.g. "Connects devices inside one local network..." for a switch.
    // "abstract" = NetworkDevice gives NO answer here - it only says "every device MUST have one". Each real kind
    // (Pc, Laptop, Server, Router, Switch) writes its own answer with "override"; if one of them forgets, the build fails.
    // This is POLYMORPHISM: the panel asks any device "device.RoleDescription" without checking which kind it is,
    // and each kind answers in its own way
    public abstract string RoleDescription { get; }

    // Purpose:       Says whether this kind of device's ports can have IPv4 addresses.
    // Precondition:  receives nothing.
    // Postcondition: returns true for most devices; Switch overrides it to false (it passes frames by MAC address only).
    // "virtual" = NetworkDevice DOES give an answer (true), and a kind that is different MAY replace it with "override".
    // The difference from "abstract": here a default answer exists, so replacing it is optional (only Switch does)
    public virtual bool CanHaveIPv4Address => true;

    // Purpose:       Says whether this kind of device uses a default gateway.
    // Precondition:  receives nothing.
    // Postcondition: returns false here; EndDevice (PC, laptop, server) overrides it to true. A router does not need one
    //                - it IS the gateway of the others - and a switch has no addresses at all.
    public virtual bool UsesDefaultGateway => false;

    // ----- Receiving a frame (step 17 - the heart of the simulation) -----

    // Purpose:       What this device does with a frame that arrived on one of its ports.
    // Precondition:  receives inPort - the port the frame arrived on (one of this device's ports); frame - the frame;
    //                context - what the device may do with it (send it on, take it, drop it). Called ONLY by the
    //                simulation engine, on the UI thread.
    // Postcondition: returns nothing - the device told the context what it decided.
    // 🧩 "abstract" = NetworkDevice gives NO answer: every kind of device MUST decide for itself, and the build fails if
    // one forgets. This is POLYMORPHISM where it matters most - the engine calls "device.ReceiveFrame(...)" for ANY device,
    // never asking "is it a switch? a router?", and each kind answers in its own way:
    //   an end device takes frames meant for it and drops the rest; a switch passes frames on to its other ports;
    //   a router takes only frames addressed to its own port (and routes them on in step 21).
    // "protected internal" = the device kinds override it, and only code inside NetSim.Core (the engine) may call it
    protected internal abstract void ReceiveFrame(NetworkInterface inPort, EthernetFrame frame, IFrameContext context);

    // ----- Each kind of device saves its own special settings (step 13 - polymorphism) -----

    // Purpose:       Writes this device's own special settings into a saved network (step 13).
    // Precondition:  receives settings - the device's "bag" of settings in the save (name -> value as text), not null.
    // Postcondition: returns nothing. Here it adds nothing - a plain device has no special settings;
    //                a kind that has some (Router, Switch) overrides it and adds its own entries.
    // "protected internal" = the device kinds built on this class may override it, and code inside NetSim.Core
    // (the snapshot builder, step 13.3) may call it - but code outside Core (the screens) can't.
    // "virtual" = a default exists (do nothing), so overriding it is optional
    protected internal virtual void SaveSettings(IDictionary<string, string> settings)
    {
        // nothing to save for a plain device
    }

    // Purpose:       Reads this device's own special settings back from a saved network (step 13).
    // Precondition:  receives settings - the device's "bag" of settings from the save, not null (may be empty).
    // Postcondition: returns nothing. Here it reads nothing; a kind that saved settings overrides it and takes them back.
    //                A setting that is missing or broken in the save is skipped and keeps its default value,
    //                so an older save still loads.
    protected internal virtual void LoadSettings(IReadOnlyDictionary<string, string> settings)
    {
        // nothing to load for a plain device
    }

    // Purpose: Changes the device name.
    // Input:   name - the new name.
    // Output:  nothing. Throws DomainException when the name is empty.
    public void Rename(string name)
    {
        Name = Guard.AgainstNullOrWhiteSpace(name, nameof(name));   // check it and keep it clean
    }

    // Purpose: Switches the device on.
    // Input:   nothing.
    // Output:  nothing.
    public void PowerOn()
    {
        OperationalState = DeviceOperationalState.PoweredOn;
    }

    // Purpose: Switches the device off.
    // Input:   nothing.
    // Output:  nothing.
    public void PowerOff()
    {
        OperationalState = DeviceOperationalState.PoweredOff;
    }

    // Purpose: Adds a new port to this device. The ONLY way a port is ever created,
    //          so every port always belongs to exactly one device.
    // Input:   name - the port name (e.g. "FastEthernet0/1"); interfaceType - the port kind.
    // Output:  the new port. Throws DomainException when the name is empty or already used on this device.
    public NetworkInterface AddInterface(string name, InterfaceType interfaceType)
    {
        // Check the name and clean it
        var validatedName = Guard.AgainstNullOrWhiteSpace(name, nameof(name));

        // Two ports on the same device can't have the same name (ignoring upper/lower case).
        // "Any(i => ...)" = is there at least one port in the list for which this is true
        if (_interfaces.Any(i => i.Name.Equals(validatedName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DomainException($"Device '{Name}' already has an interface named '{validatedName}'.");
        }

        // Build the port, with "this" (this device) as its owner
        var networkInterface = new NetworkInterface(validatedName, interfaceType, this);

        // Put it in the list
        _interfaces.Add(networkInterface);

        // Tell whoever listens that a port was added. "?." = only when someone listens
        InterfaceAdded?.Invoke(this, networkInterface);

        // Hand the new port back
        return networkInterface;
    }

    // Purpose: Removes a port from this device.
    // Input:   networkInterface - the port to remove.
    // Output:  true when it was removed, false when it was not on this device.
    //          Throws DomainException when a cable is still plugged into it.
    public bool RemoveInterface(NetworkInterface networkInterface)
    {
        // null is not allowed - throw right away
        ArgumentNullException.ThrowIfNull(networkInterface);

        // A port with a cable in it can't be removed - remove the cable first
        // "Connection is not null" (step 22.2) = a cable is plugged into THIS port (a subinterface reports its physical
        // port's cable in IsConnected - but it holds no cable itself, so it can always be removed)
        if (networkInterface.Connection is not null)
        {
            throw new DomainException(
                $"Interface '{networkInterface.Name}' on device '{Name}' is still connected; remove the connection first.");
        }

        // Take it out of the list. "Remove" returns true when it was found
        var removed = _interfaces.Remove(networkInterface);

        // Removed - tell whoever listens
        if (removed)
        {
            InterfaceRemoved?.Invoke(this, networkInterface);
        }

        // Say whether it was removed
        return removed;
    }
}
