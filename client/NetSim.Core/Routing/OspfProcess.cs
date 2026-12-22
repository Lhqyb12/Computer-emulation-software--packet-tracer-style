using System.Globalization;            // NumberStyles, CultureInfo
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Devices;             // NetworkDevice
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address, MacAddress, InterfaceType
using NetSim.Core.Simulation;          // IpHandler, IIpProtocolService, IpProtocol, IFrameSender, IFrameContext, Ipv4Packet

namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Steps 25.5-25.6: OSPF - the "map" protocol (link state). Unlike RIP, every router gets the MAP of the whole network
// and works out the best way by itself.
//   NEIGHBORS (25.5): every 10 seconds a Hello leaves every OSPF port (to 224.0.0.5, straight on IP - protocol 89):
//             "I am here, and I hear these routers". A neighbor that lists US hears us too -> Full. Not heard for 40
//             seconds -> gone.
//   THE MAP (25.6): every router writes ONE letter (LSA) about itself - its Full neighbors and its networks, each with the
//             cost of its port (100 divided by the speed in Mbps, at least 1: Gigabit and Fast Ethernet = 1, Ethernet =
//             10, Serial = 64 - or a cost the user typed). A new letter (a bigger number) is written only when something
//             changed. A letter that arrives and is newer than ours is kept and passed on out of the other ports
//             (flooding) - so soon every router holds the same map. A neighbor that just became Full gets our whole map.
//   THE WAY (25.6): Dijkstra's algorithm on the map - from this router outwards, always closing the nearest router
//             first - gives the cheapest way to every router, and so to every network: O lines, trusted 110 (more than
//             RIP's 120). A link counts only when BOTH routers list each other.
//   ROUTER ID: a fixed name on the map - the highest address of the router, or one the user typed.
// Simplified (on purpose): one area only, no designated router, no acknowledgements or ageing of letters.
// 🧩 The SECOND kind of RoutingProtocol (after RIP) - the router and the routing table did not change for it. It IS
// also an IIpProtocolService: the IP code hands it every packet of protocol 89.
// "sealed" = no other class can be built on this one
public sealed class OspfProcess : RoutingProtocol, IIpProtocolService
{
    // How often a Hello goes out, and after how long without one a neighbor is gone
    public static readonly TimeSpan HelloInterval = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DeadInterval = TimeSpan.FromSeconds(40);

    // "All the OSPF routers on this cable" - the official group address
    public static readonly IPv4Address OspfGroup = IPv4Address.Parse("224.0.0.5");

    // The limits - so messages can't fill the memory without end
    public const int MaxNeighbors = 64;
    public const int MaxLsas = 200;

    // The costs a user may type
    public const int MinCost = 1;
    public const int MaxCost = 65535;

    // The router's IP code - the messages go out through it
    private readonly IpHandler _ip;

    // The neighbors, by Router ID
    private readonly Dictionary<IPv4Address, OspfNeighbor> _neighbors = [];

    // The map: the newest letter of every router, by Router ID
    private readonly Dictionary<IPv4Address, OspfLsa> _database = [];

    // The ways Dijkstra found, one per network
    private readonly Dictionary<NetworkPrefix, LearnedRoute> _routes = [];

    // The costs the user typed, by port name (a port that is not here uses its default cost)
    private readonly Dictionary<string, int> _costs = new(StringComparer.Ordinal);

    // The Router ID in use now - when the router's Router ID changes, everything starts again
    private IPv4Address? _routerIdInUse;

    // The number of our last own letter - the next one gets a bigger number
    private int _ownSequence;

    // When the next Hellos go out. null = at the next tick
    private TimeSpan? _nextHello;

    // Purpose:       Builds the OSPF program of one router, and lets it take the packets of protocol 89.
    // Precondition:  receives device - the router; ip - its IP code (both not null).
    // Postcondition: returns nothing (a constructor) - OSPF is turned off (on for no network).
    public OspfProcess(NetworkDevice device, IpHandler ip)
        : base(device)
    {
        ArgumentNullException.ThrowIfNull(ip);   // null is not allowed
        _ip = ip;
        ip.ListenOnProtocol(IpProtocol.Ospf, this);
    }

    // The answers to RoutingProtocol's questions
    public override RouteKind Kind => RouteKind.Ospf;
    public override string Name => "OSPF";
    public override IPv4Address GroupAddress => OspfGroup;
    public override IReadOnlyCollection<LearnedRoute> Routes => _routes.Values;

