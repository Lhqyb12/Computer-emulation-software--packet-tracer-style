using System.Globalization;            // CultureInfo - numbers written the same way on every computer
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Networking;          // IPv4Address, SubnetMask

namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 21: one STATIC route - a line the user adds to a router's routing table: "letters for this network go to this
// next hop" - like the Cisco command "ip route 172.16.0.0 255.255.255.0 10.0.0.2".
// It is part of the router's settings, so it is saved with the project.
// "sealed record" = a small class that only holds values; two routes with the same three values are EQUAL (so the
// table can refuse a second copy). Private constructor - use Create, which checks the values
public sealed record StaticRoute
{
    // Purpose:       Builds a route from values that were already checked.
    // Precondition:  receives network, mask, nextHop.
    // Postcondition: returns nothing (a constructor).
    private StaticRoute(IPv4Address network, SubnetMask mask, IPv4Address nextHop)
    {
        Network = network;
        Mask = mask;
        NextHop = nextHop;
    }

    // The destination network, e.g. 172.16.0.0 - always "clean": its host part is all zeros
    public IPv4Address Network { get; }

    // Its mask, e.g. 255.255.255.0 (/24). 0.0.0.0 (/0) = the default route - it matches every address
    public SubnetMask Mask { get; }

    // Where letters for that network are handed: the IP address of the next router, in a network this router is
    // connected to
    public IPv4Address NextHop { get; }

    // true for the default route 0.0.0.0/0 - "everything that has no other line"
    public bool IsDefaultRoute => Mask.PrefixLength == 0;

    // Purpose:       Checks the three values and builds the route.
    // Precondition:  receives network, mask, nextHop - as the user typed them.
    // Postcondition: returns the route. Throws DomainException, with a clear reason, when: the network has bits outside
    //                the mask (e.g. 172.16.0.5 with /24 - like Cisco's "Inconsistent address and mask"); or the next hop
    //                is not a usable single address (0.0.0.0, 255.255.255.255, a multicast or a loopback address).
    public static StaticRoute Create(IPv4Address network, SubnetMask mask, IPv4Address nextHop)
    {
        // The network must be the network part of itself - otherwise the user probably typed a host address
        var clean = mask.NetworkOf(network);
        if (clean != network)
            throw new DomainException($"{network}/{mask.PrefixLength} is not a network address - with this mask the network is {clean}.");

        // The next hop must be one real device
        if (nextHop.IsUnspecified || nextHop.IsLimitedBroadcast || nextHop.IsMulticast || nextHop.IsLoopback)
            throw new DomainException($"{nextHop} can't be a next hop - type the IP address of the next router.");

        return new StaticRoute(network, mask, nextHop);
    }

    // Purpose:       Writes the route the way the screen shows it.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "172.16.0.0/24 via 10.0.0.2".
    public override string ToString() => $"{Network}/{Mask.PrefixLength} via {NextHop}";

    // Purpose:       Writes the route as a short text for the saved settings.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "172.16.0.0/24>10.0.0.2".
    public string ToSettingsText() =>
        $"{Network}/{Mask.PrefixLength.ToString(CultureInfo.InvariantCulture)}>{NextHop}";

    // Purpose:       Reads a route back from its saved text (ToSettingsText).
    // Precondition:  receives text - e.g. "172.16.0.0/24>10.0.0.2", or anything else.
    // Postcondition: returns true and the route in "route" when the text is a valid route; false (and null) otherwise -
    //                a damaged saved value is skipped, never a crash.
    public static bool TryParseSettingsText(string? text, out StaticRoute? route)
    {
        route = null;

        // "172.16.0.0/24>10.0.0.2" -> "172.16.0.0/24" and "10.0.0.2"; then "172.16.0.0" and "24"
        var parts = text?.Split('>');
        if (parts is not { Length: 2 })
            return false;

        var networkParts = parts[0].Split('/');
        if (networkParts.Length != 2 ||
            !IPv4Address.TryParse(networkParts[0], out var network) ||
            !int.TryParse(networkParts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var prefix) ||
            prefix > 32 ||
            !IPv4Address.TryParse(parts[1], out var nextHop))
            return false;

        try
        {
            route = Create(network, SubnetMask.FromPrefixLength(prefix), nextHop);
            return true;
        }
        catch (DomainException)
        {
            return false;   // the values do not make a valid route
        }
    }
}
