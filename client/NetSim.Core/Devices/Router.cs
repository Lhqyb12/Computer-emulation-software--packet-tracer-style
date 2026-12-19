using NetSim.Core.Common;       // EntityId
using NetSim.Core.Networking;   // NetworkInterface (step 17)
using NetSim.Core.Routing;      // RoutingTable, StaticRoute (step 21)
using NetSim.Core.Switching;    // VlanIds (step 22.2)
using NetSim.Core.Dhcp;         // DhcpServer, DhcpPool (step 23)
using System.Globalization;     // CultureInfo (step 22.2)
using NetSim.Core.Common.Exceptions;   // DomainException (step 22.2)
using NetSim.Core.Simulation;   // EthernetFrame, IFrameContext (step 17)

namespace NetSim.Core.Devices;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// A router - connects different networks and passes packets between them (step 21: by its routing table).
// ": NetworkDevice" = it is a network device (not an end device - it passes traffic between others);
// "IIpDevice" = it sends and receives IP packets (step 20) - and so it also finds MAC addresses with ARP (step 19)
public class Router : NetworkDevice, IIpDevice
{
    // Step 20: the TTL every IP packet of a router starts with - 255, like a Cisco router
    public const int DefaultTtl = 255;

    // Step 21: the router's routing table - its connected networks (worked out from its ports) and the static routes the
    // user added (saved with the project)
    public RoutingTable Routing { get; } = new();

    // Step 20: the router's IP code - the SAME class the end devices use (🧩 composition) - and, inside it, its ARP code.
    // A router answers pings to the address of each of its ports: it is the default gateway the PCs check with ping.
    // Step 21: it is built with the routing table as its rule for "where does it go first?" (see BuildIp)
    public IpHandler Ip { get; }

    // Step 19: the router's ARP code and ARP table - the one inside its IP code. A router answers ARP questions about the
    // address of each of its ports: it is the default gateway the PCs ask about
    public ArpHandler Arp => Ip.Arp;

    // Purpose: Builds a new Router with a new id.
    // Input:   name - the device name.
    // Output:  none (a constructor). Passes the name and DeviceType.Router on to NetworkDevice
    public Router(string name)
        : base(name, DeviceType.Router)
    {
        Ip = BuildIp();   // step 21
        DhcpServer = BuildDhcpServer();   // step 23
    }

    // Purpose: Builds a Router with a saved id - only for loading a saved network.
    // Input:   id - the saved id; name - the device name.
    // Output:  none (a constructor). "internal" = only code inside NetSim.Core (the device factory) can call it
    internal Router(EntityId id, string name)
        : base(id, name, DeviceType.Router)
    {
        Ip = BuildIp();   // step 21
        DhcpServer = BuildDhcpServer();   // step 23
    }

    // Purpose:       Step 21 - builds the router's IP code, with the routing table as its "where first?" rule. (A property
    //                can't be built from another property of the same object before the constructor runs, so both
    //                constructors call this.)
    // Precondition:  receives nothing. Routing is already built.
    // Postcondition: returns the IP code: TTL 255, routing by the table.
    private IpHandler BuildIp() => new(DefaultTtl, Routing);

    // Purpose:       Step 23 - builds the router's DHCP server and lets it listen on UDP port 67 (both constructors call
    //                it, after BuildIp).
    // Precondition:  receives nothing. Ip is already built.
    // Postcondition: returns the DHCP server (no pools yet).
    private DhcpServer BuildDhcpServer()
    {
        var server = new DhcpServer(Ip);
        Ip.ListenOnUdp(UdpPorts.DhcpServer, server);
        return server;
    }

    // Step 23: the router's DHCP server - it hands out addresses from its pools (saved with the project) to the PCs in
    // the networks of its ports (and subinterfaces)
    public DhcpServer DhcpServer { get; }


