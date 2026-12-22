using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address, MacAddress
using NetSim.Core.Tcp;                 // TcpHandler, TcpSegment (step 25)

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 20: everything a device that speaks IP does with IP packets (the "letters") - in ONE class, used by every such
// device (PC, laptop, server, router).
// 🧩 COMPOSITION again ("has a"): a device HAS an IpHandler (its Ip property), and the IpHandler HAS the device's
// ArpHandler - because before a letter can go into an envelope, the next device's MAC address must be known.
//
// WHAT IT DOES:
//   - Send: packs content into a letter (source / destination IP, TTL), picks the port and the next device (the
//     destination itself, the default gateway, or - on a router - what the routing table says), and puts the letter into
//     an envelope to that device's MAC address. MAC address not known yet? The letter WAITS (like on Windows - so even
//     the first ping succeeds), an ARP question goes out, and SendWaiting sends the letter as soon as the answer arrives.
//   - Receive: a letter reached the device. Not addressed to it -> it says so (the device decides what to do). For it:
//     an echo request (a ping) -> it answers it; an echo reply / an ICMP error -> it tells whoever waits for it.
//   - Forward (step 21, a router): passes on a letter for another network - 1 off the TTL, the routing table picks the
//     next device, a NEW envelope. No way, or the TTL ran out -> an ICMP error goes back to the sender.
// THREADS: used only on the thread that owns the network (the UI thread).
// "sealed" = no other class can be built on this one
public sealed class IpHandler
{
    // The most letters that may wait for an ARP answer at the same time - a full queue forgets its oldest letter
    public const int MaxWaitingPackets = 32;

    // How long a letter may wait for an ARP answer (simulation time). Nobody answered by then -> it is thrown away
    public static readonly TimeSpan WaitingLifetime = TimeSpan.FromSeconds(10);

    // One letter that waits for the MAC address of the next device: out of which port, to which IP address, since when
    private sealed record WaitingPacket(NetworkInterface Port, IPv4Address NextHop, Ipv4Packet Packet, TimeSpan QueuedAt);

    // The waiting letters, oldest first
    private readonly List<WaitingPacket> _waiting = [];

    // Purpose:       Builds the IP code of one device.
    // Precondition:  receives initialTtl - the TTL every letter of this device starts with (1 to 255): 128 on a PC (like
    //                Windows), 255 on a router (like Cisco); resolver - step 21: the device's rule for "where does it go
    //                first?" (a router gives its routing table), or null for the rule of an end device.
    // Postcondition: returns nothing (a constructor). Throws ArgumentOutOfRangeException when the TTL is out of range.
    public IpHandler(int initialTtl, INextHopResolver? resolver = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(initialTtl, 1);                       // 0 or less is not allowed
        ArgumentOutOfRangeException.ThrowIfGreaterThan(initialTtl, Ipv4Packet.MaxTtl);    // above 255 does not fit
        InitialTtl = initialTtl;
        Arp = new ArpHandler(resolver);   // the ARP code decides "where first" with the same rule
        Tcp = new TcpHandler(this);       // step 25: the TCP code sends its segments through this IP code
    }

    // Step 25: the device's TCP code - its connections, and the programs that wait for calls (e.g. a web server on 80).
    // 🧩 Composition - the IP code HAS a TcpHandler (every device that speaks IP answers TCP, even if only with RST)
    public TcpHandler Tcp { get; }

    // The device's ARP code and ARP table - the IP code HAS it (it needs it before every letter)
    public ArpHandler Arp { get; }

    // The TTL this device's letters start with
    public int InitialTtl { get; }

    // How many letters wait for an ARP answer right now
    public int WaitingCount => _waiting.Count;

    // Raised when an echo reply (a ping answer) addressed to this device arrives - a PingSession listens to it
    public event EventHandler<EchoReplyEventArgs>? EchoReplyReceived;

    // Step 21: raised when an ICMP error (a router could not pass one of our letters on) arrives - a PingSession listens
    public event EventHandler<IcmpErrorEventArgs>? IcmpErrorReceived;

