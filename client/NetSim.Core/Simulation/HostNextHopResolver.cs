using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 21: how an END device (PC, laptop, server) decides where something goes first - the rule of the lessons:
// the same network -> straight to the destination; another network -> to the default gateway (the router).
// (Steps 19-20 had this code inside ArpHandler.ResolveNextHop; it moved here, so a router can give its routing table
// instead - both are INextHopResolver.)
// "sealed" = no other class can be built on this one
public sealed class HostNextHopResolver : INextHopResolver
{
    // The one object every end device shares - it keeps no data of its own, so one is enough.
    // "static readonly" = made once, never replaced
    public static readonly HostNextHopResolver Instance = new();

    // Purpose:       Builds the resolver. Private - use Instance.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing (a constructor).
    private HostNextHopResolver()
    {
    }

    // Purpose:       Decides where something addressed to an IP address goes first (see INextHopResolver).
    // Precondition:  receives ports - the device's ports; destination - the final destination.
    // Postcondition: returns the next hop: the destination itself, out of the port in its network; or the default
    //                gateway (ViaGateway = true). Throws DomainException, with a clear reason, when: destination is the
    //                device's own address; the device has no working port with an IP address; or the destination is in
    //                another network and there is no default gateway.
    public NextHop ResolveNextHop(IEnumerable<NetworkInterface> ports, IPv4Address destination)
    {
        ArgumentNullException.ThrowIfNull(ports);   // null is not allowed

        // The ports that can speak IP: they have an IP address and a MAC address, are on, and have a cable.
        // ToList = a list we can look through more than once
        var ipPorts = UsablePorts(ports);

        if (ipPorts.Count == 0)
            throw new DomainException("This device has no connected port with an IP address. Give a port an IP address and plug in a cable.");

        // Sending to our own address over the network makes no sense
        if (ipPorts.Any(p => p.IPv4Configuration!.Address == destination))
            throw new DomainException($"{destination} is this device's own address.");

        // 1. Is the destination in the network of one of our ports? Then it goes straight to it, from that port
        var port = ipPorts.FirstOrDefault(p => p.IPv4Configuration!.SubnetMask.SameNetwork(p.IPv4Configuration.Address, destination));
        if (port is not null)
            return new NextHop(port, destination, ViaGateway: false);

        // 2. No - it is in ANOTHER network. Then the next step is the router: our default gateway
        port = ipPorts.FirstOrDefault(p => p.IPv4DefaultGateway is not null);

        if (port is null)
            throw new DomainException($"{destination} is in another network, and no default gateway is set - this device does not know where to send it.");

        // ".Value" = the address inside the "IPv4Address?"
        return new NextHop(port, port.IPv4DefaultGateway!.Value, ViaGateway: true);
    }

    // Purpose:       The ports that can send IP: they have an IP address and a MAC address, are on, and have a cable.
    // Precondition:  receives ports - a device's ports (not null).
    // Postcondition: returns them as a list (in the device's order). "internal" = the routing table uses it too.
    internal static List<NetworkInterface> UsablePorts(IEnumerable<NetworkInterface> ports) =>
        ports.Where(p => p.IPv4Configuration is not null && p.MacAddress is not null && p.IsEnabled && p.IsConnected).ToList();
}