    // The neighbors and the map (read only)
    public IReadOnlyCollection<OspfNeighbor> Neighbors => _neighbors.Values;
    public IReadOnlyCollection<OspfLsa> Database => _database.Values;

    // The Router ID the user typed, or null = chosen by itself. "private set" = only SetManualRouterId changes it
    public IPv4Address? ManualRouterId { get; private set; }

    // The Router ID: the one the user typed, or else the highest address on the router's ports; null when no port has an
    // address yet. "MaxBy" = the one with the biggest number (null when there is none)
    public IPv4Address? RouterId => ManualRouterId ??
        Device.Interfaces.Where(p => p.IPv4Configuration is not null)
            .Select(p => (IPv4Address?)p.IPv4Configuration!.Address)
            .MaxBy(a => a!.Value.Value);

    // Purpose:       Sets the Router ID by hand, or goes back to choosing it by itself.
    // Precondition:  receives routerId - an address, or null = automatic.
    // Postcondition: returns nothing - from the next tick the new Router ID is used (the neighbors and the map start
    //                again). Throws DomainException for 0.0.0.0, 255.255.255.255, a group or a loopback address.
    public void SetManualRouterId(IPv4Address? routerId)
    {
        // "is { } id" = an address was given - keep it in "id"
        if (routerId is { } id && (id.IsUnspecified || id.IsLimitedBroadcast || id.IsMulticast || id.IsLoopback))
            throw new DomainException($"{id} can't be a Router ID - type an address like 1.1.1.1.");

        ManualRouterId = routerId;
    }

    // Purpose:       The cost of one port: the one the user typed, or the default for its kind.
    // Precondition:  receives port.
    // Postcondition: returns 1 to 65535.
    public int CostOf(NetworkInterface port)
    {
        ArgumentNullException.ThrowIfNull(port);   // null is not allowed
        return _costs.TryGetValue(port.Name, out var cost) ? cost : DefaultCost(port);
    }

    // Purpose:       The default cost of a port - 100 divided by its speed in Mbps, at least 1.
    // Precondition:  receives port.
    // Postcondition: returns 64 (Serial, 1.544 Mbps), 10 (Ethernet, 10 Mbps) or 1 (Fast Ethernet, Gigabit).
    public static int DefaultCost(NetworkInterface port)
    {
        ArgumentNullException.ThrowIfNull(port);   // null is not allowed

        return port.InterfaceType switch
        {
            InterfaceType.Serial => 64,
            InterfaceType.Ethernet => 10,
            _ => 1,   // "_" = anything else (100 Mbps or faster)
        };
    }

    // Purpose:       Is the cost of a port one the user typed?
    // Precondition:  receives port.
    // Postcondition: returns true when it was typed (false = the default).
    public bool HasManualCost(NetworkInterface port) => _costs.ContainsKey(port.Name);

    // Purpose:       Sets the cost of a port by hand, or goes back to its default.
    // Precondition:  receives port - one of the router's ports; cost - 1 to 65535, or null = the default.
    // Postcondition: returns nothing - the router's letter changes at the next tick (and so the whole map). Throws
    //                DomainException when the cost is out of range or the port is not this router's.
    public void SetCost(NetworkInterface port, int? cost)
    {
        ArgumentNullException.ThrowIfNull(port);   // null is not allowed

        if (!ReferenceEquals(port.Device, Device))
            throw new DomainException($"{port.Name} is not a port of {Device.Name}.");

        if (cost is null)
        {
            _costs.Remove(port.Name);
            return;
        }

        if (cost is < MinCost or > MaxCost)
            throw new DomainException($"A cost is a whole number from {MinCost} to {MaxCost}.");

        _costs[port.Name] = cost.Value;
    }

