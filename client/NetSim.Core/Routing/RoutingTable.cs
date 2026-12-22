using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address, SubnetMask
using NetSim.Core.Simulation;          // INextHopResolver, NextHop, HostNextHopResolver

namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 21: a router's routing table - "a letter for this network leaves from that port, to that next device".
// Three kinds of line:
//   - CONNECTED (C): the network of every port that has an IP address, is on and has a cable. They are NOT stored - they
//     are worked out from the ports every time, so they are always right (unplug a cable -> its line is gone).
//   - STATIC (S): lines the user adds (network, mask, next hop). They are stored, and saved with the project.
//   - LEARNED (step 25.2: R = RIP): lines a dynamic routing protocol learned from the neighbor routers. The protocol keeps
//     them; the table only asks every protocol for its lines. They are not saved - they are learned again.
// Choosing a line: the MOST EXACT one wins - the longest mask ("longest prefix match"); on a tie the more TRUSTED kind -
// the lower administrative distance (C = 0, S = 1, R = 120); still a tie - the shorter way (the lower metric).
// A static line is used only while its next hop is in the network of a working port (otherwise it waits, inactive).
// 🧩 It IS an INextHopResolver - the router gives it to its IP code, so the same IP code routes by this table.
// THREADS: used only on the thread that owns the network (the UI thread).
// "sealed" = no other class can be built on this one
public sealed class RoutingTable : INextHopResolver
{
    // The most static routes one router may hold
    public const int MaxStaticRoutes = 64;

    // The static routes, in the order they were added
    private readonly List<StaticRoute> _staticRoutes = [];

    // The static routes (read only - change them with AddStatic / RemoveStatic)
    public IReadOnlyList<StaticRoute> StaticRoutes => _staticRoutes;

    // Step 25.2: the dynamic routing protocols that give lines to this table. 🧩 The table does not know which kinds they
    // are (RIP today, OSPF later) - only that each one is a RoutingProtocol
    private readonly List<RoutingProtocol> _protocols = [];

    // The protocols (read only - added with AddProtocol)
    public IReadOnlyList<RoutingProtocol> Protocols => _protocols;

    // Purpose:       Step 25.2 - connects a dynamic routing protocol to the table (the router does it once, when it is built).
    // Precondition:  receives protocol (not null).
    // Postcondition: returns nothing - from now on the lines it learns are lines of this table.
    public void AddProtocol(RoutingProtocol protocol)
    {
        ArgumentNullException.ThrowIfNull(protocol);   // null is not allowed
        _protocols.Add(protocol);
    }

    // Purpose:       Adds a static route.
    // Precondition:  receives route - a checked route (StaticRoute.Create); ports - the router's ports.
    // Postcondition: returns nothing - the route is in the table. Throws DomainException, with a clear reason, when the
    //                same route is already there, the table already holds MaxStaticRoutes, or the next hop is one of the
    //                router's own addresses.
    public void AddStatic(StaticRoute route, IEnumerable<NetworkInterface> ports)
    {
        ArgumentNullException.ThrowIfNull(route);   // null is not allowed
        ArgumentNullException.ThrowIfNull(ports);

        // "Contains" uses the record's equality - the same three values = the same route
        if (_staticRoutes.Contains(route))
            throw new DomainException($"The route {route} is already in the table.");

        if (_staticRoutes.Count >= MaxStaticRoutes)
            throw new DomainException($"A router holds at most {MaxStaticRoutes} static routes.");

        // Handing letters to ourselves would make them go round inside the router
        if (IpHandler.IsOwnAddress(ports, route.NextHop))
            throw new DomainException($"The next hop {route.NextHop} is this router's own address - type the address of the NEXT router.");

        _staticRoutes.Add(route);
    }

    // Purpose:       Removes a static route.
    // Precondition:  receives route.
    // Postcondition: returns true when it was in the table (and is gone now), false when it was not there.
    public bool RemoveStatic(StaticRoute route) => _staticRoutes.Remove(route);

    // Purpose:       Replaces all the static routes (loading a saved project).
    // Precondition:  receives routes - the saved routes.
    // Postcondition: returns nothing - the table holds them (a second copy, or any beyond MaxStaticRoutes, is skipped).
    public void ReplaceStatic(IEnumerable<StaticRoute> routes)
    {
        ArgumentNullException.ThrowIfNull(routes);   // null is not allowed

        _staticRoutes.Clear();
        foreach (var route in routes)
        {
            if (_staticRoutes.Count < MaxStaticRoutes && !_staticRoutes.Contains(route))
                _staticRoutes.Add(route);
        }
    }