    // Step 23: the programs that listen on this device's UDP ports (e.g. 67 = the DHCP server of a router, 68 = the DHCP
    // client of a PC), found by the port number
    private readonly Dictionary<ushort, IUdpService> _udpServices = [];

    // Step 25.5: the programs that take the packets of a PROTOCOL number (e.g. OSPF = 89), found by the number
    private readonly Dictionary<IpProtocol, IIpProtocolService> _protocolServices = [];

    // Purpose:       Step 25.5 - lets a program take every packet of one IP protocol (one that rides straight on IP).
    // Precondition:  receives protocol - its number; service - the program (not null).
    // Postcondition: returns nothing - such packets for this device reach it. Throws InvalidOperationException when
    //                another program already takes them, or for ICMP / TCP / UDP (the IP code handles those itself).
    public void ListenOnProtocol(IpProtocol protocol, IIpProtocolService service)
    {
        ArgumentNullException.ThrowIfNull(service);   // null is not allowed

        if (protocol is IpProtocol.Icmp or IpProtocol.Tcp or IpProtocol.Udp || !_protocolServices.TryAdd(protocol, service))
            throw new InvalidOperationException($"Something already takes the packets of IP protocol {protocol}.");
    }

    // Purpose:       Step 23 - lets a program listen on a UDP port of this device.
    // Precondition:  receives port - the port number; service - the program (not null).
    // Postcondition: returns nothing - datagrams for that port reach it. Throws InvalidOperationException when another
    //                program already listens there (two programs can't share one port).
    public void ListenOnUdp(ushort port, IUdpService service)
    {
        ArgumentNullException.ThrowIfNull(service);   // null is not allowed

        if (!_udpServices.TryAdd(port, service))
            throw new InvalidOperationException($"Something already listens on UDP port {port}.");
    }

    // Purpose:       Step 23 - sends a letter straight out of one port, to a given MAC address - without asking the
    //                routing table or ARP. Used by DHCP: the client has no address yet (it sends from 0.0.0.0 to
    //                everyone), and the server answers it by its MAC address (it has no address to ask ARP about).
    // Precondition:  receives port - the port to send from (it has a MAC address); destinationMac - e.g. broadcast;
    //                source, destination - the letter's IP addresses; payload - the content; sender - what puts frames
    //                on the cables; ttl - step 25.2: the TTL to start with, or null for InitialTtl (RIP uses 1).
    // Postcondition: returns nothing - the frame is on its way (or dropped by the engine, with the reason).
    public void SendDirect(NetworkInterface port, MacAddress destinationMac, IPv4Address source, IPv4Address destination,
        IpPayload payload, IFrameSender sender, int? ttl = null)
    {
        ArgumentNullException.ThrowIfNull(port);   // null is not allowed
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(sender);

        var packet = new Ipv4Packet(source, destination, ttl ?? InitialTtl, payload);
        sender.Send(port, new EthernetFrame(port.MacAddress!.Value, destinationMac, packet));
    }

    // Purpose:       Is an IP address one of this device's own addresses (on any of its ports)?
    // Precondition:  receives ports - the device's ports; address - the address to check.
    // Postcondition: returns true when one of the ports has exactly this address.
    public static bool IsOwnAddress(IEnumerable<NetworkInterface> ports, IPv4Address address)
    {
        ArgumentNullException.ThrowIfNull(ports);   // null is not allowed
        return ports.Any(p => p.IPv4Configuration?.Address == address);
    }