    // Purpose:       One tick of the clock (see RoutingProtocol).
    // Precondition:  receives now; sender.
    // Postcondition: returns nothing. When OSPF is on: silent neighbors are gone; Hellos left when it was time; a new own
    //                letter was written and flooded when something changed; and the ways were worked out again.
    public override void OnTick(TimeSpan now, IFrameSender sender)
    {
        ArgumentNullException.ThrowIfNull(sender);   // null is not allowed

        if (!IsRunning || RouterId is not { } routerId)
            return;

        // A new Router ID - the old neighbors and map mean nothing (they know us by the old name)
        if (_routerIdInUse != routerId)
        {
            ClearLearned();
            _routerIdInUse = routerId;
        }

        var ports = WorkingPorts();

        // 1. Neighbors that stopped saying Hello, or whose port does not run OSPF any more, are gone.
        //    "ToList" = a copy, because the dictionary changes inside the loop
        foreach (var neighbor in _neighbors.Values.ToList())
        {
            if (now - neighbor.LastHeard >= DeadInterval || !IsActiveOn(neighbor.Port))
                _neighbors.Remove(neighbor.RouterId);
        }

        // 2. Hellos, every 10 seconds (null is never bigger than a time - so null goes on to send)
        if (!(_nextHello > now))
        {
            _nextHello = now + HelloInterval;
            foreach (var port in ports.Where(IsActiveOn))
            {
                var seen = _neighbors.Values.Where(n => n.Port == port).Select(n => n.RouterId);
                Send(port, new OspfHello(routerId, seen), sender);
            }
        }

        // 3. Our own letter: written again (a bigger number) and flooded only when it says something new
        var letter = BuildOwnLetter(routerId, ports);
        if (!_database.TryGetValue(routerId, out var old) || !old.SaysTheSameAs(letter))
        {
            _ownSequence++;
            letter = letter.WithSequence(_ownSequence);
            _database[routerId] = letter;
            Flood([letter], except: null, sender);
        }

        // 4. The ways
        RunDijkstra(routerId, ports, now);
    }

    // Purpose:       Writes this router's letter as it is now.
    // Precondition:  receives routerId; ports - the working ports.
    // Postcondition: returns the letter (number 0 - the caller numbers it): the Full neighbors, and the networks of the
    //                OSPF ports, each with the port's cost, sorted so that the same state always gives the same letter.
    private OspfLsa BuildOwnLetter(IPv4Address routerId, List<NetworkInterface> ports)
    {
        var active = ports.Where(IsActiveOn).ToList();

        var links = _neighbors.Values
            .Where(n => n.State == OspfNeighborState.Full && active.Contains(n.Port))
            .Select(n => new OspfLink(n.RouterId, CostOf(n.Port)))
            .OrderBy(l => l.NeighborId.Value);

        // "GroupBy" = one line per network (two ports in one network - the cheaper one)
        var networks = active
            .GroupBy(p => NetworkPrefix.OfPort(p)!.Value)
            .Select(g => new OspfStub(g.Key, g.Min(CostOf)))
            .OrderBy(s => s.Prefix.Network.Value)
            .ThenBy(s => s.Prefix.Mask.PrefixLength);

        return new OspfLsa(routerId, 0, links, networks);
    }

    // Purpose:       Dijkstra's algorithm on the map - the cheapest way to every router, and so to every network.
    // Precondition:  receives routerId - this router; ports - the working ports; now.
    // Postcondition: returns nothing - the O lines are the cheapest ways (a network of our own ports is not one of them).
    private void RunDijkstra(IPv4Address routerId, List<NetworkInterface> ports, TimeSpan now)
    {
        // The cost of the cheapest way found so far to each router, and its FIRST router after us
        var cost = new Dictionary<IPv4Address, int> { [routerId] = 0 };
        var firstHop = new Dictionary<IPv4Address, IPv4Address>();
        var closed = new List<IPv4Address>();   // in the order they were closed - the nearest first

        while (true)
        {
            // The nearest router that is not closed yet (on a tie - the lower Router ID, so the result never jumps)
            var open = cost.Keys.Where(r => !closed.Contains(r)).ToList();
            if (open.Count == 0)
                break;

            var nearest = open.OrderBy(r => cost[r]).ThenBy(r => r.Value).First();
            closed.Add(nearest);   // its cost is final now - no way to it can be cheaper

            if (!_database.TryGetValue(nearest, out var letter))
                continue;   // no letter from it yet - we can't go on through it

            foreach (var link in letter.Links)
            {
                // A link counts only when the other router lists this one too (they hear each other)
                if (!_database.TryGetValue(link.NeighborId, out var other) || !other.Links.Any(l => l.NeighborId == nearest))
                    continue;

                var through = cost[nearest] + link.Cost;
                if (!cost.TryGetValue(link.NeighborId, out var known) || through < known)
                {
                    cost[link.NeighborId] = through;

                    // The first router after us: the neighbor itself when we are next to it, otherwise the same as the
                    // first router on the way to "nearest"
                    firstHop[link.NeighborId] = nearest == routerId ? link.NeighborId : firstHop[nearest];
                }
            }
        }

        // The networks: for each one the cheapest (router cost + the network's cost there). Our own are left out
        var own = ports.Select(p => NetworkPrefix.OfPort(p)!.Value).ToHashSet();
        var best = new Dictionary<NetworkPrefix, LearnedRoute>();

        foreach (var router in closed.Where(r => r != routerId))
        {
            // The address of the first router - only through a Full neighbor we hear right now
            if (!_neighbors.TryGetValue(firstHop[router], out var neighbor) || neighbor.State != OspfNeighborState.Full)
                continue;

            foreach (var network in _database[router].Networks.Where(n => !own.Contains(n.Prefix)))
            {
                var total = cost[router] + network.Cost;
                if (!best.TryGetValue(network.Prefix, out var line) || total < line.Metric)
                    best[network.Prefix] = new LearnedRoute(network.Prefix, neighbor.Address, total, now);
            }
        }

        _routes.Clear();
        foreach (var (prefix, line) in best)
            _routes[prefix] = line;
    }

