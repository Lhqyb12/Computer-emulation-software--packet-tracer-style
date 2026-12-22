using NetSim.Core.Devices;       // NetworkDevice
using NetSim.Core.Networking;    // NetworkInterface, IPv4Address, MacAddress
using NetSim.Core.Simulation;    // IpHandler, IUdpService, UdpDatagram, UdpPorts, IFrameSender, IFrameContext

namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25.2: RIP version 2 - the "rumor" protocol (distance vector). A router knows no map of the network, only
// "this network: through that neighbor, so many routers away".
//   SENDING:  at once when it is turned on, and then every 30 seconds (simulation time), out of every RIP port: its own
//             networks and the learned ones. The SENDER adds 1 ("through ME it is one router more").
//   LEARNING: a row is kept when the network is new, when the way is shorter, when it comes from the SAME neighbor the
//             line came from (it knows best what its way is like now - even when it got longer), or when the old line
//             does not work any more.
//   LIMIT:    15 is the longest way; 16 = unreachable.
// Step 25.3 - when something breaks:
//   TIMERS:   a line not heard of for 180 seconds becomes unreachable (16); 240 seconds after it was last heard of, it is
//             removed. (A line a neighbor called unreachable, or whose port stopped working, is removed 60 seconds later.)
//   LOOP PROTECTION (on by default) - three rules that stop two routers from believing each other after a network is
//   gone, and "counting to infinity" (3, 4, 5... up to 16):
//     - TRIGGERED UPDATE: as soon as what the router tells changes (a cable unplugged, a line became unreachable, a new
//       way), it tells its neighbors at the next tick - it does not wait for the 30 seconds;
//     - a network it stopped reaching is told once more with 16 (it does not just stop talking about it);
//     - SPLIT HORIZON WITH POISON REVERSE: a line learned from a neighbor is told back to THAT neighbor with 16 ("don't
//       come through me for this").
//   It can be turned off to SHOW counting to infinity (then a network that is gone is simply not told any more, and
//   the bad news only spreads by the timers).
// Step 25.4: the NEIGHBORS it hears from; "send an update now"; and a DEMO mode - every time 6 times shorter (an
// update every 5 seconds, unreachable after 30, removed after 40), so a lesson does not have to wait minutes.
// 🧩 It IS a RoutingProtocol (the router knows it only as one) and it IS an IUdpService (the IP code hands it the
// datagrams of port 520).
// "sealed" = no other class can be built on this one
public sealed class RipProcess : RoutingProtocol, IUdpService
{
    // How often a router tells its table
    public static readonly TimeSpan UpdateInterval = TimeSpan.FromSeconds(30);

    // Step 25.3: a line not heard of for this long becomes unreachable
    public static readonly TimeSpan RouteTimeout = TimeSpan.FromSeconds(180);

    // Step 25.3: a line not heard of for this long is removed (so it stays unreachable 240 - 180 = 60 seconds)
    public static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(240);

    // Step 25.4: the times of the demo mode - the same story, 6 times faster
    public static readonly TimeSpan FastUpdateInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan FastRouteTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan FastFlushTimeout = TimeSpan.FromSeconds(40);

    // The most routes one router learns - so messages can't fill the memory without end
    public const int MaxRoutes = 500;

    // "All the RIP routers on this cable" - the official group address of RIP version 2
    public static readonly IPv4Address RipGroup = IPv4Address.Parse("224.0.0.9");

    // The router's IP code - the updates go out through it
    private readonly IpHandler _ip;

    // What was learned: one line per network
    private readonly Dictionary<NetworkPrefix, LearnedRoute> _routes = [];

    // Step 25.3: what the router told the last time (network -> distance) - to see when something changed, and which
    // networks it stopped reaching
    private Dictionary<NetworkPrefix, int> _lastTold = [];

    // Step 25.4: the neighbors it heard from, by their address
    private readonly Dictionary<IPv4Address, RipNeighbor> _neighbors = [];

    // When the next regular update goes out. null = at the next tick
    private TimeSpan? _nextUpdate;

