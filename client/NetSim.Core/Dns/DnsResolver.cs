using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Dhcp;                // DhcpClients
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address
using NetSim.Core.Simulation;          // IUdpService, IpHandler, Ipv4Packet, UdpDatagram, UdpPorts, IFrameContext, IFrameSender

namespace NetSim.Core.Dns;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 24: the DNS CLIENT of a PC, laptop or server - it turns a name into an address:
//   1. In the DNS CACHE (remembered answers, until their "remember for" ends)? -> the address at once, nothing is sent.
//   2. Otherwise it asks its DNS server (a QUERY to UDP port 53) and waits for the answer (on UDP port 49152) - at
//      most LookupTimeout; the answer is remembered in the cache ("does not exist" is not remembered).
// WHICH DNS SERVER: the one of the port - typed by hand for a Static port, or given by DHCP with the address (step 23)
// for a DHCP port. The query is an ordinary letter to one device, so the server may be in another network.
// THREADS: used only on the thread that owns the network (the UI thread).
// ": IUdpService" = it is a program that listens on a UDP port. "sealed" = no other class can be built on this one
public sealed class DnsResolver : IUdpService
{
    // How long a question waits for its answer (simulation time), and the most lines the cache holds
    public static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(10);
    public const int CacheCapacity = 64;

    private readonly IpHandler _ip;                                                   // the device's IP code
    private readonly DhcpClients _dhcp;                                               // the device's DHCP clients
    private readonly Dictionary<NetworkInterface, IPv4Address> _typedServers = [];    // DNS server typed per port
    private readonly Dictionary<string, DnsCacheEntry> _cache = new(StringComparer.Ordinal);   // name -> remembered answer
    private readonly Dictionary<ushort, DnsLookup> _waiting = [];                     // questions on their way, by number
    private ushort _nextTransactionId = (ushort)Random.Shared.Next(1, ushort.MaxValue);   // the next question's number

    // Purpose:       Builds the DNS client of one device.
    // Precondition:  receives ip - the device's IP code; dhcp - its DHCP clients (they know the DNS server DHCP gave).
    // Postcondition: returns nothing (a constructor).
    public DnsResolver(IpHandler ip, DhcpClients dhcp)
    {
        ArgumentNullException.ThrowIfNull(ip);   // null is not allowed
        ArgumentNullException.ThrowIfNull(dhcp);
        _ip = ip;
        _dhcp = dhcp;
    }

    // Purpose:       Gives a port's DNS server: the one DHCP gave for a DHCP port, the typed one for a Static port.
    // Precondition:  receives port.
    // Postcondition: returns the address, or null when the port has none.
    public IPv4Address? ServerOf(NetworkInterface port) =>
        _dhcp.For(port) is { } client ? client.DnsServer : TypedServerOf(port);

    // Purpose:       The DNS server typed by hand for a port (only these are saved - a DHCP one comes again).
    // Precondition:  receives port.
    // Postcondition: returns it, or null.
    // ("TryGetValue ... ? server : null" - NOT GetValueOrDefault: for a missing port that would give 0.0.0.0, the default
    // value of an address, instead of "none")
    public IPv4Address? TypedServerOf(NetworkInterface port) => _typedServers.TryGetValue(port, out var server) ? server : null;

    // Purpose:       Sets (or removes) the DNS server typed by hand for a port.
    // Precondition:  receives port; server - the address, or null for none.
    // Postcondition: returns nothing. Throws DomainException when the address is not one device's address.
    public void SetTypedServer(NetworkInterface port, IPv4Address? server)
    {
        ArgumentNullException.ThrowIfNull(port);

        if (server is not { } address)
        {
            _typedServers.Remove(port);
            return;
        }

        if (address.IsUnspecified || address.IsLimitedBroadcast || address.IsMulticast || address.IsLoopback)
            throw new DomainException($"{address} can't be a DNS server - type the address of one device.");

        _typedServers[port] = address;
    }