    // Purpose:       Says what a router does in a network (step 12 - its own answer to NetworkDevice's abstract question).
    // Precondition:  receives nothing.
    // Postcondition: returns the router's sentence, shown under its name in the Device Properties panel.
    // A router does NOT override CanHaveIPv4Address (true - one address per port) or UsesDefaultGateway (false - it is
    // the gateway of the others), so it keeps NetworkDevice's answers to both
    public override string RoleDescription =>
        "Router - connects different networks and passes data between them. It is the default gateway of the devices in each network.";

    // Purpose:       What a router does with a frame that reached it (step 17 - its own answer to NetworkDevice's
    //                abstract ReceiveFrame).
    // Precondition:  receives inPort - the port it arrived on; frame - the frame; context - what it may do with it.
    // Postcondition: returns nothing. A frame with a VLAN tag belongs to the subinterface of its VLAN (step 22.2) - it is
    //                dropped when this port has none. A frame for another device is
    //                dropped. A frame addressed to THIS port's MAC address
    //                or to everyone (broadcast):
    //                - an ARP message -> the ARP code (step 19 - it answers a question about this port's address and
    //                  ignores the rest); then letters that waited for that answer go out (step 20);
    //                - an IP packet for one of the router's own addresses -> the IP code (step 20 - it answers a ping);
    //                - an IP packet for another address -> passed on by the routing table (step 21) - or dropped while
    //                  IP routing is turned off;
    //                - anything else is taken.
    // Unlike a switch, a router NEVER floods a frame to its other ports - and it does not pass on broadcasts at all: that
    // is exactly what separates two networks (so an ARP question never leaves its own network). A packet it passes on
    // goes in a NEW frame, with new MAC addresses, and 1 off the TTL
    protected internal override void ReceiveFrame(NetworkInterface inPort, EthernetFrame frame, IFrameContext context)
    {
        // Step 22.2: a frame with a VLAN tag came in on a trunk ("router on a stick"): it belongs to the SUBINTERFACE of
        // that VLAN on this port - from here on it is handled as if it came in on that subinterface, without the tag.
        // (Step 22 dropped every tagged frame; now only a VLAN with no subinterface is dropped.)
        // "is { } tag" = it has a tag - keep it in "tag"
        if (frame.VlanTag is { } tag)
        {
            var subinterface = Interfaces.FirstOrDefault(p => ReferenceEquals(p.Parent, inPort) && p.SubinterfaceVlan == tag);

            if (subinterface is null)
            {
                context.Drop(inPort, frame, $"VLAN {tag} has no subinterface on {inPort.ShortName}");
                return;
            }

            if (!subinterface.IsEnabled)
            {
                context.Drop(inPort, frame, $"the subinterface {subinterface.ShortName} is turned off");
                return;
            }

            inPort = subinterface;           // the virtual port it belongs to
            frame = frame.WithVlanTag(null); // the tag's job is done (the same frame, same id)
        }

        // For another device -> not the router's business
        if (!frame.IsBroadcast && frame.Destination != inPort.MacAddress)
        {
            context.Drop(inPort, frame, "not addressed to this router port");
            return;
        }

        // Step 19: an ARP message inside? The ARP code decides (answer / remember / ignore) - and it never sends anything
        // out of another port, so the question stays in this network
        if (frame.Payload is ArpPacket arp)
        {
            Arp.Receive(inPort, frame, arp, context);
            Ip.SendWaiting(context.Now, context);   // step 20: it may have brought a MAC address a letter waits for
            return;
        }

        // Step 20: an IP packet inside? For one of the router's own addresses -> the IP code (e.g. it answers a ping).
        // Step 21: for another address ("false") -> route it - unless IP routing is turned off ("no ip routing")
        if (frame.Payload is Ipv4Packet packet)
        {
            if (Ip.Receive(inPort, frame, packet, context))
                return;

            if (IpRoutingEnabled)
                Ip.Forward(inPort, frame, packet, context);
            else
                context.Drop(inPort, frame, "IP routing is turned off on this router - it does not pass packets on");
            return;
        }

        // Anything else for this port, or for everyone -> take it
        context.Accept(inPort, frame);
    }

    // ----- Subinterfaces - "router on a stick" (step 22.2) -----

    // The most subinterfaces one router may have
    public const int MaxSubinterfaces = 32;

