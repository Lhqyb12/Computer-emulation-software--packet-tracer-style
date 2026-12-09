using NetSim.Core.Common;   // EntityId
using NetSim.Core.Networking;   // NetworkInterface (step 17)
using NetSim.Core.Simulation;   // EthernetFrame, IFrameContext (step 17)
using System.Globalization;              // CultureInfo - numbers are written the same way on every computer
using NetSim.Core.Common.Exceptions;     // DomainException

namespace NetSim.Core.Devices;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// A switch - connects devices inside one local network.
// Its MAC address table and VLANs are added later (Part 4).
// ": NetworkDevice" = it is a network device (not an end device - it passes traffic between others)
public class Switch : NetworkDevice
{
    // Purpose: Builds a new Switch with a new id.
    // Input:   name - the device name.
    // Output:  none (a constructor). Passes the name and DeviceType.Switch on to NetworkDevice
    public Switch(string name)
        : base(name, DeviceType.Switch)
    {
    }

    // Purpose: Builds a Switch with a saved id - only for loading a saved network.
    // Input:   id - the saved id; name - the device name.
    // Output:  none (a constructor). "internal" = only code inside NetSim.Core (the device factory) can call it
    internal Switch(EntityId id, string name)
        : base(id, name, DeviceType.Switch)
    {
    }


    // Purpose:       Says what a switch does in a network (step 12 - its own answer to NetworkDevice's abstract question).
    // Precondition:  receives nothing.
    // Postcondition: returns the switch's sentence, shown under its name in the Device Properties panel.
    public override string RoleDescription =>
        "Switch - connects devices inside one local network and passes data between its ports by MAC address.";

    // Purpose:       Says that a switch's ports have no IPv4 addresses (step 12).
    // Precondition:  receives nothing.
    // Postcondition: returns false - the switch passes frames by MAC address only and never needs an IP address,
    //                so the Device Properties panel hides its IP SETTINGS section.
    // "override" = replaces NetworkDevice's default answer (true) - the only device kind that does
    public override bool CanHaveIPv4Address => false;

    // Purpose:       What a switch does with a frame that reached it (step 17 - its own answer to NetworkDevice's
    //                abstract ReceiveFrame).
    // Precondition:  receives inPort - the port it arrived on; frame - the frame; context - what it may do with it.
    // Postcondition: returns nothing. The frame was sent out of EVERY other port that is on and has a cable ("flooding");
    //                when there is no such port, it was dropped. A switch never takes a frame for itself - it only passes
    //                frames between the devices around it.
    // Step 18 makes it smarter: it will LEARN which MAC address sits behind which port, and send a frame only out of the
    // right port - flooding is what a switch does when it does not know yet (and always for broadcast)
    protected internal override void ReceiveFrame(NetworkInterface inPort, EthernetFrame frame, IFrameContext context)
    {
        // Did the frame go out anywhere?
        bool sent = false;

        // Every port of this switch...
        foreach (var port in Interfaces)
        {
            // ...except the one the frame came in on (sending it back there would only make a loop), and only ports that
            // are turned on and have a cable plugged in
            if (!ReferenceEquals(port, inPort) && port.IsEnabled && port.IsConnected)
            {
                context.Send(port, frame);   // out it goes
                sent = true;
            }
        }

        // No other port to send it to - the frame can't go anywhere
        if (!sent)
        {
            context.Drop(inPort, frame, "the switch has no other connected port");
        }
    }

    // ----- The switch's own settings (step 13) -----

    // The name this setting has inside the saved settings "bag". "const" = a fixed text; "private" = only this class uses it
    private const string MacAgingTimeKey = "MacAgingTimeSeconds";

    // The default aging time on a real Cisco switch: 300 seconds (5 minutes)
    public const int DefaultMacAgingTimeSeconds = 300;

    // How many seconds the switch remembers a MAC address that it has not heard from again.
    // Used by MAC learning (step 18). "private set" = only this class changes it (through SetMacAgingTime)
    public int MacAgingTimeSeconds { get; private set; } = DefaultMacAgingTimeSeconds;

    // Purpose:       Changes how long the switch remembers a MAC address.
    // Precondition:  receives seconds - the new time, above 0.
    // Postcondition: returns nothing. MacAgingTimeSeconds holds the new value.
    //                Throws DomainException when seconds is 0 or less.
    public void SetMacAgingTime(int seconds)
    {
        // A time of 0 or less makes no sense - stop with a clear error
        if (seconds <= 0)
        {
            throw new DomainException("The MAC aging time must be above 0 seconds.");
        }

        MacAgingTimeSeconds = seconds;   // keep the new value
    }

    // Purpose:       Writes the switch's own settings into the save (step 13 - its own answer to NetworkDevice's virtual method).
    // Precondition:  receives settings - the device's settings "bag" in the save, not null.
    // Postcondition: returns nothing. The bag now has "MacAgingTimeSeconds" = the number as text, e.g. "300".
    protected internal override void SaveSettings(IDictionary<string, string> settings)
    {
        // "CultureInfo.InvariantCulture" = write the number in the same plain way on every computer,
        // whatever language Windows is set to
        settings[MacAgingTimeKey] = MacAgingTimeSeconds.ToString(CultureInfo.InvariantCulture);
    }

    // Purpose:       Reads the switch's own settings back from the save (step 13).
    // Precondition:  receives settings - the device's settings "bag" from the save, not null (may be empty).
    // Postcondition: returns nothing. MacAgingTimeSeconds has the saved value; when it is missing, not a number,
    //                or 0 or less, it keeps its default (300).
    protected internal override void LoadSettings(IReadOnlyDictionary<string, string> settings)
    {
        // Is the setting in the bag, AND is its text a whole number, AND is that number above 0?
        // "NumberStyles.Integer" = a plain whole number; the result goes into "seconds"
        if (settings.TryGetValue(MacAgingTimeKey, out var text)
            && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            && seconds > 0)
        {
            MacAgingTimeSeconds = seconds;   // take the saved value
        }
    }
}