    // Purpose:       Builds the RIP program of one router, and lets it listen on UDP port 520.
    // Precondition:  receives device - the router; ip - its IP code (both not null).
    // Postcondition: returns nothing (a constructor) - RIP is turned off (on for no network); loop protection is on.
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
    public override bool ShowsAge => true;   // step 25.7: every line has the time it was last heard of

    // Step 25.3: the loop protection (triggered updates, telling a lost network with 16, split horizon with poison
    // reverse) - true = on (the normal state). "private set" = everyone can read it, only SetLoopProtection changes it
    public bool LoopProtection { get; private set; } = true;

    // Purpose:       Step 25.3 - turns the loop protection on or off.
    // Precondition:  receives enabled.
    // Postcondition: returns nothing - the next updates follow the new state.
    public void SetLoopProtection(bool enabled) => LoopProtection = enabled;

    // Step 25.4: the demo mode - true = every time 6 times shorter. "private set" = only SetFastTimers changes it
    public bool FastTimers { get; private set; }

    // Purpose:       Step 25.4 - turns the demo mode on or off.
    // Precondition:  receives enabled.
    // Postcondition: returns nothing - the times that are used from now follow it; an update goes out at the next tick
    //                (so the new rhythm starts at once).
    public void SetFastTimers(bool enabled)
    {
        if (FastTimers == enabled)
            return;   // nothing changed

        FastTimers = enabled;
        _nextUpdate = null;
    }

    // Step 25.4: the times in use now - normal or demo. "? :" = if the demo mode is on the first, otherwise the second
    public TimeSpan CurrentUpdateInterval => FastTimers ? FastUpdateInterval : UpdateInterval;
    public TimeSpan CurrentRouteTimeout => FastTimers ? FastRouteTimeout : RouteTimeout;
    public TimeSpan CurrentFlushTimeout => FastTimers ? FastFlushTimeout : FlushTimeout;

    // Step 25.4: the neighbors it heard from (read only)
    public IReadOnlyCollection<RipNeighbor> Neighbors => _neighbors.Values;

    // Purpose:       Step 25.4 - "send an update now": the router tells its table at the next tick.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing. When RIP is on, an update goes out at the next tick, and the next regular one
    //                comes a full interval after it.
    public void SendNow() => _nextUpdate = null;

    // Purpose:       One tick of the clock (see RoutingProtocol).
    // Precondition:  receives now; sender.
    // Postcondition: returns nothing. When RIP is on: old lines became unreachable / were removed; and an update left
    //                every RIP port when the 30 seconds passed (the next one 30 seconds later) or - with loop
    //                protection - when what the router tells has changed (a triggered update; the 30 seconds go on).
    public override void OnTick(TimeSpan now, IFrameSender sender)
    {
        ArgumentNullException.ThrowIfNull(sender);   // null is not allowed

        if (!IsRunning)
            return;

        var ports = WorkingPorts();
        AgeRoutes(now, ports);
        ForgetSilentNeighbors(now);   // step 25.4

        // What the router would tell now, and has it changed since the last time?
        var told = WhatToTell(ports);
        var changed = LoopProtection && (told.Count != _lastTold.Count ||
                      told.Any(t => !_lastTold.TryGetValue(t.Key, out var before) || before != t.Value));

        // The regular update is due? (null is never bigger than a time - so null goes on to send)
        var regular = !(_nextUpdate > now);
        if (!regular && !changed)
            return;

        if (regular)
            _nextUpdate = now + CurrentUpdateInterval;

        // Networks told last time and not reached any more: with loop protection, told once more with 16
        foreach (var (prefix, metric) in _lastTold)
        {
            if (LoopProtection && !told.ContainsKey(prefix) && metric < RipMessage.Unreachable)
                told[prefix] = RipMessage.Unreachable;
        }

        SendUpdate(told, ports, sender);

        // Remember what was told - without the networks that are gone (they were told with 16 just now, that's enough)
        _lastTold = told.Where(t => t.Value < RipMessage.Unreachable || _routes.ContainsKey(t.Key))
                        .ToDictionary(t => t.Key, t => t.Value);
    }

