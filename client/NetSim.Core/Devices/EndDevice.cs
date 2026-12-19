using NetSim.Core.Common;       // EntityId
using NetSim.Core.Networking;   // NetworkInterface (step 17)
using NetSim.Core.Simulation;   // EthernetFrame, IFrameContext (step 17)
using NetSim.Core.Dhcp;         // DhcpClients (step 23)
using NetSim.Core.Dns;          // DnsResolver (step 24)
using NetSim.Core.Common.Exceptions;   // DomainException (step 24)
using NetSim.Core.Web;          // WebBrowser (step 25)

namespace NetSim.Core.Devices;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// The base of the "end" devices - the ones at the edge of the network that use it (PC, laptop, server),
// as opposed to devices that pass traffic between others (router, switch).
// "abstract" = nobody builds a plain EndDevice; ": NetworkDevice" = it is a network device;
// "IIpDevice" = it sends and receives IP packets - it can ping and answer a ping (step 20) - and so it also finds MAC
// addresses with ARP (IIpDevice is built on IArpDevice, step 19)
public abstract class EndDevice : NetworkDevice, IIpDevice
{
    // Step 20: the TTL every IP packet of an end device starts with - 128, like Windows
    public const int DefaultTtl = 128;

    // Step 20: this device's IP code - and, inside it, its ARP code and ARP table (step 19).
    // 🧩 Composition - the device HAS an IpHandler, which HAS an ArpHandler (the router has the same two)
    public IpHandler Ip { get; } = new(DefaultTtl);

    // Step 19: the ARP code - the one inside the IP code ("=>" = read it from there each time; there is only one)
    public ArpHandler Arp => Ip.Arp;

    // Step 23: the device's DHCP clients - one for each port set to "DHCP" (get the address automatically). They listen
    // on UDP port 68 of this device's IP code
    public DhcpClients Dhcp { get; }

    // Step 24: the device's DNS client - turns a name into an address (its DNS cache, or a question to its DNS
    // server). It listens on UDP port 49152 for the answers
    public DnsResolver Dns { get; }

    // Step 25: the device's web browser - opens a page from a web server (DNS, then a TCP connection to port 80, then
    // HTTP). One page at a time; what it opened is not saved
    public WebBrowser Browser { get; }

    // Purpose: Builds a new end device with a new id.
    // Input:   name - the device name; deviceType - Pc, Laptop or Server.
    // Output:  none (a constructor). ": base(...)" = pass both on to NetworkDevice
    protected EndDevice(string name, DeviceType deviceType)
        : base(name, deviceType)
    {
        Dhcp = BuildDhcp();   // step 23
        Dns = BuildDns();     // step 24
        Browser = new WebBrowser(Ip, Dns);   // step 25: after Dns - it turns names into addresses with it
    }

    // Purpose: Builds an end device with a saved id - only for loading a saved network.
    // Input:   id - the saved id; name - the device name; deviceType - its kind.
    // Output:  none (a constructor).
    protected EndDevice(EntityId id, string name, DeviceType deviceType)
        : base(id, name, deviceType)
    {
        Dhcp = BuildDhcp();   // step 23
        Dns = BuildDns();     // step 24
        Browser = new WebBrowser(Ip, Dns);   // step 25: after Dns - it turns names into addresses with it
    }

    // Purpose:       Step 23 - builds the DHCP clients and lets them listen on UDP port 68 (both constructors call it).
    // Precondition:  receives nothing. Ip is already built.
    // Postcondition: returns the (empty) DHCP clients.
    private DhcpClients BuildDhcp()
    {
        var dhcp = new DhcpClients(Ip);
        Ip.ListenOnUdp(UdpPorts.DhcpClient, dhcp);
        return dhcp;
    }

    // Purpose:       Step 24 - builds the DNS client and lets it listen on UDP port 49152 (both constructors call it,
    //                after BuildDhcp - it asks the DHCP clients for the DNS server DHCP gave).
    // Precondition:  receives nothing. Ip and Dhcp are already built.
    // Postcondition: returns the DNS client.
    private DnsResolver BuildDns()
    {
        var dns = new DnsResolver(Ip, Dhcp);
        Ip.ListenOnUdp(UdpPorts.DnsClient, dns);
        return dns;
    }

    // ----- The end device's own settings (step 23) -----

    // The names of the settings in the saved settings "bag": the ports set to DHCP, e.g. "Ethernet0"; and (step 24)
    // the DNS servers typed by hand, e.g. "Ethernet0=192.168.10.50"
    private const string DhcpPortsKey = "DhcpPorts";
    private const string DnsServersKey = "DnsServers";

