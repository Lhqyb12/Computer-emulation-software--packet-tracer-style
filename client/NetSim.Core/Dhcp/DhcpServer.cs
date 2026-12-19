using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address, MacAddress
using NetSim.Core.Simulation;          // IUdpService, IpHandler, Ipv4Packet, UdpDatagram, UdpPorts, IFrameContext

namespace NetSim.Core.Dhcp;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 23: a router's DHCP SERVER - it hands out addresses from its pools, and remembers who got what (the leases).
// It listens on UDP port 67 (the router's IP code hands it every DHCP message that reaches the router).
// WHICH POOL: the one whose network holds the address of the port the question came in on - so with VLANs and
// subinterfaces (step 22.2), every room automatically gets addresses from its own pool.
// THE CONVERSATION ("DORA"):
//   - Discover -> it picks an address (the client's lease if it has one, otherwise the first free one) and OFFERS it.
//     The address is held for that client for a short while, so another client is not offered it at the same time.
//   - Request for one of ITS offers / leases -> it writes the lease down and CONFIRMS it (Ack); an address that is not
//     the client's -> Nak; a Request that names ANOTHER server -> the client chose someone else: the offer is freed.
// It answers to the client's MAC address (the client has no address to answer to yet), from the port's address.
// THREADS: used only on the thread that owns the network (the UI thread).
// ": IUdpService" = it is a program that listens on a UDP port. "sealed" = no other class can be built on this one
public sealed class DhcpServer : IUdpService
{
    // The most pools one router may have
    public const int MaxPools = 16;

    // How long an offered address is held for the client before it may be offered to someone else
    public static readonly TimeSpan OfferHoldTime = TimeSpan.FromSeconds(30);

    // 255.255.255.255 - the server answers "to everyone" at the IP level (the client has no address yet), but in a frame
    // addressed to the client's MAC address only
    private static readonly IPv4Address Everyone = new(uint.MaxValue);

    private readonly IpHandler _ip;                                     // the router's IP code - sends the answers
    private readonly List<DhcpPool> _pools = [];                        // the pools, in the order they were added
    private readonly Dictionary<IPv4Address, DhcpBinding> _bindings = [];   // the leases, found by address
    private readonly Dictionary<MacAddress, (IPv4Address Address, TimeSpan Until)> _offers = [];   // offers waiting for a Request

    // Purpose:       Builds the DHCP server of one router (no pools yet).
    // Precondition:  receives ip - the router's IP code (not null).
    // Postcondition: returns nothing (a constructor).
    public DhcpServer(IpHandler ip)
    {
        ArgumentNullException.ThrowIfNull(ip);   // null is not allowed
        _ip = ip;
    }

    // The pools (read only - change them with AddPool / RemovePool)
    public IReadOnlyList<DhcpPool> Pools => _pools;

    // Purpose:       Adds a pool.
    // Precondition:  receives pool - a checked pool (DhcpPool.Create).
    // Postcondition: returns nothing - the pool is used from now on. Throws DomainException when a pool with that name,
    //                or for the same network, is already there, or the router already has MaxPools.
    public void AddPool(DhcpPool pool)
    {
        ArgumentNullException.ThrowIfNull(pool);   // null is not allowed

        if (_pools.Any(p => string.Equals(p.Name, pool.Name, StringComparison.OrdinalIgnoreCase)))
            throw new DomainException($"A pool named {pool.Name} already exists.");

        // Two pools for one network would hand out the same addresses twice
        if (_pools.Any(p => p.Network == pool.Network && p.Mask == pool.Mask))
            throw new DomainException($"There is already a pool for {pool.Network}/{pool.Mask.PrefixLength}.");

        if (_pools.Count >= MaxPools)
            throw new DomainException($"A router holds at most {MaxPools} DHCP pools.");

        _pools.Add(pool);
    }