    // The router's subinterfaces (virtual ports), in the order they were added
    public IEnumerable<NetworkInterface> Subinterfaces => Interfaces.Where(p => p.IsSubinterface);

    // Purpose:       Adds a subinterface: a virtual port for one VLAN on a physical port, named like on Cisco - the port's
    //                name, a dot, and the VLAN number (e.g. "GigabitEthernet0/0.10").
    // Precondition:  receives parent - one of this router's physical Ethernet ports; vlan - the VLAN (1 to 4094).
    // Postcondition: returns the new subinterface (no IP address yet - it gets one like any port). Throws DomainException,
    //                with a clear reason, when the port is not this router's / not Ethernet / a subinterface itself, the
    //                VLAN is not valid, the subinterface already exists, or the router already has MaxSubinterfaces.
    public NetworkInterface AddSubinterface(NetworkInterface parent, int vlan)
    {
        ArgumentNullException.ThrowIfNull(parent);   // null is not allowed

        if (!ReferenceEquals(parent.Device, this))
            throw new DomainException($"{parent.Name} is not a port of {Name}.");

        if (parent.IsSubinterface || !parent.SupportsEthernet)
            throw new DomainException($"{parent.Name} can't hold subinterfaces - pick an Ethernet port.");

        VlanIds.Check(vlan);

        var name = $"{parent.Name}.{vlan.ToString(CultureInfo.InvariantCulture)}";
        if (Interfaces.Any(p => p.Name == name))
            throw new DomainException($"{name} already exists.");

        if (Subinterfaces.Count() >= MaxSubinterfaces)
            throw new DomainException($"A router holds at most {MaxSubinterfaces} subinterfaces.");

        // A new port of the same kind, made a subinterface of the physical one (same MAC address)
        var subinterface = AddInterface(name, parent.InterfaceType);
        subinterface.MakeSubinterfaceOf(parent, vlan);
        return subinterface;
    }

    // Purpose:       Removes a subinterface (and so its IP address, and its routing table line).
    // Precondition:  receives subinterface - one of this router's subinterfaces.
    // Postcondition: returns true when it was removed; the ARP lines learned on it are forgotten. Throws DomainException
    //                when it is not a subinterface of this router (a physical port can't be removed).
    public bool RemoveSubinterface(NetworkInterface subinterface)
    {
        ArgumentNullException.ThrowIfNull(subinterface);   // null is not allowed

        if (!ReferenceEquals(subinterface.Device, this) || !subinterface.IsSubinterface)
            throw new DomainException($"{subinterface.Name} is not a subinterface of {Name}.");

        Arp.Cache.RemovePort(subinterface);   // what was learned through it means nothing now
        return RemoveInterface(subinterface);
    }