    // Purpose:       Handles an OSPF message that reached the router (see RoutingProtocol and IIpProtocolService).
    // Precondition:  receives inPort, packet, context.
    // Postcondition: returns nothing. A Hello updated the neighbor (a neighbor that just became Full got our whole map);
    //                an Update kept the newer letters and passed them on. Ignored: OSPF does not work on this port, the
    //                sender is not another router in the port's network, or it has our own Router ID.
    public override void Receive(NetworkInterface inPort, Ipv4Packet packet, IFrameContext context)
    {
        ArgumentNullException.ThrowIfNull(inPort);   // null is not allowed
        ArgumentNullException.ThrowIfNull(packet);
        ArgumentNullException.ThrowIfNull(context);

        if (packet.Payload is not OspfMessage message || !IsActiveOn(inPort) || _routerIdInUse is not { } routerId ||
            message.RouterId == routerId)
            return;

        // Only from a NEIGHBOR: an address in this port's network, and not one of our own
        if (!NetworkPrefix.OfPort(inPort)!.Value.Contains(packet.Source) || IpHandler.IsOwnAddress(WorkingPorts(), packet.Source))
            return;

        if (message is OspfHello hello)
            ReceiveHello(inPort, packet.Source, hello, routerId, context);
        else if (message is OspfUpdate update && _neighbors.ContainsKey(update.RouterId))
            ReceiveUpdate(inPort, update, routerId, context);
    }

    // Purpose:       A Hello from a neighbor.
    // Precondition:  receives inPort; source - its address; hello; routerId - ours; context.
    // Postcondition: returns nothing - the neighbor is Init (it does not list us) or Full (it does); a new neighbor gets
    //                our Hello at the next tick, and one that just became Full gets our whole map now.
    private void ReceiveHello(NetworkInterface inPort, IPv4Address source, OspfHello hello, IPv4Address routerId, IFrameContext context)
    {
        _neighbors.TryGetValue(hello.RouterId, out var known);   // null = a new neighbor

        if (known is null && _neighbors.Count >= MaxNeighbors)
            return;

        var state = hello.Seen.Contains(routerId) ? OspfNeighborState.Full : OspfNeighborState.Init;
        _neighbors[hello.RouterId] = new OspfNeighbor(hello.RouterId, source, inPort, context.Now, state);

        // A new neighbor - say Hello back at once, so it hears us without waiting 10 seconds
        if (known is null)
            _nextHello = null;

        // Just became Full - give it the whole map (later changes reach it by flooding)
        if (state == OspfNeighborState.Full && known?.State != OspfNeighborState.Full)
            SendLetters(inPort, _database.Values.ToList(), context);
    }

    // Purpose:       An Update from a neighbor - keeps the letters that are newer than ours, and floods them on.
    // Precondition:  receives inPort; update; routerId - ours; context.
    // Postcondition: returns nothing. A letter about US with a number not smaller than ours: our next letter gets a bigger
    //                number (an old letter of ours from before a restart is replaced everywhere).
    private void ReceiveUpdate(NetworkInterface inPort, OspfUpdate update, IPv4Address routerId, IFrameContext context)
    {
        var newer = new List<OspfLsa>();

        foreach (var letter in update.Lsas)
        {
            if (letter.RouterId == routerId)
            {
                // Our own letter came back with a number we did not use - write a newer one at the next tick
                if (letter.Sequence >= _ownSequence && !(_database.TryGetValue(routerId, out var mine) && mine.Sequence == letter.Sequence))
                {
                    _ownSequence = letter.Sequence;
                    _database.Remove(routerId);
                }
                continue;
            }

            _database.TryGetValue(letter.RouterId, out var known);
            if (known is not null && letter.Sequence <= known.Sequence)
                continue;   // not newer - nothing to do (and it is not passed on again: this stops the flooding)

            if (known is null && _database.Count >= MaxLsas)
                continue;   // the map is full

            _database[letter.RouterId] = letter;
            newer.Add(letter);
        }

        // Passed on out of the OTHER ports - the port it came from already has it
        if (newer.Count > 0)
            Flood(newer, except: inPort, context);
    }

