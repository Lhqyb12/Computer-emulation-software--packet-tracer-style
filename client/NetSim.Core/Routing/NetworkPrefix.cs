using System.Globalization;     // NumberStyles, CultureInfo
using NetSim.Core.Networking;   // IPv4Address, SubnetMask, NetworkInterface

namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25.2: a whole network - its address AND its mask together, e.g. 10.0.0.0/24. (Without the mask, "10.0.0.0" does
// not say how big the network is - the problem of RIP version 1.)
// "readonly record struct" = can't change after it is made, compared by value, copied like a number
public readonly record struct NetworkPrefix(IPv4Address Network, SubnetMask Mask)
{
    // Purpose:       The network of a port.
    // Precondition:  receives port - a port (not null).
    // Postcondition: returns the network of its IP address, or null when the port has no IP address.
    public static NetworkPrefix? OfPort(NetworkInterface port)
    {
        ArgumentNullException.ThrowIfNull(port);   // null is not allowed

        // "is { } ip" = the port has an IP setting - keep it in "ip"
        return port.IPv4Configuration is { } ip
            ? new NetworkPrefix(ip.SubnetMask.NetworkOf(ip.Address), ip.SubnetMask)
            : null;
    }

    // Purpose:       Is an address inside this network?
    // Precondition:  receives address.
    // Postcondition: returns true when its network part is this network.
    public bool Contains(IPv4Address address) => Mask.NetworkOf(address) == Network;

    // Purpose:       Reads a network from its text (ToString).
    // Precondition:  receives text - e.g. "10.0.0.0/24", or anything else.
    // Postcondition: returns true and the network in "prefix" when the text is a valid one; false otherwise - a damaged
    //                saved value is skipped, never a crash.
    public static bool TryParse(string? text, out NetworkPrefix prefix)
    {
        prefix = default;   // needed even when false is returned

        // "10.0.0.0/24" -> "10.0.0.0" and "24"
        var parts = text?.Split('/');
        if (parts is not { Length: 2 } ||
            !IPv4Address.TryParse(parts[0], out var network) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
            length > 32)
            return false;

        // "10.0.0.5/24" is a device's address, not a network's
        var mask = SubnetMask.FromPrefixLength(length);
        if (mask.NetworkOf(network) != network)
            return false;

        prefix = new NetworkPrefix(network, mask);
        return true;
    }

    // Purpose:       Writes the network as text.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "10.0.0.0/24".
    public override string ToString() => $"{Network}/{Mask.PrefixLength.ToString(CultureInfo.InvariantCulture)}";
}
