using NetSim.Core.Devices;       // NetworkDevice
using NetSim.Core.Networking;    // NetworkInterface, IPv4Address, MacAddress
using NetSim.Core.Simulation;    // IFrameSender, IFrameContext, Ipv4Packet, HostNextHopResolver

namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25.2: what EVERY dynamic routing protocol has in common - a program inside a router that talks to the neighbor
// routers, and learns from them which networks exist and how to reach them.
//   - It works only on the networks the user turned it on for (like the "network" command on a Cisco router): in such a
//     network the router both TALKS the protocol and TELLS the others about the network.
//   - It gets every tick of the clock, every message of its own kind, and it gives lines to the routing table.
// 🧩 ABSTRACTION + POLYMORPHISM: the router holds a list of RoutingProtocol objects and never asks which kind each one is.
// RIP (RipProcess) is the first kind; OSPF (step 25.5) will be the second - and the router and the table will not change.
// THREADS: used only on the thread that owns the network (the UI thread).
// "abstract" = nobody builds a plain RoutingProtocol - only its kinds
public abstract class RoutingProtocol
{
    // The networks the protocol is turned on for, in the order they were turned on
    private readonly List<NetworkPrefix> _enabledNetworks = [];

    // Purpose:       Builds the common part.
    // Precondition:  receives device - the router this protocol runs on (not null).
    // Postcondition: returns nothing (a constructor) - turned on for no network. "protected" = only its kinds call it
    protected RoutingProtocol(NetworkDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);   // null is not allowed
        Device = device;
    }

    // The router this protocol runs on
    protected NetworkDevice Device { get; }

    // Which kind of routing table line this protocol gives - the kind knows its letter and how much it is trusted
    public abstract RouteKind Kind { get; }

    // The protocol's name, e.g. "RIP"
    public abstract string Name { get; }

    // The group address its messages are sent to ("all the routers that talk this protocol on this cable")
    public abstract IPv4Address GroupAddress { get; }

    // What it learned so far
    public abstract IReadOnlyCollection<LearnedRoute> Routes { get; }

    // Step 25.7: do its lines have an age worth showing ("heard 3 s ago")? RIP's do; OSPF works its lines out again all
    // the time, so they have none. "virtual" = a kind may give another answer
    public virtual bool ShowsAge => false;

    // The networks it is turned on for (read only - change them with Enable / Disable)
    public IReadOnlyList<NetworkPrefix> EnabledNetworks => _enabledNetworks;

    // Is it turned on at all?
    public bool IsRunning => _enabledNetworks.Count > 0;

    // Purpose:       One tick of the clock - the protocol sends what it is time to send.
    // Precondition:  receives now - the simulation time; sender - what puts frames on the cables.
    // Postcondition: returns nothing.
    public abstract void OnTick(TimeSpan now, IFrameSender sender);

    // Purpose:       Handles one message of this protocol that reached the router.
    // Precondition:  receives inPort - the port it came in on; packet - the IP packet with the message; context - the
    //                time, and what the router may do.
    // Postcondition: returns nothing - the learned routes are up to date.
    public abstract void Receive(NetworkInterface inPort, Ipv4Packet packet, IFrameContext context);

    // Purpose:       Forgets everything that was learned, and starts again (e.g. IP routing was turned off).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - no learned routes; the networks it is turned on for stay.
    public abstract void Reset();

    // Purpose:       What a kind does when the protocol was turned on / off for a network.
    // Precondition:  receives prefix - the network; enabled - true = turned on now, false = turned off now.
    // Postcondition: returns nothing. "protected" = only this class and its kinds call it
    protected abstract void OnNetworkChanged(NetworkPrefix prefix, bool enabled);

    // Purpose:       Turns the protocol on for one network.
    // Precondition:  receives prefix.
    // Postcondition: returns true when it was turned on now, false when it already was.
    public bool Enable(NetworkPrefix prefix)
    {
        if (_enabledNetworks.Contains(prefix))
            return false;

        _enabledNetworks.Add(prefix);
        OnNetworkChanged(prefix, enabled: true);
        return true;
    }

    // Purpose:       Turns the protocol off for one network.
    // Precondition:  receives prefix.
    // Postcondition: returns true when it was turned off now, false when it was not on.
    public bool Disable(NetworkPrefix prefix)
    {
        if (!_enabledNetworks.Remove(prefix))
            return false;

        OnNetworkChanged(prefix, enabled: false);
        return true;
    }

    // Purpose:       Does the protocol work on a port right now?
    // Precondition:  receives port - one of the router's ports.
    // Postcondition: returns true when the port works (address, on, cable) and the protocol is on for its network.
    public bool IsActiveOn(NetworkInterface port) =>
        NetworkPrefix.OfPort(port) is { } prefix && _enabledNetworks.Contains(prefix) && WorkingPorts().Contains(port);

    // Purpose:       Is a frame's destination the group of this protocol, on a port where it works? (The router then
    //                takes the frame, although it is not addressed to the port's own MAC address.)
    // Precondition:  receives port - where the frame came in; destination - the frame's destination MAC address.
    // Postcondition: returns true when the router should take it.
    public bool ListensTo(NetworkInterface port, MacAddress destination) =>
        destination == MacAddress.ForMulticast(GroupAddress) && IsActiveOn(port);

    // Purpose:       The router's ports that can send IP right now.
    // Precondition:  receives nothing.
    // Postcondition: returns them (address, MAC address, on, with a cable).
    protected List<NetworkInterface> WorkingPorts() => HostNextHopResolver.UsablePorts(Device.Interfaces);

    // Purpose:       Writes the networks as one text for the saved settings.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "10.0.0.0/24;192.168.1.0/24" ("" when there are none). Learned routes are NOT saved -
    //                a router learns them again, like a real one that was just turned on.
    public string ToSettingsText() => string.Join(";", _enabledNetworks);

    // Purpose:       Reads the networks back from their saved text (ToSettingsText).
    // Precondition:  receives text - the saved text, or null.
    // Postcondition: returns nothing - the protocol is on for exactly the networks that could be read (damaged parts are
    //                skipped), and nothing is learned yet.
    public void LoadSettingsText(string? text)
    {
        _enabledNetworks.Clear();
        Reset();

        // "RemoveEmptyEntries" = "" or ";;" give no parts
        foreach (var part in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (NetworkPrefix.TryParse(part, out var prefix))
                Enable(prefix);
        }
    }
}