    // Purpose:       Removes a pool, and forgets its leases and offers.
    // Precondition:  receives name - the pool's name.
    // Postcondition: returns true when it was there (and is gone now).
    public bool RemovePool(string name)
    {
        var pool = _pools.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (pool is null)
            return false;

        _pools.Remove(pool);

        // Its leases and offers mean nothing now. ToList = a copy - the dictionary changes inside the loop
        foreach (var binding in _bindings.Values.Where(b => b.PoolName == pool.Name).ToList())
            _bindings.Remove(binding.Address);
        foreach (var offer in _offers.Where(o => pool.Contains(o.Value.Address)).ToList())
            _offers.Remove(offer.Key);

        return true;
    }

    // Purpose:       Replaces all the pools (loading a saved project). The leases start empty.
    // Precondition:  receives pools - the saved pools.
    // Postcondition: returns nothing - a second pool with the same name / network, or one beyond MaxPools, is skipped.
    public void ReplacePools(IEnumerable<DhcpPool> pools)
    {
        ArgumentNullException.ThrowIfNull(pools);

        _pools.Clear();
        _bindings.Clear();
        _offers.Clear();
        foreach (var pool in pools)
        {
            try
            {
                AddPool(pool);
            }
            catch (DomainException)
            {
                // a damaged save - skip this pool
            }
        }
    }

    // Purpose:       Gives the leases that are still running - for the screen.
    // Precondition:  receives now - the simulation time.
    // Postcondition: returns them sorted by address (ended leases were removed first).
    public IReadOnlyList<DhcpBinding> GetBindings(TimeSpan now)
    {
        RemoveExpired(now);
        return _bindings.Values.OrderBy(b => b.Address.Value).ToList();
    }

    // Purpose:       Handles a DHCP message that reached the router (see IUdpService).
    // Precondition:  receives inPort - the port it came in on (a subinterface for a room of step 22.2); packet;
    //                datagram - its content should be a DhcpMessage; context.
    // Postcondition: returns nothing. A Discover was answered with an Offer, a Request with an Ack or a Nak - when the
    //                port has an address and a pool covers its network, and an address is free. Otherwise nothing is
    //                sent (like a real server; the client asks again).
    public void Receive(NetworkInterface inPort, Ipv4Packet packet, UdpDatagram datagram, IFrameContext context)
    {
        ArgumentNullException.ThrowIfNull(inPort);   // null is not allowed
        ArgumentNullException.ThrowIfNull(datagram);
        ArgumentNullException.ThrowIfNull(context);

        // Only DHCP messages from clients matter here. "is not DhcpMessage message" = it is not one - nothing to do
        if (datagram.Payload is not DhcpMessage message)
            return;

        // The server speaks FROM the address of the port the question came in on, and serves THAT port's network
        if (inPort.IPv4Configuration is not { } config)
            return;

        var serverAddress = config.Address;
        var pool = _pools.FirstOrDefault(p => p.Contains(serverAddress));
        if (pool is null)
            return;   // no pool for this network - this router does not hand out addresses here

        RemoveExpired(context.Now);

        switch (message.Type)
        {
            case DhcpMessageType.Discover:
                Offer(inPort, pool, serverAddress, message, context);
                break;

            case DhcpMessageType.Request:
                Confirm(inPort, pool, serverAddress, message, context);
                break;
        }
    }

    // Purpose:       Answers a Discover: picks an address for the client, holds it for a while, and offers it.
    // Precondition:  receives the port, the pool, the server's address, the Discover, the context.
    // Postcondition: returns nothing - an Offer went out; or nothing, when the pool has no free address.
    private void Offer(NetworkInterface inPort, DhcpPool pool, IPv4Address serverAddress, DhcpMessage discover, IFrameContext context)
    {
        var now = context.Now;

        // 1. The client's own lease, if it still has one here; 2. an address already offered to it; 3. the first free one
        var address = _bindings.Values.FirstOrDefault(b => b.ClientMac == discover.ClientMac && pool.Contains(b.Address))?.Address
            ?? (_offers.TryGetValue(discover.ClientMac, out var held) && pool.Contains(held.Address) ? held.Address : (IPv4Address?)null)
            ?? pool.Candidates().Cast<IPv4Address?>().FirstOrDefault(a => IsFree(a!.Value, discover.ClientMac, serverAddress));

        if (address is not { } offered)
            return;   // the pool is full - no answer (the client will ask again)

        _offers[discover.ClientMac] = (offered, now + OfferHoldTime);   // held for this client for a while

        var offer = DhcpMessage.Offer(discover, offered, serverAddress, pool.Mask, pool.Gateway, pool.Dns, pool.LeaseTime);
        Reply(inPort, serverAddress, discover.ClientMac, offer, context);
    }

