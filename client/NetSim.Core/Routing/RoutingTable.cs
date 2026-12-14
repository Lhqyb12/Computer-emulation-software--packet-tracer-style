using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address, SubnetMask
using NetSim.Core.Simulation;          // INextHopResolver, NextHop, HostNextHopResolver

namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 21: a router's routing table - "a letter for this network leaves from that port, to that next device".
// Two kinds of line:
//   - CONNECTED (C): the network of every port that has an IP address, is on and has a cable. They are NOT stored - they
//     are worked out from the ports every time, so they are always right (unplug a cable -> its line is gone).
//   - STATIC (S): lines the user adds (network, mask, next hop). They are stored, and saved with the project.
// Choosing a line: the MOST EXACT one wins - the longest mask ("longest prefix match"); on a tie a connected line beats
// a static one (like Cisco: a network the router is connected to is more trustworthy than a typed one).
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

    // Purpose:       Gives every line of the table, for the screen: the connected networks and the static routes.
    // Precondition:  receives ports - the router's ports.
    // Postcondition: returns the lines sorted by network (as a number), then by mask length, connected before static.
    //                An inactive static line has Port = null.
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

        return connected.Concat(statics)
            .OrderBy(e => e.Network.Value)
            .ThenBy(e => e.Mask.PrefixLength)
            .ThenBy(e => e.Kind)
            .ToList();
    }

    // Purpose:       Decides where a letter for an IP address goes first (see INextHopResolver) - by the most exact line.
    // Precondition:  receives ports - the router's ports; destination - the final destination.
    // Postcondition: returns the next hop: the destination itself (a connected network), or a static route's next hop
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
        // network). The most exact first: the longest mask; on a tie, connected (0) before static (1)
        var best = GetEntries(ports)
            .Where(e => e.IsActive && e.Mask.NetworkOf(destination) == e.Network)
            .OrderByDescending(e => e.Mask.PrefixLength)
            .ThenBy(e => e.Kind)
            .FirstOrDefault();

        if (best is null)
            throw new DomainException($"No route to {destination} - the routing table has no line for it.");

        // Connected: straight to the destination. Static: to its next hop ("!" = an active line has a port and a next hop)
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