    // Purpose:       Writes the end device's own settings into the save (step 23 - its own answer to NetworkDevice's
    //                virtual method).
    // Precondition:  receives settings - the device's settings "bag" in the save, not null.
    // Postcondition: returns nothing. The bag has "DhcpPorts" = the names of the DHCP ports, separated by ";" (the
    //                addresses they got are NOT kept as settings - they ask again after loading); and (step 24)
    //                "DnsServers" = "port=address" for every Static port with a typed DNS server.
    // Not sealed - a Server adds its own settings (step 24) and calls this first
    protected internal override void SaveSettings(IDictionary<string, string> settings)
    {
        settings[DhcpPortsKey] = string.Join(";", Dhcp.All.Select(c => c.Port.Name));
        settings[DnsServersKey] = string.Join(";", Interfaces
            .Where(p => !Dhcp.Uses(p) && Dns.TypedServerOf(p) is not null)
            .Select(p => $"{p.Name}={Dns.TypedServerOf(p)}"));
    }

    // Purpose:       Reads the end device's own settings back from the save (step 23).
    // Precondition:  receives settings - the device's settings "bag" from the save, not null (may be empty).
    // Postcondition: returns nothing. The saved DHCP ports use DHCP again (they ask when the project opens - the
    //                simulation service starts them); step 24: the typed DNS servers are back. A name the device does not
    //                have, or a damaged address, is skipped.
    protected internal override void LoadSettings(IReadOnlyDictionary<string, string> settings)
    {
        settings.TryGetValue(DhcpPortsKey, out var names);
        foreach (var name in (names ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var port = Interfaces.FirstOrDefault(p => p.Name == name && p.MacAddress is not null);
            if (port is not null)
                Dhcp.Enable(port);
        }

        // Step 24: "Ethernet0=192.168.10.50" -> the port and its DNS server
        settings.TryGetValue(DnsServersKey, out var servers);
        foreach (var part in (servers ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var pieces = part.Split('=');
            var port = pieces.Length == 2 ? Interfaces.FirstOrDefault(p => p.Name == pieces[0]) : null;
            if (port is not null && IPv4Address.TryParse(pieces[1], out var server))
            {
                try
                {
                    Dns.SetTypedServer(port, server);
                }
                catch (DomainException)
                {
                    // a damaged save - skip it
                }
            }
        }
    }


    // Purpose:       Says that end devices (PC, laptop, server) use a default gateway (step 12).
    // Precondition:  receives nothing.
    // Postcondition: returns true - an end device sends everything that is not in its own network to its gateway (the router).
    // "override" = replaces NetworkDevice's answer (false). "sealed" = Pc, Laptop and Server may NOT change it again -
    // every end device uses a gateway, so the answer is decided once, here, for all three
    public sealed override bool UsesDefaultGateway => true;

    // Purpose:       What an end device (PC, laptop, server) does with a frame that reached it (step 17 - its own answer
    //                to NetworkDevice's abstract ReceiveFrame).
    // Precondition:  receives inPort - the port it arrived on; frame - the frame; context - what it may do with it.
    // Postcondition: returns nothing. A frame with a VLAN tag is dropped (step 22). A frame for some other device is
    //                dropped. A frame meant for this port (its MAC
    //                address) or for everyone (broadcast):
    //                - an ARP message -> the ARP code (step 19 - it answers a question about this device and ignores the
    //                  rest); then letters that waited for that answer go out (step 20);
    //                - an IP packet -> the IP code (step 20 - it answers a ping, or reports a ping answer); a packet for
    //                  another IP address is dropped - an end device never passes packets on;
    //                - anything else is taken.
    //                An end device NEVER passes a frame on - it is the end of the road.
    // Why drop and not just ignore: a real network card does exactly this in hardware - it reads the destination address
    // first, and throws away frames that are not for it (they reach it e.g. when a switch does not know the way yet).
    // "sealed override" = the answer for all three end devices, decided once here - Pc, Laptop and Server can't change it
    protected internal sealed override void ReceiveFrame(NetworkInterface inPort, EthernetFrame frame, IFrameContext context)
    {
        // Step 22: a frame with a VLAN tag - only switches understand tags (it came out of a TRUNK port, which should lead
        // to another switch). "is { } tag" = it has a tag - keep it in "tag"
        if (frame.VlanTag is { } tag)
        {
            context.Drop(inPort, frame, $"a tagged frame (VLAN {tag}) - this device does not understand VLAN tags (is it plugged into a trunk port?)");
            return;
        }

        // For some other device -> throw it away
        if (!frame.IsBroadcast && frame.Destination != inPort.MacAddress)
        {
            context.Drop(inPort, frame, "not addressed to this device");
            return;
        }

        // Step 19: an ARP message inside? "is ArpPacket arp" = the payload IS an ARP message - keep it as one in "arp".
        // The ARP code decides (answer / remember / ignore)
        if (frame.Payload is ArpPacket arp)
        {
            Arp.Receive(inPort, frame, arp, context);
            Ip.SendWaiting(context.Now, context);   // step 20: it may have brought a MAC address a letter waits for
            return;
        }

        // Step 20: an IP packet (a "letter") inside? The IP code decides. "false" = it is for another IP address
        if (frame.Payload is Ipv4Packet packet)
        {
            if (!Ip.Receive(inPort, frame, packet, context))
                context.Drop(inPort, frame, $"the IP packet is for {packet.Destination} - not this device");
            return;
        }

        // Anything else for this port, or for everyone -> take it
        context.Accept(inPort, frame);
    }
}