    // Purpose:       Starts turning a name into an address.
    // Precondition:  receives name - already checked (DnsName); ports - the device's ports; now; sender.
    // Postcondition: returns the lookup: already Found (from the cache - nothing sent) or Failed (no port with an
    //                address and a DNS server, or no way to the server); otherwise Waiting - the query is on its way.
    public DnsLookup BeginLookup(string name, IEnumerable<NetworkInterface> ports, TimeSpan now, IFrameSender sender)
    {
        ArgumentNullException.ThrowIfNull(ports);
        ArgumentNullException.ThrowIfNull(sender);

        // 1. Remembered?
        if (Lookup(name, now) is { } remembered)
        {
            var cached = new DnsLookup(name, now, null);
            cached.SetFound(remembered, fromCache: true);
            return cached;
        }

        // 2. Which DNS server: the first port that has an address and a DNS server
        var port = ports.FirstOrDefault(p => p.IPv4Configuration is not null && ServerOf(p) is not null);
        if (port is null || ServerOf(port) is not { } server)
        {
            var failed = new DnsLookup(name, now, null);
            failed.SetFailed("No DNS server is set - type one in IP SETTINGS, or get one from DHCP.");
            return failed;
        }

        // 3. Ask it - an ordinary letter (routing table, ARP), from our port 49152 to its port 53
        var lookup = new DnsLookup(name, now, server);
        var id = _nextTransactionId++;
        if (_nextTransactionId == 0)
            _nextTransactionId = 1;   // after 65,535 it starts again from 1

        try
        {
            _ip.Send(ports, server, new UdpDatagram(UdpPorts.DnsClient, UdpPorts.Dns, DnsMessage.Query(id, name)), now, sender);
            _waiting[id] = lookup;
        }
        catch (DomainException ex)
        {
            lookup.SetFailed($"The DNS server {server} can't be reached: {ex.Message}");
        }

        return lookup;
    }

    // Purpose:       One tick of the clock: a question that waited longer than LookupTimeout fails.
    // Precondition:  receives now.
    // Postcondition: returns nothing.
    public void OnTick(TimeSpan now)
    {
        foreach (var (id, lookup) in _waiting.Where(w => now - w.Value.StartedAt >= LookupTimeout).ToList())
        {
            lookup.SetFailed($"The DNS server {lookup.Server} did not answer.");
            _waiting.Remove(id);
        }
    }

    // Purpose:       A DNS answer arrived (see IUdpService) - it finishes the question with the same number.
    // Precondition:  receives inPort; packet; datagram; context.
    // Postcondition: returns nothing. Found -> remembered in the cache; the lookup is Found / NotFound. An answer to no
    //                question of ours (or a late one) is ignored.
    public void Receive(NetworkInterface inPort, Ipv4Packet packet, UdpDatagram datagram, IFrameContext context)
    {
        ArgumentNullException.ThrowIfNull(datagram);
        ArgumentNullException.ThrowIfNull(context);

        if (datagram.Payload is not DnsMessage { IsAnswer: true } answer || !_waiting.Remove(answer.TransactionId, out var lookup))
            return;

        if (answer.Address is { } address)
        {
            Remember(answer.Name, address, context.Now + (answer.RememberFor ?? DnsRecord.DefaultRememberFor));
            lookup.SetFound(address, fromCache: false);
        }
        else
        {
            lookup.SetNotFound();   // "does not exist" is not remembered - a record added later is found at once
        }
    }

    // Purpose:       Gives the remembered answers that are still valid - for the screen.
    // Precondition:  receives now.
    // Postcondition: returns them sorted by name (ended ones were removed first).
    public IReadOnlyList<DnsCacheEntry> GetCache(TimeSpan now)
    {
        foreach (var name in _cache.Values.Where(e => now >= e.ExpiresAt).Select(e => e.Name).ToList())
            _cache.Remove(name);

        return _cache.Values.OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
    }

    // Purpose:       Forgets every remembered answer (the "Clear" button - like "ipconfig /flushdns").
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the next lookup asks the server.
    public void ClearCache() => _cache.Clear();

    // Purpose:       Finds a remembered answer.
    // Precondition:  receives name; now.
    // Postcondition: returns the address, or null (unknown, or its time is over - then it is forgotten).
    private IPv4Address? Lookup(string name, TimeSpan now)
    {
        if (!_cache.TryGetValue(name, out var entry))
            return null;

        if (now >= entry.ExpiresAt)
        {
            _cache.Remove(name);
            return null;
        }

        return entry.Address;
    }

    // Purpose:       Remembers an answer. A full cache forgets the line that ends soonest first.
    // Precondition:  receives name; address; expiresAt.
    // Postcondition: returns nothing.
    private void Remember(string name, IPv4Address address, TimeSpan expiresAt)
    {
        if (!_cache.ContainsKey(name) && _cache.Count >= CacheCapacity)
            _cache.Remove(_cache.Values.MinBy(e => e.ExpiresAt)!.Name);

        _cache[name] = new DnsCacheEntry(name, address, expiresAt);
    }
}