    // Purpose:       Floods letters out of every OSPF port that has a neighbor (except one).
    // Precondition:  receives letters; except - a port to skip, or null; sender.
    // Postcondition: returns nothing - the letters are on their way.
    private void Flood(IReadOnlyList<OspfLsa> letters, NetworkInterface? except, IFrameSender sender)
    {
        foreach (var port in WorkingPorts().Where(p => p != except && IsActiveOn(p) && _neighbors.Values.Any(n => n.Port == p)))
            SendLetters(port, letters, sender);
    }

    // Purpose:       Sends letters out of one port, at most 25 in a message.
    // Precondition:  receives port; letters; sender.
    // Postcondition: returns nothing (nothing is sent when there are no letters or no Router ID).
    private void SendLetters(NetworkInterface port, IReadOnlyList<OspfLsa> letters, IFrameSender sender)
    {
        if (_routerIdInUse is not { } routerId)
            return;

        // "Chunk" = cut the list into parts of at most 25
        foreach (var part in letters.Chunk(OspfUpdate.MaxLsas))
            Send(port, new OspfUpdate(routerId, part), sender);
    }

    // Purpose:       Sends one OSPF message out of a port, to the OSPF group.
    // Precondition:  receives port - a working port; message; sender.
    // Postcondition: returns nothing. TTL 1 = it never leaves this cable.
    private void Send(NetworkInterface port, OspfMessage message, IFrameSender sender) =>
        _ip.SendDirect(port, MacAddress.ForMulticast(OspfGroup), port.IPv4Configuration!.Address, OspfGroup, message, sender, ttl: 1);

    // Purpose:       Forgets the neighbors, the map and the ways.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - Hellos go out at the next tick.
    private void ClearLearned()
    {
        _neighbors.Clear();
        _database.Clear();
        _routes.Clear();
        _nextHello = null;
    }

    // Purpose:       Forgets everything that was learned (see RoutingProtocol).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - like ClearLearned; the Router ID is chosen again at the next tick. The number of
    //                our letters is kept, so our next letter is newer than any old one the others still hold.
    public override void Reset()
    {
        ClearLearned();
        _routerIdInUse = null;
    }

    // Purpose:       OSPF was turned on / off for a network (see RoutingProtocol).
    // Precondition:  receives prefix; enabled.
    // Postcondition: returns nothing. On: Hellos go out at the next tick. Off: the neighbors in that network are gone
    //                (the router's letter changes at the next tick).
    protected override void OnNetworkChanged(NetworkPrefix prefix, bool enabled)
    {
        if (enabled)
        {
            _nextHello = null;
            return;
        }

        foreach (var neighbor in _neighbors.Values.Where(n => prefix.Contains(n.Address)).ToList())
            _neighbors.Remove(neighbor.RouterId);
    }

    // ----- Saving (step 25.7) -----

    // Purpose:       Writes the typed costs as one text for the saved settings.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "GigabitEthernet0/1=100" ("" when none was typed).
    public string CostsToSettingsText() =>
        string.Join(";", _costs.Select(c => $"{c.Key}={c.Value.ToString(CultureInfo.InvariantCulture)}"));

    // Purpose:       Reads the typed costs back (CostsToSettingsText).
    // Precondition:  receives text - the saved text, or null.
    // Postcondition: returns nothing - the costs that could be read (a damaged part, or a port this router does not
    //                have, is skipped).
    public void LoadCostsSettingsText(string? text)
    {
        _costs.Clear();

        foreach (var part in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var pieces = part.Split('=');   // "GigabitEthernet0/1=100" -> the port's name and the cost
            if (pieces.Length == 2 &&
                int.TryParse(pieces[1], NumberStyles.None, CultureInfo.InvariantCulture, out var cost) &&
                cost is >= MinCost and <= MaxCost &&
                Device.Interfaces.Any(p => p.Name == pieces[0]))
            {
                _costs[pieces[0]] = cost;
            }
        }
    }
}