    // Purpose:       Sends content to an IP address: packs it into a letter and the letter into an envelope.
    // Precondition:  receives ports - the device's ports; destination - the final destination; payload - the content;
    //                now - the simulation time; sender - what puts frames on the cables (the engine, or the context of
    //                a frame being handled); source - the letter's source address, or null for the address of the port
    //                it goes out of (an answer passes the address that was asked about); ttl - step 21: the TTL to start
    //                with, or null for InitialTtl (a ping may ask for a small one).
    // Postcondition: returns Sent (the envelope is on its way) or WaitingForArp (the letter waits; an ARP question went
    //                out, unless one is already on its way for the same next device). Throws DomainException, with a
    //                clear reason, when it can't be sent at all (see ArpHandler.ResolveNextHop).
    public IpSendResult Send(IEnumerable<NetworkInterface> ports, IPv4Address destination, IpPayload payload, TimeSpan now,
        IFrameSender sender, IPv4Address? source = null, int? ttl = null)
    {
        ArgumentNullException.ThrowIfNull(payload);   // null is not allowed
        ArgumentNullException.ThrowIfNull(sender);

        // Where it goes first: out of which port, to which next device (throws when there is no way)
        var hop = Arp.ResolveNextHop(ports, destination);

        // The letter. "??" = the given value, or else the default (the port's address / the device's TTL)
        var packet = new Ipv4Packet(source ?? hop.Port.IPv4Configuration!.Address, destination, ttl ?? InitialTtl, payload);

        return Transmit(hop, packet, now, sender);
    }

    // Purpose:       Step 21 - a router passes on a letter that is NOT for it (its ReceiveFrame calls it when IP routing
    //                is on): 1 off the TTL, the routing table picks the next device, and the letter goes out in a NEW
    //                envelope (the old one stays behind).
    // Precondition:  receives inPort - the port it came in on; frame - the old envelope; packet - the letter; context -
    //                what the router may do.
    // Postcondition: returns nothing. The letter went on (or waits for ARP) with TTL - 1; or it was dropped, with the
    //                reason, and an ICMP error went back to its sender: "TTL expired in transit" when its TTL ran out,
    //                "destination net unreachable" when the routing table has no line for it.
    public void Forward(NetworkInterface inPort, EthernetFrame frame, Ipv4Packet packet, IFrameContext context)
    {
        ArgumentNullException.ThrowIfNull(inPort);   // null is not allowed
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(packet);
        ArgumentNullException.ThrowIfNull(context);

        // 1. The TTL: taking 1 off would leave 0 -> the letter dies here (this is what stops a letter going round forever)
        if (packet.Ttl <= 1)
        {
            context.Drop(inPort, frame, $"the TTL ran out - the packet to {packet.Destination} is thrown away");
            SendError(inPort, packet, IcmpErrorMessage.TtlExceeded(packet), context);
            return;
        }

        // 2. Where to: the routing table's most exact line (throws when there is none)
        NextHop hop;
        try
        {
            hop = Arp.ResolveNextHop(inPort.Device.Interfaces, packet.Destination);
        }
        catch (DomainException)
        {
            context.Drop(inPort, frame, $"no route to {packet.Destination}");
            SendError(inPort, packet, IcmpErrorMessage.NetUnreachable(packet), context);
            return;
        }

        // 3. The SAME letter with 1 off its TTL, into a new envelope to the next device (or it waits for ARP)
        Transmit(hop, packet.WithTtl(packet.Ttl - 1), context.Now, context);
    }

    // Purpose:       Step 21 - sends an ICMP error about a letter back to the letter's sender.
    // Precondition:  receives inPort - the port the failed letter came in on (its address is the error's source);
    //                original - the failed letter; error - the message; context - what the router may do.
    // Postcondition: returns nothing. The error is on its way - unless the failed letter was itself an ICMP error (never
    //                an error about an error - two routers could otherwise answer each other forever), or there is no
    //                way back (then it is simply not sent).
    private void SendError(NetworkInterface inPort, Ipv4Packet original, IcmpErrorMessage error, IFrameContext context)
    {
        if (original.Payload is IcmpErrorMessage)
            return;

        try
        {
            Send(inPort.Device.Interfaces, original.Source, error, context.Now, context, source: inPort.IPv4Configuration?.Address);
        }
        catch (DomainException)
        {
            // No way back to the sender - nothing more to do (it will see "Request timed out")
        }
    }