    // Purpose:       Step 25.3 - the timers: makes old lines unreachable, and removes lines that were unreachable long
    //                enough.
    // Precondition:  receives now; ports - the router's working ports.
    // Postcondition: returns nothing. A line not heard of for 180 seconds, or whose neighbor can't be reached any more,
    //                is unreachable (16); a line unreachable for 60 seconds (or not heard of for 240) is gone.
    private void AgeRoutes(TimeSpan now, List<NetworkInterface> ports)
    {
        // "ToList" = a copy, because the dictionary changes inside the loop
        foreach (var route in _routes.Values.ToList())
        {
            if (route.IsUnreachable)
            {
                // Long enough unreachable -> removed
                if (now - route.UnreachableSince >= CurrentFlushTimeout - CurrentRouteTimeout || now - route.LastHeard >= CurrentFlushTimeout)
                    _routes.Remove(route.Prefix);
            }
            else if (now - route.LastHeard >= CurrentRouteTimeout || !IsReachable(route, ports))
            {
                // Not heard of for too long, or its port stopped working -> unreachable from now
                _routes[route.Prefix] = MarkUnreachable(route, now);
            }
        }
    }

    // Purpose:       Step 25.4 - forgets the neighbors that stopped speaking.
    // Precondition:  receives now.
    // Postcondition: returns nothing - a neighbor not heard of for the flush time (240 seconds, 40 in the demo mode), or
    //                behind a port where RIP does not work any more, is gone from the list.
    private void ForgetSilentNeighbors(TimeSpan now)
    {
        // "ToList" = a copy, because the dictionary changes inside the loop
        foreach (var neighbor in _neighbors.Values.ToList())
        {
            if (now - neighbor.LastHeard >= CurrentFlushTimeout || !IsActiveOn(neighbor.Port))
                _neighbors.Remove(neighbor.Address);
        }
    }

    // Purpose:       Step 25.3 - a copy of a line that is unreachable from now.
    // Precondition:  receives route; now.
    // Postcondition: returns the copy: distance 16, unreachable since now.
    private static LearnedRoute MarkUnreachable(LearnedRoute route, TimeSpan now) =>
        route with { Metric = RipMessage.Unreachable, UnreachableSince = now };   // "with" = a copy with these values changed

    // Purpose:       Works out what the router tells: what is reached THROUGH it, and how far.
    // Precondition:  receives ports - the router's working ports.
    // Postcondition: returns network -> distance: its own RIP networks (0 routers away + 1 = 1), and the learned ones (their
    //                distance + 1, at most 16; an unreachable line is told with 16).
    private Dictionary<NetworkPrefix, int> WhatToTell(List<NetworkInterface> ports)
    {
        // The networks of ALL the working ports ("Distinct" = each one once)
        var own = ports.Select(p => NetworkPrefix.OfPort(p)!.Value).Distinct().ToList();

        // Told: the own networks RIP is turned on for
        var told = own.Where(EnabledNetworks.Contains).ToDictionary(p => p, _ => 1);

        // And the learned ones - not a network we are connected to ourselves (our own line wins). "+ 1" = this router is
        // one more on the way
        foreach (var route in _routes.Values.Where(r => !own.Contains(r.Prefix)))
            told[route.Prefix] = Math.Min(route.Metric + 1, RipMessage.Unreachable);

        return told;
    }