    // Purpose:       After loading a saved router: every port whose name is "<port>.<number>" becomes again a subinterface
    //                of that port (the name says it all, so nothing else had to be saved).
    // Precondition:  receives nothing. All the saved ports were added already.
    // Postcondition: returns nothing - the subinterfaces are linked to their physical ports; a name whose port is
    //                missing, or whose number is not a VLAN, is left as it is.
    private void LinkSavedSubinterfaces()
    {
        foreach (var port in Interfaces.Where(p => !p.IsSubinterface).ToList())
        {
            var dot = port.Name.LastIndexOf('.');
            if (dot <= 0)
                continue;   // a normal port name

            var parent = Interfaces.FirstOrDefault(p => p.Name == port.Name[..dot] && !p.IsSubinterface);
            if (parent is not null &&
                int.TryParse(port.Name[(dot + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var vlan) &&
                VlanIds.IsValid(vlan))
            {
                port.MakeSubinterfaceOf(parent, vlan);
            }
        }
    }

    // ----- Static routes (step 21) -----

    // Purpose:       Adds a static route to the routing table.
    // Precondition:  receives route - a checked route (StaticRoute.Create).
    // Postcondition: returns nothing - the route is in the table. Throws DomainException, with a clear reason, when it
    //                is already there, the table is full, or the next hop is one of this router's own addresses.
    public void AddStaticRoute(StaticRoute route) => Routing.AddStatic(route, Interfaces);

    // Purpose:       Removes a static route from the routing table.
    // Precondition:  receives route.
    // Postcondition: returns true when it was there (and is gone now).
    public bool RemoveStaticRoute(StaticRoute route) => Routing.RemoveStatic(route);

    // ----- The router's own settings (step 13) -----

    // The names these settings have inside the saved settings "bag". "const" = a fixed text; "private" = only this class uses it
    private const string IpRoutingKey = "IpRouting";
    private const string StaticRoutesKey = "StaticRoutes";   // step 21
    private const string DhcpPoolsKey = "DhcpPools";         // step 23

    // true = the router passes packets between networks (the normal state). On a real Cisco router the command
    // "no ip routing" turns it off. Step 21: while it is off, the router does not pass packets on (it still answers
    // pings to its own addresses). "private set" = everyone can read it, only this class changes it (through SetIpRouting)
    public bool IpRoutingEnabled { get; private set; } = true;

    // Purpose:       Turns routing between networks on or off.
    // Precondition:  receives enabled - true to turn it on, false to turn it off.
    // Postcondition: returns nothing. IpRoutingEnabled now holds the new value.
    public void SetIpRouting(bool enabled) => IpRoutingEnabled = enabled;   // keep the new value

    // Purpose:       Writes the router's own settings into the save (step 13 - its own answer to NetworkDevice's virtual method).
    // Precondition:  receives settings - the device's settings "bag" in the save, not null.
    // Postcondition: returns nothing. The bag now has "IpRouting" = "true" or "false", and (step 21) "StaticRoutes" =
    //                the static routes as one text, e.g. "172.16.0.0/24>10.0.0.2".
    // "override" = replaces NetworkDevice's empty version
    protected internal override void SaveSettings(IDictionary<string, string> settings)
    {
        // "? :" = if routing is on write "true", otherwise "false"
        settings[IpRoutingKey] = IpRoutingEnabled ? "true" : "false";
        settings[StaticRoutesKey] = Routing.ToSettingsText();   // step 21
        settings[DhcpPoolsKey] = string.Join(";", DhcpServer.Pools.Select(p => p.ToSettingsText()));   // step 23
    }

    // Purpose:       Reads the router's own settings back from the save (step 13).
    // Precondition:  receives settings - the device's settings "bag" from the save, not null (may be empty).
    // Postcondition: returns nothing. IpRoutingEnabled has the saved value; when it is missing or not "true"/"false",
    //                it keeps its default (true). Step 21: the static routes are the saved ones (none when missing; a
    //                damaged route is skipped). Step 22.2: saved ports named "<port>.<VLAN>" become subinterfaces again.
    //                Step 23: the DHCP pools are the saved ones (a damaged one is skipped).
    protected internal override void LoadSettings(IReadOnlyDictionary<string, string> settings)
    {
        // "TryGetValue" = is the setting in the bag? If yes, its text goes into "text".
        // "bool.TryParse" = does the text mean true or false? If yes, the answer goes into "enabled".
        // "&&" = both must succeed, otherwise skip and keep the default
        if (settings.TryGetValue(IpRoutingKey, out var text) && bool.TryParse(text, out var enabled))
        {
            IpRoutingEnabled = enabled;   // take the saved value
        }

        // Step 21: the static routes ("?" = null when the bag has none - then the table has none)
        settings.TryGetValue(StaticRoutesKey, out var routes);
        Routing.LoadSettingsText(routes);

        // Step 22.2: the saved ports named like "GigabitEthernet0/0.10" are subinterfaces again
        LinkSavedSubinterfaces();

        // Step 23: the DHCP pools (a damaged one is skipped; none when the bag has none)
        settings.TryGetValue(DhcpPoolsKey, out var pools);
        var loadedPools = new List<DhcpPool>();
        foreach (var part in (pools ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (DhcpPool.TryParseSettingsText(part, out var pool))
                loadedPools.Add(pool!);
        }
        DhcpServer.ReplacePools(loadedPools);
    }
}
