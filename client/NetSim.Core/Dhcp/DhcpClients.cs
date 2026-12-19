using NetSim.Core.Networking;   // NetworkInterface
using NetSim.Core.Simulation;   // IUdpService, IpHandler, Ipv4Packet, UdpDatagram, IFrameContext, IFrameSender

namespace NetSim.Core.Dhcp;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 23: the DHCP clients of one PC, laptop or server - one for each port set to "DHCP" instead of "Static".
// It listens on UDP port 68 and hands each server answer to the client of the port it came in on; the clock ticks all
// of them. Which ports use DHCP is a setting (saved with the project); the clients' state is not (they ask again).
// ": IUdpService" = it is a program that listens on a UDP port. "sealed" = no other class can be built on this one
public sealed class DhcpClients : IUdpService
{
    private readonly IpHandler _ip;                                   // the device's IP code
    private readonly Dictionary<NetworkInterface, DhcpClient> _clients = [];   // the ports that use DHCP -> their client

    // Purpose:       Builds the (empty) set of DHCP clients of one device.
    // Precondition:  receives ip - the device's IP code (not null).
    // Postcondition: returns nothing (a constructor).
    public DhcpClients(IpHandler ip)
    {
        ArgumentNullException.ThrowIfNull(ip);   // null is not allowed
        _ip = ip;
    }

    // The clients, one per DHCP port
    public IEnumerable<DhcpClient> All => _clients.Values;

    // Purpose:       Does a port get its address from DHCP?
    // Precondition:  receives port.
    // Postcondition: returns true when it is set to DHCP.
    public bool Uses(NetworkInterface port) => _clients.ContainsKey(port);

    // Purpose:       Gives a port's DHCP client.
    // Precondition:  receives port.
    // Postcondition: returns the client, or null when the port is Static.
    public DhcpClient? For(NetworkInterface port) => _clients.GetValueOrDefault(port);

    // Purpose:       Sets a port to DHCP (it does not ask yet - Start / StartAll does).
    // Precondition:  receives port - one of the device's ports with a MAC address.
    // Postcondition: returns the port's client (the existing one when it already used DHCP).
    public DhcpClient Enable(NetworkInterface port)
    {
        ArgumentNullException.ThrowIfNull(port);

        if (!_clients.TryGetValue(port, out var client))
        {
            client = new DhcpClient(port, _ip);
            _clients[port] = client;
        }

        return client;
    }

    // Purpose:       Sets a port back to Static: its DHCP address is taken off.
    // Precondition:  receives port.
    // Postcondition: returns true when it used DHCP.
    public bool Disable(NetworkInterface port)
    {
        if (!_clients.Remove(port, out var client))
            return false;

        client.Stop();
        return true;
    }

    // Purpose:       Makes every DHCP port ask for an address (a project was opened - like computers that were turned on).
    // Precondition:  receives now; sender.
    // Postcondition: returns nothing - every client sent a Discover.
    public void StartAll(TimeSpan now, IFrameSender sender)
    {
        foreach (var client in _clients.Values)
            client.Start(now, sender);
    }

    // Purpose:       One tick of the clock for every client (see DhcpClient.OnTick).
    // Precondition:  receives now; sender.
    // Postcondition: returns nothing.
    public void OnTick(TimeSpan now, IFrameSender sender)
    {
        foreach (var client in _clients.Values)
            client.OnTick(now, sender);
    }

    // Purpose:       A DHCP answer arrived on UDP port 68 (see IUdpService) - for the client of the port it came in on.
    // Precondition:  receives inPort; packet; datagram; context.
    // Postcondition: returns nothing - that client handled it (a port that is Static ignores it).
    public void Receive(NetworkInterface inPort, Ipv4Packet packet, UdpDatagram datagram, IFrameContext context)
    {
        ArgumentNullException.ThrowIfNull(inPort);
        ArgumentNullException.ThrowIfNull(datagram);
        ArgumentNullException.ThrowIfNull(context);

        if (datagram.Payload is DhcpMessage message && _clients.TryGetValue(inPort, out var client))
            client.Receive(message, context.Now, context);
    }
}
