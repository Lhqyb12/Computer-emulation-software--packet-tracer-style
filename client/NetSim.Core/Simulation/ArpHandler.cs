using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address, MacAddress, Ipv4InterfaceConfiguration

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 19: everything a device that speaks IP does with ARP - in ONE class, used by every such device.
// 🧩 COMPOSITION ("has a"): a PC, a laptop, a server and a router each HAVE an ArpHandler (their Arp property) instead of
// each one writing the same ARP code again. A switch has none - it works with MAC addresses only.
//
// WHAT IT DOES:
//   - Start: the device wants the MAC address of an IP address. Which port? Is it already in the ARP table? If not, it
//     builds the question "who has this IP? tell me", to be sent to everyone (broadcast).
//   - Receive: an ARP message reached the device. A question about one of ITS addresses -> it remembers the asker and
//     answers it directly (only to it). An answer -> it remembers it. Anything about another address -> it ignores it.
//   - ResolveNextHop (step 20): where something for an IP address goes first - out of which port, to the destination
//     itself or to the default gateway. Start uses it, and so does the IP code (IpHandler) when it sends a ping.
// THREADS: used only on the thread that owns the network (the UI thread).
// "sealed" = no other class can be built on this one
public sealed class ArpHandler
{
    // This device's ARP table - its memory of IP -> MAC. NOT saved with the project (a device learns it again)
    public ArpCache Cache { get; } = new(ArpCache.DefaultCapacity, TimeSpan.FromSeconds(ArpCache.DefaultAgingTimeSeconds));

    // Purpose:       Starts finding the MAC address of an IP address: decides which port to ask from and about which
    //                address, and whether the answer is already known.
    // Precondition:  receives ports - the device's ports; targetIp - the IP address whose MAC address is wanted;
    //                now - the simulation time.
    // Postcondition: returns the plan: the known line (nothing to send), or the question to send out of the plan's port.
    //                Throws DomainException, with a clear reason, when it can't be done (see ResolveNextHop).
    public ArpRequestPlan Start(IEnumerable<NetworkInterface> ports, IPv4Address targetIp, TimeSpan now)
    {
        // Step 20: which port, and about which address - the target itself, or the default gateway (throws when it can't)
        var hop = ResolveNextHop(ports, targetIp);

        // Already in the ARP table? Then nothing has to be sent
        var known = Cache.Lookup(hop.Address, now);
        if (known is not null)
            return new ArpRequestPlan(hop.Port, hop.Address, hop.ViaGateway, known, Request: null);

        // Not known - the question, to everyone
        return new ArpRequestPlan(hop.Port, hop.Address, hop.ViaGateway, Known: null, BuildRequest(hop.Port, hop.Address));
    }

    // Purpose:       Step 20 - decides where something addressed to an IP address goes first: out of which port, and to
    //                which IP address (the destination itself in the same network, or the default gateway). Used by
    //                Start (ARP) and by the IP code (ping).
    // Precondition:  receives ports - the device's ports; destination - the final destination's IP address.
    // Postcondition: returns the next hop. Throws DomainException, with a clear reason, when it can't be done:
    //                destination is the device's own address; the device has no working port with an IP address; or
    //                the destination is in another network and there is no default gateway.
    public NextHop ResolveNextHop(IEnumerable<NetworkInterface> ports, IPv4Address destination)
    {
        ArgumentNullException.ThrowIfNull(ports);   // null is not allowed

        // The ports that can speak IP: they have an IP address and a MAC address, are on, and have a cable.
        // ToList = a list we can look through more than once
        var ipPorts = ports
            .Where(p => p.IPv4Configuration is not null && p.MacAddress is not null && p.IsEnabled && p.IsConnected)
            .ToList();

        if (ipPorts.Count == 0)
            throw new DomainException("This device has no connected port with an IP address. Give a port an IP address and plug in a cable.");

        // Sending to our own address over the network makes no sense
        if (ipPorts.Any(p => p.IPv4Configuration!.Address == destination))
            throw new DomainException($"{destination} is this device's own address.");

        // 1. Is the destination in the network of one of our ports? Then it goes straight to it, from that port
        var port = ipPorts.FirstOrDefault(p => IsInNetwork(p.IPv4Configuration!, destination));
        if (port is not null)
            return new NextHop(port, destination, ViaGateway: false);

        // 2. No - it is in ANOTHER network. Then the next step is the router: our default gateway
        port = ipPorts.FirstOrDefault(p => p.IPv4DefaultGateway is not null);

        if (port is null)
            throw new DomainException($"{destination} is in another network, and no default gateway is set - this device does not know where to send it.");

        // ".Value" = the address inside the "IPv4Address?"
        return new NextHop(port, port.IPv4DefaultGateway!.Value, ViaGateway: true);
    }