    // Purpose:       Puts a written letter into an envelope to the next device and sends it - or, when that device's MAC
    //                address is not known yet, keeps it waiting and asks ARP (shared by Send and Forward).
    // Precondition:  receives hop - where it goes; packet - the letter; now - the simulation time; sender - what puts
    //                frames on the cables.
    // Postcondition: returns Sent or WaitingForArp.
    private IpSendResult Transmit(NextHop hop, Ipv4Packet packet, TimeSpan now, IFrameSender sender)
    {
        // Letters that waited too long are forgotten first - so a new question goes out if the old one was not answered
        RemoveExpiredWaiting(now);

        // The next device's MAC address known? Then into the envelope, and out
        var known = Arp.Cache.Lookup(hop.Address, now);
        if (known is not null)
        {
            sender.Send(hop.Port, new EthernetFrame(hop.Port.MacAddress!.Value, known.MacAddress, packet));
            return IpSendResult.Sent;
        }

        // Not known. Is a question about this next device already on its way? (Then one more is not needed)
        var alreadyAsking = _waiting.Any(w => w.NextHop == hop.Address && w.Port == hop.Port);

        // The letter waits. A full queue forgets its oldest letter first
        if (_waiting.Count >= MaxWaitingPackets)
            _waiting.RemoveAt(0);

        _waiting.Add(new WaitingPacket(hop.Port, hop.Address, packet, now));

        // Ask: "who has this address?" - to everyone
        if (!alreadyAsking)
            sender.Send(hop.Port, Arp.BuildRequest(hop.Port, hop.Address));

        return IpSendResult.WaitingForArp;
    }

    // Purpose:       Sends every waiting letter whose next device's MAC address is known now (called right after an ARP
    //                message was handled - it may have brought the answer).
    // Precondition:  receives now - the simulation time; sender - what puts frames on the cables.
    // Postcondition: returns how many letters were sent. Letters that waited too long were thrown away first.
    public int SendWaiting(TimeSpan now, IFrameSender sender)
    {
        ArgumentNullException.ThrowIfNull(sender);   // null is not allowed

        RemoveExpiredWaiting(now);

        var sent = 0;

        // A copy of the list ("ToList") - the list itself changes inside the loop
        foreach (var waiting in _waiting.ToList())
        {
            var known = Arp.Cache.Lookup(waiting.NextHop, now);
            if (known is null)
                continue;   // still not known - it goes on waiting

            _waiting.Remove(waiting);
            sender.Send(waiting.Port, new EthernetFrame(waiting.Port.MacAddress!.Value, known.MacAddress, waiting.Packet));
            sent++;
        }

        return sent;
    }