    // Purpose:       Sends an update out of every port where RIP works.
    // Precondition:  receives told - network -> distance; ports - the router's working ports; sender.
    // Postcondition: returns nothing - one message per 25 rows left each such port, to the RIP group. With loop
    //                protection, a line learned from a neighbor in that port's network goes out with 16 there (split
    //                horizon with poison reverse).
    private void SendUpdate(Dictionary<NetworkPrefix, int> told, List<NetworkInterface> ports, IFrameSender sender)
    {
        foreach (var port in ports.Where(IsActiveOn))
        {
            var portNetwork = NetworkPrefix.OfPort(port)!.Value;

            var rows = told.Select(t => new RipRow(t.Key,
                LoopProtection && _routes.TryGetValue(t.Key, out var route) && portNetwork.Contains(route.NextHop)
                    ? RipMessage.Unreachable   // poison reverse: "not through me"
                    : t.Value)).ToList();

            if (rows.Count == 0)
                continue;   // nothing to tell (a message can't be empty)

            // "Chunk" = cut the list into parts of at most 25 rows
            foreach (var part in rows.Chunk(RipMessage.MaxRows))
            {
                // To the group's MAC address and the group's IP address. TTL 1 = it never leaves this cable
                _ip.SendDirect(port, MacAddress.ForMulticast(RipGroup), port.IPv4Configuration!.Address, RipGroup,
                    new UdpDatagram(UdpPorts.Rip, UdpPorts.Rip, new RipMessage(part)), sender, ttl: 1);
            }
        }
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

        // Step 25.4: it is a neighbor - remember it, and when it spoke
        _neighbors[packet.Source] = new RipNeighbor(packet.Source, inPort, context.Now);

        foreach (var row in message.Rows)
            Learn(row, packet.Source, ports, context.Now);
    }

    // Purpose:       Decides about one row a neighbor told us.
    // Precondition:  receives row; neighbor - who told us; ports - the router's working ports; now - the simulation time.
    // Postcondition: returns nothing - the line was added, changed, made unreachable (the same neighbor says "16"), or
    //                left alone.
    private void Learn(RipRow row, IPv4Address neighbor, List<NetworkInterface> ports, TimeSpan now)
    {
        // Our own network - nobody knows it better than we do
        if (ports.Any(p => NetworkPrefix.OfPort(p) == row.Prefix))
            return;

        _routes.TryGetValue(row.Prefix, out var known);   // null = a new network
        var sameNeighbor = known?.NextHop == neighbor;

        // "I can't reach it": if our line goes through this very neighbor, the line is unreachable now (step 25.3: it
        // stays 60 seconds as 16, so we tell our neighbors too; told again - its 60 seconds do not start over)
        if (row.Metric >= RipMessage.Unreachable)
        {
            if (sameNeighbor && !known!.IsUnreachable)
                _routes[row.Prefix] = MarkUnreachable(known, now);
            return;
        }

        // Keep the old line? Only when there IS one, from ANOTHER neighbor, that works (reachable, and its neighbor can be
        // reached), and is not longer than the new one (the same length -> the first one stays, so the way does not jump
        // for nothing). An unreachable line has 16 - so any real way replaces it
        if (known is not null && !sameNeighbor && IsReachable(known, ports) && known.Metric <= row.Metric)
            return;

        // A new line when the table is full - not learned
        if (known is null && _routes.Count >= MaxRoutes)
            return;

        // The sender already added 1 - so the number is kept as it is (and it is heard of now: its timer starts over)
        _routes[row.Prefix] = new LearnedRoute(row.Prefix, neighbor, row.Metric, now);
    }

    // Purpose:       Can the neighbor of a learned line be reached right now?
    // Precondition:  receives route; ports - the router's working ports.
    // Postcondition: returns true when one of the ports is in the neighbor's network.
    private static bool IsReachable(LearnedRoute route, List<NetworkInterface> ports) =>
        ports.Any(p => NetworkPrefix.OfPort(p)!.Value.Contains(route.NextHop));

    // Purpose:       Forgets what was learned (see RoutingProtocol).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - no lines, no neighbors, nothing told yet; the next update goes out at the next tick.
    public override void Reset()
    {
        _routes.Clear();
        _neighbors.Clear();   // step 25.4
        _lastTold = [];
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

        // Step 25.4: and the neighbors in it
        foreach (var neighbor in _neighbors.Values.Where(n => prefix.Contains(n.Address)).ToList())
            _neighbors.Remove(neighbor.Address);
    }
}