    // Purpose:       Step 20 - builds an ARP question "who has askedIp? tell me", from a port's addresses, to everyone.
    // Precondition:  receives port - the asking port (it has a MAC and an IP address); askedIp - the address asked about.
    // Postcondition: returns the frame (to everyone - broadcast: the MAC address is not known yet).
    public EthernetFrame BuildRequest(NetworkInterface port, IPv4Address askedIp)
    {
        ArgumentNullException.ThrowIfNull(port);   // null is not allowed

        var myMac = port.MacAddress!.Value;            // ".Value" = the MAC inside the "MacAddress?"
        var myIp = port.IPv4Configuration!.Address;    // "!" = the port has an IP address (the caller chose such a port)
        return new EthernetFrame(myMac, MacAddress.Broadcast, ArpPacket.CreateRequest(myMac, myIp, askedIp));
    }

    // Purpose:       Handles an ARP message that reached this device (its ReceiveFrame calls it).
    // Precondition:  receives inPort - the port it came in on; frame - the frame; arp - the ARP message inside it;
    //                context - what the device may do (accept, drop, send).
    // Postcondition: returns nothing.
    //                About another address -> dropped ("it asks about X - not this device").
    //                About this port's address -> the sender's IP and MAC were learned, the frame was accepted, and for a
    //                question an answer was sent back out of inPort, to the asker ONLY.
    public void Receive(NetworkInterface inPort, EthernetFrame frame, ArpPacket arp, IFrameContext context)
    {
        ArgumentNullException.ThrowIfNull(inPort);   // null is not allowed
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(arp);
        ArgumentNullException.ThrowIfNull(context);

        // This port's IP address, or null when it has none. "?." = if there is no configuration, the answer is null
        var myIp = inPort.IPv4Configuration?.Address;

        // Not about us (or we have no address on this port) - like a pupil who hears "Dana?" and is not Dana
        if (myIp is null || arp.TargetIp != myIp.Value)
        {
            context.Drop(inPort, frame, $"the ARP message is about {arp.TargetIp} - not this device");
            return;
        }

        // About us. Whoever sent it is talking to us - remember its address (a real device does the same, so it will
        // not have to ask back)
        Cache.Learn(arp.SenderIp, arp.SenderMac, inPort, context.Now);
        context.Accept(inPort, frame);

        // A question - answer it. To the asker ONLY: we know its MAC address now (it was in the question)
        if (arp.Operation == ArpOperation.Request)
        {
            var myMac = inPort.MacAddress!.Value;   // ".Value" = the MAC inside the "MacAddress?" (an Ethernet port has one)
            var reply = new EthernetFrame(myMac, arp.SenderMac, ArpPacket.CreateReply(myMac, myIp.Value, arp.SenderMac, arp.SenderIp));
            context.Send(inPort, reply);
        }
    }

    // Purpose:       Is an IP address in the network of a port?
    // Precondition:  receives configuration - the port's address and mask; address - the address to check.
    // Postcondition: returns true when both have the same NETWORK part - the bits the mask keeps ("&" = bitwise AND).
    //                E.g. 192.168.1.10 / 255.255.255.0 and 192.168.1.20 -> both 192.168.1.0 -> true.
    private static bool IsInNetwork(Ipv4InterfaceConfiguration configuration, IPv4Address address) =>
        (configuration.Address.Value & configuration.SubnetMask.Value) == (address.Value & configuration.SubnetMask.Value);
}