    // Purpose:       Handles a letter (IP packet) that reached the device (its ReceiveFrame calls it).
    // Precondition:  receives inPort - the port it came in on; frame - the envelope; packet - the letter inside it;
    //                context - what the device may do (accept, drop, send).
    // Postcondition: returns false when the letter is NOT addressed to one of this device's addresses - nothing was done,
    //                the device decides (a PC drops it; a router passes it on - Forward, step 21). Otherwise returns true: the
    //                frame was accepted, and an echo request was answered (to the letter's source) or an echo reply was
    //                reported through EchoReplyReceived, or an ICMP error through IcmpErrorReceived (step 21).
    public bool Receive(NetworkInterface inPort, EthernetFrame frame, Ipv4Packet packet, IFrameContext context)
    {
        ArgumentNullException.ThrowIfNull(inPort);   // null is not allowed
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(packet);
        ArgumentNullException.ThrowIfNull(context);

        // Is the letter for one of this device's addresses? (A router has one per port - any of them counts.)
        // Step 23: a letter to 255.255.255.255 ("everyone in this network") is for this device too - but it is never
        // passed on to another network (a router does not route it: it is handled here, so "true" is returned)
        // Step 25.2: so is a UDP datagram to a multicast GROUP (a RIP update to 224.0.0.9): the frame was let in because
        // this device is in the group, and a group message never leaves its own network either
        var ports = inPort.Device.Interfaces;
        // (step 25.5: or a packet of a protocol a program here takes - an OSPF message to 224.0.0.5)
        var isForGroup = packet.Destination.IsMulticast &&
                         (packet.Payload is UdpDatagram || _protocolServices.ContainsKey(packet.Payload.Protocol));
        if (!IsOwnAddress(ports, packet.Destination) && !packet.Destination.IsLimitedBroadcast && !isForGroup)
            return false;

        // Step 23: a UDP datagram - for the program that listens on its port (or nobody listens: dropped)
        if (packet.Payload is UdpDatagram datagram)
        {
            if (_udpServices.TryGetValue(datagram.DestinationPort, out var service))
            {
                context.Accept(inPort, frame);
                service.Receive(inPort, packet, datagram, context);
            }
            else
            {
                context.Drop(inPort, frame, $"no program listens on UDP port {datagram.DestinationPort} here");
            }

            return true;
        }

        // Step 25.5: a packet of a protocol a program here takes (OSPF) - for that program
        if (_protocolServices.TryGetValue(packet.Payload.Protocol, out var protocolService))
        {
            context.Accept(inPort, frame);
            protocolService.Receive(inPort, packet, context);
            return true;
        }

        // Step 25: a TCP segment - for the device's TCP code (its connection, a listening program, or RST). A TCP segment
        // to "everyone" makes no sense (a connection is between two devices) - it is dropped
        if (packet.Payload is TcpSegment segment)
        {
            if (packet.Destination.IsLimitedBroadcast)
            {
                context.Drop(inPort, frame, "a TCP segment can't be sent to everyone");
                return true;
            }

            context.Accept(inPort, frame);
            Tcp.Receive(inPort, packet, segment, context);
            return true;
        }

        // For us - take it
        context.Accept(inPort, frame);

        // Step 21: an ICMP error about one of OUR letters (a router could not pass it on) - tell whoever waits for it
        if (packet.Payload is IcmpErrorMessage error)
        {
            IcmpErrorReceived?.Invoke(this, new IcmpErrorEventArgs(packet.Source, error, context.Now));
            return true;
        }

        // Otherwise only ICMP echo messages exist so far. "is not IcmpEchoMessage echo" = it is not one - nothing more to
        // do; otherwise keep it as one in "echo"
        if (packet.Payload is not IcmpEchoMessage echo)
            return true;

        if (echo.IsRequest)
        {
            // A ping - answer it: back to the letter's source, FROM the address that was asked about, with the same two
            // numbers. The asker's MAC address is usually known already (its ARP question taught it to us); if not, the
            // answer waits for ARP like any letter. "try" = a device that can't answer (e.g. no gateway back) stays quiet
            try
            {
                Send(ports, packet.Source, IcmpEchoMessage.CreateReplyTo(echo), context.Now, context, source: packet.Destination);
            }
            catch (DomainException)
            {
                // No way back - like a real device, it simply does not answer (the asker sees "Request timed out")
            }
        }
        else
        {
            // An answer to OUR ping - tell whoever waits for it ("?." = only when someone listens)
            EchoReplyReceived?.Invoke(this, new EchoReplyEventArgs(packet.Source, packet.Ttl, echo, context.Now));
        }

        return true;
    }

    // Purpose:       Forgets every waiting letter (e.g. when the ARP table is cleared - nothing should go out later by
    //                surprise).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - no letter waits.
    public void ClearWaiting() => _waiting.Clear();

    // Purpose:       Throws away the letters that waited longer than WaitingLifetime (nobody answered the ARP question).
    // Precondition:  receives now - the simulation time.
    // Postcondition: returns nothing - only letters younger than WaitingLifetime still wait.
    private void RemoveExpiredWaiting(TimeSpan now) =>
        _waiting.RemoveAll(w => now - w.QueuedAt >= WaitingLifetime);
}