    // Purpose:       Gives every line of the table, for the screen: the connected networks, the static routes, and (step
    //                25.2) the learned routes.
    // Precondition:  receives ports - the router's ports.
    // Postcondition: returns the lines sorted by network (as a number), then by mask length, then the most trusted first.
    //                A static or learned line whose next hop is not reachable has Port = null (step 25.3: so does a
    //                learned line that became unreachable). A learned line has
    //                IsOverruled = true when a more trusted line in use knows the same network.
    public IReadOnlyList<RouteEntry> GetEntries(IEnumerable<NetworkInterface> ports)
    {
        ArgumentNullException.ThrowIfNull(ports);   // null is not allowed

        var usable = HostNextHopResolver.UsablePorts(ports);

        // C: one line per usable port - its own network
        var connected = usable.Select(p => new RouteEntry(
            RouteKind.Connected,
            p.IPv4Configuration!.SubnetMask.NetworkOf(p.IPv4Configuration.Address),
            p.IPv4Configuration.SubnetMask,
            p,
            NextHop: null,
            Static: null));

        // S: one line per static route, with the port that leads to its next hop (null = not reachable now)
        var statics = _staticRoutes.Select(r => new RouteEntry(
            RouteKind.Static, r.Network, r.Mask, PortTowards(usable, r.NextHop), r.NextHop, r));

        // "ToList" = worked out once - the learned lines below are compared with them
        var entries = connected.Concat(statics).ToList();

        // Step 25.2: one line per learned route of every protocol, the most trusted protocol first.
        // "SelectMany" = the lines of all the protocols, joined into one list
        var learned = _protocols
            .OrderBy(p => p.Kind.AdministrativeDistance())
            .SelectMany(p => p.Routes, (p, r) => new RouteEntry(
                p.Kind, r.Prefix.Network, r.Prefix.Mask,
                r.IsUnreachable ? null : PortTowards(usable, r.NextHop),   // step 25.3: an unreachable line is never used
                r.NextHop, Static: null, r.Metric, LastHeard: p.ShowsAge ? r.LastHeard : null));

        foreach (var line in learned)
        {
            // Is there already a more trusted line, in use, for exactly the same network? Then this one only waits
            var overruled = entries.Any(e => e.IsActive && e.Network == line.Network && e.Mask == line.Mask &&
                                             e.Kind.AdministrativeDistance() < line.Kind.AdministrativeDistance());
            entries.Add(line with { IsOverruled = overruled });   // "with" = a copy with one value changed
        }

        return entries
            .OrderBy(e => e.Network.Value)
            .ThenBy(e => e.Mask.PrefixLength)
            .ThenBy(e => e.Kind.AdministrativeDistance())
            .ToList();
    }

    // Purpose:       Decides where a letter for an IP address goes first (see INextHopResolver) - by the most exact line.
    // Precondition:  receives ports - the router's ports; destination - the final destination.
    // Postcondition: returns the next hop: the destination itself (a connected network), or the next hop of a static / learned line
    //                (ViaGateway = true). Throws DomainException, with a clear reason, when: the router has no working
    //                port with an IP address; destination is one of its own addresses; or no line matches it.
    public NextHop ResolveNextHop(IEnumerable<NetworkInterface> ports, IPv4Address destination)
    {
        ArgumentNullException.ThrowIfNull(ports);   // null is not allowed

        var usable = HostNextHopResolver.UsablePorts(ports);

        if (usable.Count == 0)
            throw new DomainException("This router has no connected port with an IP address. Give a port an IP address and plug in a cable.");

        if (usable.Any(p => p.IPv4Configuration!.Address == destination))
            throw new DomainException($"{destination} is this router's own address.");

        // The lines that are in use now and match the destination (its network part under the line's mask = the line's
        // network). The most exact first: the longest mask; on a tie the most trusted kind (the lower administrative
        // distance - step 25.2; until then it was simply "C before S"); still a tie - the fewest routers on the way
        var best = GetEntries(ports)
            .Where(e => e.IsActive && e.Mask.NetworkOf(destination) == e.Network)
            .OrderByDescending(e => e.Mask.PrefixLength)
            .ThenBy(e => e.Kind.AdministrativeDistance())
            .ThenBy(e => e.Metric)
            .FirstOrDefault();

        if (best is null)
            throw new DomainException($"No route to {destination} - the routing table has no line for it.");

        // Connected: straight to the destination. Static / learned: to its next hop ("!" = an active line has a port and a next hop)
        return best.Kind == RouteKind.Connected
            ? new NextHop(best.Port!, destination, ViaGateway: false)
            : new NextHop(best.Port!, best.NextHop!.Value, ViaGateway: true);
    }

    // Purpose:       Writes the static routes as one text for the saved settings.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "172.16.0.0/24>10.0.0.2;0.0.0.0/0>10.0.0.2" ("" when there are none).
    public string ToSettingsText() => string.Join(";", _staticRoutes.Select(r => r.ToSettingsText()));

    // Purpose:       Reads the static routes back from their saved text (ToSettingsText).
    // Precondition:  receives text - the saved text, or null.
    // Postcondition: returns nothing - the table holds the routes that could be read (damaged parts are skipped).
    public void LoadSettingsText(string? text)
    {
        var routes = new List<StaticRoute>();

        // "RemoveEmptyEntries" = "" or ";;" give no parts
        foreach (var part in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (StaticRoute.TryParseSettingsText(part, out var route))
                routes.Add(route!);
        }

        ReplaceStatic(routes);
    }

    // Purpose:       Finds the working port whose network holds an address (where a next hop is reached).
    // Precondition:  receives usable - the router's working IP ports; address - e.g. a next hop.
    // Postcondition: returns the port, or null when no port's network holds the address.
    private static NetworkInterface? PortTowards(List<NetworkInterface> usable, IPv4Address address) =>
        usable.FirstOrDefault(p => p.IPv4Configuration!.SubnetMask.SameNetwork(p.IPv4Configuration.Address, address));
}
