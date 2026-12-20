using NetSim.Core.Devices;       // NetworkDevice
using NetSim.Core.Networking;    // NetworkInterface, IPv4Address, MacAddress
using NetSim.Core.Simulation;    // IpHandler, IUdpService, UdpDatagram, UdpPorts, IFrameSender, IFrameContext

namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25.2: RIP version 2 - the "rumor" protocol (distance vector). A router knows no map of the network, only
// "this network: through that neighbor, so many routers away".
//   SENDING:  at once when it is turned on, and then every 30 seconds (simulation time), out of every RIP port: its own
//             networks and the learned ones. The SENDER adds 1 ("through ME it is one router more").
//   LEARNING: a row is kept when the network is new, when the way is shorter, when it comes from the SAME neighbor the
//             line came from (it knows best what its way is like now - even when it got longer), or when the old line's
//             neighbor can't be reached any more.
//   LIMIT:    15 is the longest way; 16 = unreachable.
// Not here yet (step 25.3): old lines that were not heard of again, and the rules against loops.
// 🧩 It IS a RoutingProtocol (the router knows it only as one) and it IS an IUdpService (the IP code hands it the
// datagrams of port 520).
// "sealed" = no other class can be built on this one
public sealed class RipProcess : RoutingProtocol, IUdpService
{
    // How often a router tells its table
    public static readonly TimeSpan UpdateInterval = TimeSpan.FromSeconds(30);

    // The most routes one router learns - so messages can't fill the memory without end
    public const int MaxRoutes = 500;

    // "All the RIP routers on this cable" - the official group address of RIP version 2
    public static readonly IPv4Address RipGroup = IPv4Address.Parse("224.0.0.9");

    // The router's IP code - the updates go out through it
    private readonly IpHandler _ip;

    // What was learned: one line per network
    private readonly Dictionary<NetworkPrefix, LearnedRoute> _routes = [];

    // When the next update goes out. null = at the next tick
    private TimeSpan? _nextUpdate;

    // Purpose:       Builds the RIP program of one router, and lets it listen on UDP port 520.
    // Precondition:  receives device - the router; ip - its IP code (both not null).
    // Postcondition: returns nothing (a constructor) - RIP is turned off (on for no network).
    public RipProcess(NetworkDevice device, IpHandler ip)
        : base(device)
    {
        ArgumentNullException.ThrowIfNull(ip);   // null is not allowed
        _ip = ip;
        ip.ListenOnUdp(UdpPorts.Rip, this);
    }

    // The answers to RoutingProtocol's questions
    public override RouteKind Kind => RouteKind.Rip;
    public override string Name => "RIP";
    public override IPv4Address GroupAddress => RipGroup;
    public override IReadOnlyCollection<LearnedRoute> Routes => _routes.Values;

    // Purpose:       One tick of the clock - sends the update when it is time (see RoutingProtocol).
    // Precondition:  receives now; sender.
    // Postcondition: returns nothing. When RIP is on and the time came: an update left every RIP port, and the next one
    //                is 30 seconds from now.
    public override void OnTick(TimeSpan now, IFrameSender sender)
    {
        ArgumentNullException.ThrowIfNull(sender);   // null is not allowed

        // Turned off, or not time yet. (null is never bigger than a time - so null goes on to send)
        if (!IsRunning || _nextUpdate > now)
            return;

        _nextUpdate = now + UpdateInterval;
        SendUpdate(sender);
    }

    // Purpose:       Sends the router's table out of every port where RIP works.
    // Precondition:  receives sender.
    // Postcondition: returns nothing - one message per 25 rows left each such port, to the RIP group.
    private void SendUpdate(IFrameSender sender)
    {
        var rows = BuildRows();

        foreach (var port in WorkingPorts().Where(IsActiveOn))
        {
            // "Chunk" = cut the list into parts of at most 25 rows
            foreach (var part in rows.Chunk(RipMessage.MaxRows))
            {
                // To the group's MAC address and the group's IP address. TTL 1 = it never leaves this cable
                _ip.SendDirect(port, MacAddress.ForMulticast(RipGroup), port.IPv4Configuration!.Address, RipGroup,
                    new UdpDatagram(UdpPorts.Rip, UdpPorts.Rip, new RipMessage(part)), sender, ttl: 1);
            }
        }
    }

    // Purpose:       Builds the rows of an update: what is reached THROUGH this router, and how far.
    // Precondition:  receives nothing.
    // Postcondition: returns one row per network: its own RIP networks (0 routers away + 1 = 1), and the learned ones
    //                whose neighbor is reachable (their distance + 1, at most 16).
    private List<RipRow> BuildRows()
    {
        var ports = WorkingPorts();

        // The networks of ALL the working ports ("Distinct" = each one once)
        var own = ports.Select(p => NetworkPrefix.OfPort(p)!.Value).Distinct().ToList();

        // Told: the own networks RIP is turned on for
        var rows = own.Where(EnabledNetworks.Contains).Select(p => new RipRow(p, 1)).ToList();

        // And the learned ones - not a network we are connected to ourselves (our own line wins), and only while we can
        // really send there. "+ 1" = this router is one more on the way
        rows.AddRange(_routes.Values
            .Where(r => !own.Contains(r.Prefix) && IsReachable(r, ports))
            .Select(r => new RipRow(r.Prefix, Math.Min(r.Metric + 1, RipMessage.Unreachable))));

        return rows;
    }