    // Purpose:       Answers a Request: confirms the client's address (writes the lease down), or refuses it.
    // Precondition:  receives the port, the pool, the server's address, the Request, the context.
    // Postcondition: returns nothing. Another server named -> the offer is freed, nothing sent. The address may be the
    //                client's -> the lease is written (or extended) and an Ack went out. Otherwise -> a Nak went out.
    private void Confirm(NetworkInterface inPort, DhcpPool pool, IPv4Address serverAddress, DhcpMessage request, IFrameContext context)
    {
        // The client chose ANOTHER server - free what was offered to it (the other servers heard the Request too)
        if (request.ServerAddress is { } chosen && chosen != serverAddress)
        {
            _offers.Remove(request.ClientMac);
            return;
        }

        if (request.RequestedAddress is { } wanted && pool.Contains(wanted) && !pool.IsExcluded(wanted) &&
            wanted != serverAddress && IsFree(wanted, request.ClientMac, serverAddress))
        {
            // Written down: the address is the client's until now + the lease time
            _bindings[wanted] = new DhcpBinding(wanted, request.ClientMac, pool.Name, context.Now + pool.LeaseTime);
            _offers.Remove(request.ClientMac);

            var ack = DhcpMessage.Ack(request, wanted, serverAddress, pool.Mask, pool.Gateway, pool.Dns, pool.LeaseTime);
            Reply(inPort, serverAddress, request.ClientMac, ack, context);
            return;
        }

        // Not an address this client may have - "start again"
        Reply(inPort, serverAddress, request.ClientMac, DhcpMessage.Nak(request, serverAddress), context);
    }

    // Purpose:       May an address be given to a client? Not the server's own, not leased to someone else, not held
    //                in an offer for someone else.
    // Precondition:  receives address; clientMac - who asks; serverAddress.
    // Postcondition: returns true when it is free for this client.
    private bool IsFree(IPv4Address address, MacAddress clientMac, IPv4Address serverAddress) =>
        address != serverAddress &&
        (!_bindings.TryGetValue(address, out var lease) || lease.ClientMac == clientMac) &&
        !_offers.Any(o => o.Key != clientMac && o.Value.Address == address);

    // Purpose:       Sends an answer to a client: to its MAC address, from the port's address, to 255.255.255.255,
    //                server port 67 -> client port 68.
    // Precondition:  receives the port, the server's address, the client's MAC address, the message, the context.
    // Postcondition: returns nothing - the answer is on its way.
    private void Reply(NetworkInterface inPort, IPv4Address serverAddress, MacAddress clientMac, DhcpMessage message, IFrameContext context) =>
        _ip.SendDirect(inPort, clientMac, serverAddress, Everyone, new UdpDatagram(UdpPorts.DhcpServer, UdpPorts.DhcpClient, message), context);

    // Purpose:       Forgets leases and offers whose time is over (the address is free again).
    // Precondition:  receives now - the simulation time.
    // Postcondition: returns nothing.
    private void RemoveExpired(TimeSpan now)
    {
        foreach (var binding in _bindings.Values.Where(b => now >= b.ExpiresAt).ToList())
            _bindings.Remove(binding.Address);
        foreach (var offer in _offers.Where(o => now >= o.Value.Until).ToList())
            _offers.Remove(offer.Key);
    }
}
