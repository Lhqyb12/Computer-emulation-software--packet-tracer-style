using NetSim.Core.Common;   // EntityId
using NetSim.Core.Networking;   // NetworkInterface (step 17)
using NetSim.Core.Simulation;   // EthernetFrame, IFrameContext (step 17)
using System.Globalization;              // CultureInfo - numbers are written the same way on every computer
using NetSim.Core.Common.Exceptions;     // DomainException
using NetSim.Core.Switching;             // SwitchPortVlanSettings, SwitchPortMode, VlanIds (step 22)

namespace NetSim.Core.Devices;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// A switch - connects devices inside one local network.
// Step 18: it learns which MAC address sits behind which port (MacTable), and passes a frame only out of the right port.
// Step 22: VLANs - its ports are split into groups (Access in one VLAN, or Trunk carrying many with a tag), and a frame
// never leaves its VLAN: the one switch acts like several separate switches.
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

    // ----- The MAC address table (step 18) -----

    // Which MAC address sits behind which of this switch's ports - learned from the frames that pass through it.
    // It is NOT saved with the project (like a real switch, it starts empty and learns again within seconds); only the
    // aging time is saved, because that is a setting
    public MacAddressTable MacTable { get; } = new(MacAddressTable.DefaultCapacity, TimeSpan.FromSeconds(DefaultMacAgingTimeSeconds));

    // Purpose:       What a switch does with a frame that reached it (step 17 - its own answer to NetworkDevice's
    //                abstract ReceiveFrame; step 18 - it learns and decides by its MAC address table; step 22 - VLANs).
    // Precondition:  receives inPort - the port it arrived on; frame - the frame; context - what it may do with it.
    // Postcondition: returns nothing. First the frame's VLAN is found from the port it came in on (step 22):
    //                an Access port -> the port's VLAN (a frame WITH a tag is dropped - a PC never sends one);
    //                a Trunk port   -> the tag's VLAN, or VLAN 1 when it has no tag (dropped when the trunk does not
    //                                  let that VLAN through).
    //                The sender's address is learned (behind inPort, in that VLAN). Then, only among the ports of
    //                that VLAN:
    //                to everyone (broadcast / multicast)            -> sent out of every other such port (flooded);
    //                to an address the table does not know         -> flooded too (the switch does not know where it is);
    //                to an address behind the port it came in on   -> dropped (it is already on that side);
    //                to an address behind another port             -> sent out of THAT port only.
    //                Out of a trunk a frame goes with its VLAN's tag (VLAN 1 without one); out of an Access port, without.
    //                A switch never takes a frame for itself - it only passes frames between the devices around it.
    protected internal override void ReceiveFrame(NetworkInterface inPort, EthernetFrame frame, IFrameContext context)
    {
        // 0. Step 22: which VLAN does the frame belong to? (null = it is dropped - the reason was given)
        var vlan = IncomingVlan(inPort, frame, context);
        if (vlan is null)
            return;

        // 1. LEARN: the sender sits behind the port this frame came in on - in this VLAN
        MacTable.Learn(frame.Source, inPort, context.Now, vlan.Value);

        // 2. To everyone (broadcast), or to a group (multicast): always flood (inside the VLAN). "!IsUnicast" covers both
        if (!frame.Destination.IsUnicast)
        {
            Flood(inPort, frame, vlan.Value, context);
            return;
        }

        // 3. To one device: where is it, in this VLAN? null = the switch does not know yet
        var outPort = MacTable.Lookup(frame.Destination, context.Now, vlan.Value);

        if (outPort is null || !GetPortVlan(outPort).Carries(vlan.Value))
        {
            // Unknown - send it everywhere in the VLAN, the right device will take it. (Also when the learned port was
            // moved to another VLAN since then)
            Flood(inPort, frame, vlan.Value, context);
        }
        else if (ReferenceEquals(outPort, inPort))
        {
            // The destination is on the side the frame came from - it already got it there; sending it back makes no sense
            context.Drop(inPort, frame, "the destination is behind the port it came in on");
        }
        else
        {
            SendOut(outPort, frame, vlan.Value, context);   // known - out of the right port ONLY
        }
    }

    // Purpose:       Step 22 - finds the VLAN of a frame that came in on a port.
    // Precondition:  receives inPort, frame, context.
    // Postcondition: returns the VLAN; or null after dropping the frame with the reason (a tag on an Access port, or a
    //                VLAN the trunk does not let through).
    private int? IncomingVlan(NetworkInterface inPort, EthernetFrame frame, IFrameContext context)
    {
        var settings = GetPortVlan(inPort);

        if (settings.Mode == SwitchPortMode.Access)
        {
            // A PC never sends a tag - a tagged frame here means a trunk is plugged into an Access port
            if (frame.VlanTag is { } tag)
            {
                context.Drop(inPort, frame, $"a tagged frame (VLAN {tag}) arrived on an access port - make this port a trunk");
                return null;
            }

            return settings.AccessVlan;
        }

        // A trunk: the tag says the VLAN; no tag = the native VLAN 1. "??" = the tag, or else VLAN 1
        var vlan = frame.VlanTag ?? VlanIds.Default;
        if (!settings.Allowed.Contains(vlan))
        {
            context.Drop(inPort, frame, $"VLAN {vlan} is not allowed on this trunk");
            return null;
        }

        return vlan;
    }

    // Purpose:       Floods a frame inside its VLAN - sends it out of every other port of that VLAN that is on and has a
    //                cable.
    // Precondition:  receives inPort - the port it came in on (it is not sent back there); frame; vlan; context.
    // Postcondition: returns nothing - the frame was sent out of every such port; when there is none, it was dropped.
    private void Flood(NetworkInterface inPort, EthernetFrame frame, int vlan, IFrameContext context)
    {
        // Did the frame go out anywhere?
        bool sent = false;

        // Every port of this switch...
        foreach (var port in Interfaces)
        {
            // ...except the one the frame came in on (sending it back there would only make a loop), only ports that are
            // turned on and have a cable plugged in, and (step 22) only ports of the frame's VLAN
            if (!ReferenceEquals(port, inPort) && port.IsEnabled && port.IsConnected && GetPortVlan(port).Carries(vlan))
            {
                SendOut(port, frame, vlan, context);   // out it goes
                sent = true;
            }
        }

        // No other port to send it to - the frame can't go anywhere
        if (!sent)
        {
            context.Drop(inPort, frame, vlan == VlanIds.Default
                ? "the switch has no other connected port"
                : $"the switch has no other connected port in VLAN {vlan}");
        }
    }

    // Purpose:       Step 22 - sends a frame out of a port with the right tag: a trunk -> the VLAN's tag (none for VLAN 1,
    //                the native VLAN); an Access port -> no tag (the PC must never see one).
    // Precondition:  receives port - a port that carries the VLAN; frame; vlan; context.
    // Postcondition: returns nothing - the frame (or its re-tagged copy, with the same id) is on its way.
    private void SendOut(NetworkInterface port, EthernetFrame frame, int vlan, IFrameContext context)
    {
        int? tag = GetPortVlan(port).Mode == SwitchPortMode.Trunk && vlan != VlanIds.Default ? vlan : null;
        context.Send(port, frame.WithVlanTag(tag));
    }

    // ----- VLANs of the ports (step 22) -----

    // The VLAN settings of the ports that are NOT the default (Access in VLAN 1), found by the port's name (the name stays
    // the same when the project is saved and opened again). A port that is not here has the default
    private readonly Dictionary<string, SwitchPortVlanSettings> _portVlans = new(StringComparer.Ordinal);

    // Purpose:       Gives a port's VLAN settings.
    // Precondition:  receives port - one of this switch's ports.
    // Postcondition: returns its settings (Access in VLAN 1 when it was never changed).
    public SwitchPortVlanSettings GetPortVlan(NetworkInterface port)
    {
        ArgumentNullException.ThrowIfNull(port);   // null is not allowed

        // "TryGetValue" = is it in the dictionary? If not -> the default
        return _portVlans.TryGetValue(port.Name, out var settings) ? settings : SwitchPortVlanSettings.Default;
    }

    // Purpose:       Changes a port's VLAN settings.
    // Precondition:  receives port - one of this switch's ports; settings - the new settings.
    // Postcondition: returns nothing. The port uses the new settings, and the MAC table forgot what it learned behind
    //                that port (it belongs to another VLAN now). Throws DomainException when the port is not this switch's.
    public void SetPortVlan(NetworkInterface port, SwitchPortVlanSettings settings)
    {
        ArgumentNullException.ThrowIfNull(port);       // null is not allowed
        ArgumentNullException.ThrowIfNull(settings);

        if (!ReferenceEquals(port.Device, this))
            throw new DomainException($"{port.Name} is not a port of {Name}.");

        // The default is not stored - a short dictionary, and a short save
        if (settings.Mode == SwitchPortMode.Access && settings.AccessVlan == VlanIds.Default)
            _portVlans.Remove(port.Name);
        else
            _portVlans[port.Name] = settings;

        MacTable.RemovePort(port);   // what was learned behind it belonged to its old VLAN
    }

    // ----- The switch's own settings (step 13) -----

    // The name this setting has inside the saved settings "bag". "const" = a fixed text; "private" = only this class uses it
    private const string MacAgingTimeKey = "MacAgingTimeSeconds";
    private const string PortVlansKey = "PortVlans";   // step 22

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

        MacAgingTimeSeconds = seconds;                           // keep the new value
        MacTable.AgingTime = TimeSpan.FromSeconds(seconds);      // step 18: the table uses it from now on
    }

    // Purpose:       Writes the switch's own settings into the save (step 13 - its own answer to NetworkDevice's virtual method).
    // Precondition:  receives settings - the device's settings "bag" in the save, not null.
    // Postcondition: returns nothing. The bag now has "MacAgingTimeSeconds" = the number as text, e.g. "300"; and (step
    //                22) "PortVlans" = the ports that are not Access in VLAN 1, e.g. "FastEthernet0/1=a:10;FastEthernet0/24=t:all".
    protected internal override void SaveSettings(IDictionary<string, string> settings)
    {
        // "CultureInfo.InvariantCulture" = write the number in the same plain way on every computer,
        // whatever language Windows is set to
        settings[MacAgingTimeKey] = MacAgingTimeSeconds.ToString(CultureInfo.InvariantCulture);

        // Step 22: "port name=settings", separated by ";" (a port name never holds "=" or ";")
        settings[PortVlansKey] = string.Join(";", _portVlans.Select(p => $"{p.Key}={p.Value.ToSettingsText()}"));
    }

    // Purpose:       Reads the switch's own settings back from the save (step 13).
    // Precondition:  receives settings - the device's settings "bag" from the save, not null (may be empty).
    // Postcondition: returns nothing. MacAgingTimeSeconds has the saved value; when it is missing, not a number,
    //                or 0 or less, it keeps its default (300). Step 22: the ports' VLAN settings are the saved ones (all
    //                ports Access in VLAN 1 when missing); a damaged part, or one for a port this switch does not have, is
    //                skipped.
    protected internal override void LoadSettings(IReadOnlyDictionary<string, string> settings)
    {
        // Is the setting in the bag, AND is its text a whole number, AND is that number above 0?
        // "NumberStyles.Integer" = a plain whole number; the result goes into "seconds"
        if (settings.TryGetValue(MacAgingTimeKey, out var text)
            && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            && seconds > 0)
        {
            SetMacAgingTime(seconds);   // take the saved value (step 18: through SetMacAgingTime, so the table gets it too)
        }

        // Step 22: the ports' VLANs. "?? """ = nothing saved (a project from before step 22) -> every port stays default
        _portVlans.Clear();
        settings.TryGetValue(PortVlansKey, out var vlans);
        foreach (var part in (vlans ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            // "FastEthernet0/1=a:10" -> the name and the settings
            var equals = part.IndexOf('=');
            if (equals <= 0)
                continue;

            var portName = part[..equals];
            if (Interfaces.Any(p => p.Name == portName) &&
                SwitchPortVlanSettings.TryParseSettingsText(part[(equals + 1)..], out var portSettings))
            {
                _portVlans[portName] = portSettings!;
            }
        }
    }
}