    // Purpose:       A datagram for port 520 arrived (see IUdpService) - the same as Receive below.
    // Precondition:  receives inPort, packet, datagram (inside packet), context.
    // Postcondition: returns nothing.
    void IUdpService.Receive(NetworkInterface inPort, Ipv4Packet packet, UdpDatagram datagram, IFrameContext context) =>
        Receive(inPort, packet, context);

    // Purpose:       Handles a neighbor's update (see RoutingProtocol).
    // Precondition:  receives inPort, packet, context.
    // Postcondition: returns nothing. The rows were learned - or the message was ignored: RIP does not work on this port,
    //                it is not a RIP update from port 520, or the sender is not another router in the port's network.
    public override void Receive(NetworkInterface inPort, Ipv4Packet packet, IFrameContext context)
    {
        ArgumentNullException.ThrowIfNull(inPort);   // null is not allowed
        ArgumentNullException.ThrowIfNull(packet);
        ArgumentNullException.ThrowIfNull(context);

        // Only a RIP message, sent from the RIP port, on a port where RIP works
        if (packet.Payload is not UdpDatagram { SourcePort: UdpPorts.Rip, Payload: RipMessage message } || !IsActiveOn(inPort))
            return;

        // Only from a NEIGHBOR: an address in this port's network, and not one of our own
        var ports = WorkingPorts();
        if (!NetworkPrefix.OfPort(inPort)!.Value.Contains(packet.Source) || IpHandler.IsOwnAddress(ports, packet.Source))
            return;

        foreach (var row in message.Rows)
            Learn(row, packet.Source, ports, context.Now);
    }

    // Purpose:       Decides about one row a neighbor told us.
    // Precondition:  receives row; neighbor - who told us; ports - the router's working ports; now - the simulation time.
    // Postcondition: returns nothing - the line was added, changed, removed (the same neighbor says "16"), or left alone.
    private void Learn(RipRow row, IPv4Address neighbor, List<NetworkInterface> ports, TimeSpan now)
    {
        // Our own network - nobody knows it better than we do
        if (ports.Any(p => NetworkPrefix.OfPort(p) == row.Prefix))
            return;

        _routes.TryGetValue(row.Prefix, out var known);   // null = a new network
        var sameNeighbor = known?.NextHop == neighbor;

        // "I can't reach it": if our line goes through this very neighbor, the line is worth nothing now
        if (row.Metric >= RipMessage.Unreachable)
        {
            if (sameNeighbor)
                _routes.Remove(row.Prefix);
            return;
        }

        // Keep the old line? Only when there IS one, from ANOTHER neighbor that is reachable, and not longer than the new
        // one (the same length -> the first one stays, so the way does not jump for nothing)
        if (known is not null && !sameNeighbor && IsReachable(known, ports) && known.Metric <= row.Metric)
            return;

        // A new line when the table is full - not learned
        if (known is null && _routes.Count >= MaxRoutes)
            return;

        // The sender already added 1 - so the number is kept as it is
        _routes[row.Prefix] = new LearnedRoute(row.Prefix, neighbor, row.Metric, now);
    }

    // Purpose:       Can the neighbor of a learned line be reached right now?
    // Precondition:  receives route; ports - the router's working ports.
    // Postcondition: returns true when one of the ports is in the neighbor's network.
    private static bool IsReachable(LearnedRoute route, List<NetworkInterface> ports) =>
        ports.Any(p => NetworkPrefix.OfPort(p)!.Value.Contains(route.NextHop));

    // Purpose:       Forgets what was learned (see RoutingProtocol).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - no lines; the next update goes out at the next tick.
    public override void Reset()
    {
        _routes.Clear();
        _nextUpdate = null;
    }

    // Purpose:       RIP was turned on / off for a network (see RoutingProtocol).
    // Precondition:  receives prefix; enabled.
    // Postcondition: returns nothing. On: an update goes out at the next tick. Off: what was learned from neighbors in
    //                that network is forgotten.
    protected override void OnNetworkChanged(NetworkPrefix prefix, bool enabled)
    {
        if (enabled)
        {
            _nextUpdate = null;   // tell the neighbors at once
            return;
        }

        // "ToList" = a copy, because the dictionary changes inside the loop
        foreach (var route in _routes.Values.Where(r => prefix.Contains(r.NextHop)).ToList())
            _routes.Remove(route.Prefix);
    }
}
