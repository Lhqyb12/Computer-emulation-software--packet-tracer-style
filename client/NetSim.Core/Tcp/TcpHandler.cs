using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address
using NetSim.Core.Simulation;          // IpHandler, Ipv4Packet, IFrameContext, IFrameSender

namespace NetSim.Core.Tcp;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25: the TCP code of ONE device - every device that speaks IP has one (inside its IpHandler).
//   - LISTEN: a program (the web server) waits for calls on a port (80).
//   - CONNECT: a program (the browser) calls another device's port - a new connection from a temporary port (50000+).
//   - RECEIVE: a segment arrived -> to its connection; a SYN for a listening port -> a new connection; anything else
//     (nobody listens there) -> RST "nobody here" (decision 5).
//   - TICK: every connection sends again what was not acknowledged, and finished ones are forgotten.
// 🧩 COMPOSITION: the IpHandler HAS a TcpHandler, which HAS the connections.
// THREADS: used only on the thread that owns the network (the UI thread).
// "sealed" = no other class can be built on this one
public sealed class TcpHandler
{
    // The most connections one device keeps at the same time - a call beyond it is refused
    public const int MaxConnections = 64;

    private readonly IpHandler _ip;                                    // the device's IP code - sends the segments
    private readonly Dictionary<ushort, ITcpApplication> _listeners = [];   // port -> the program that waits there
    private readonly List<TcpConnection> _connections = [];           // the connections that did not end yet
    private ushort _nextTemporaryPort = TcpPorts.FirstTemporary;      // the port the next call goes out from

    // Purpose:       Builds the TCP code of one device. "internal" = only IpHandler makes it.
    // Precondition:  receives ip - the device's IP code.
    // Postcondition: returns nothing (a constructor) - nobody listens yet.
    internal TcpHandler(IpHandler ip) => _ip = ip;

    // The connections right now (a copy - like "netstat"), in the order they were made
    public IReadOnlyList<TcpConnection> Connections => _connections.ToList();

    // Purpose:       Lets a program wait for calls on a port.
    // Precondition:  receives port; application (not null).
    // Postcondition: returns nothing - a SYN for that port opens a connection for the program. Throws
    //                InvalidOperationException when another program already listens there.
    public void Listen(ushort port, ITcpApplication application)
    {
        ArgumentNullException.ThrowIfNull(application);   // null is not allowed

        if (!_listeners.TryAdd(port, application))
            throw new InvalidOperationException($"Something already listens on TCP port {port}.");
    }

    // Purpose:       Does a program wait for calls on this port?
    // Precondition:  receives port.
    // Postcondition: returns true when one does.
    public bool IsListening(ushort port) => _listeners.ContainsKey(port);

    // Purpose:       Calls another device: opens a connection to its address and port (the SYN goes out).
    // Precondition:  receives ports - this device's ports; remoteAddress; remotePort; application - the program that
    //                will use the connection; now; sender.
    // Postcondition: returns the connection (SynSent - the handshake goes on as the answers arrive). Throws
    //                DomainException, with the reason, when there is no way to the address, it is the device's own
    //                address, or the device already has MaxConnections.
    public TcpConnection Connect(IEnumerable<NetworkInterface> ports, IPv4Address remoteAddress, ushort remotePort,
        ITcpApplication application, TimeSpan now, IFrameSender sender)
    {
        ArgumentNullException.ThrowIfNull(ports);   // null is not allowed
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(sender);

        var portList = ports.ToList();

        if (IpHandler.IsOwnAddress(portList, remoteAddress))
            throw new DomainException($"{remoteAddress} is this device's own address - open the page from another device.");

        if (_connections.Count >= MaxConnections)
            throw new DomainException($"This device already has {MaxConnections} open connections.");

        // Which port it leaves from decides our address (throws with the reason when there is no way)
        var hop = _ip.Arp.ResolveNextHop(portList, remoteAddress);
        var localAddress = hop.Port.IPv4Configuration!.Address;

        var connection = new TcpConnection(this, portList, localAddress, NextTemporaryPort(), remoteAddress, remotePort,
            RandomInitialSequence(), application, TcpState.SynSent);
        _connections.Add(connection);
        connection.Open(now, sender);
        return connection;
    }

    // Purpose:       A TCP segment for this device arrived (its IpHandler calls it). "internal" = only IpHandler.
    // Precondition:  receives inPort; packet - the IP packet (addresses); segment - inside it; context.
    // Postcondition: returns nothing - passed to its connection, or a new connection was opened, or RST went back.
    internal void Receive(NetworkInterface inPort, Ipv4Packet packet, TcpSegment segment, IFrameContext context)
    {
        // 1. A connection of ours? (the four numbers: our address and port, its address and port)
        var connection = _connections.FirstOrDefault(c =>
            c.LocalPort == segment.DestinationPort && c.RemotePort == segment.SourcePort &&
            c.RemoteAddress == packet.Source && c.LocalAddress == packet.Destination);

        if (connection is not null)
        {
            connection.Receive(segment, context.Now, context);
            RemoveFinished();
            return;
        }

        // 2. A call (SYN without ACK) for a port where a program waits -> a new connection (unless there are too many)
        if (segment.IsSyn && !segment.IsAck && _listeners.TryGetValue(segment.DestinationPort, out var application) &&
            _connections.Count < MaxConnections)
        {
            var accepted = new TcpConnection(this, inPort.Device.Interfaces, packet.Destination, segment.DestinationPort,
                packet.Source, segment.SourcePort, RandomInitialSequence(), application, TcpState.SynReceived);
            _connections.Add(accepted);
            accepted.Accept(segment, context.Now, context);
            return;
        }

        // 3. Nobody here -> RST (never an RST about an RST - two devices could answer each other forever)
        if (!segment.IsRst)
            SendReset(inPort, packet, segment, context);
    }

    // Purpose:       One tick of the clock for every connection (sending again, TimeWait), then forgets finished ones.
    // Precondition:  receives now; sender.
    // Postcondition: returns nothing.
    public void OnTick(TimeSpan now, IFrameSender sender)
    {
        ArgumentNullException.ThrowIfNull(sender);

        foreach (var connection in _connections.ToList())   // a copy - the list may change inside
            connection.OnTick(now, sender);

        RemoveFinished();
    }

    // Purpose:       Puts a segment of a connection into an IP letter and sends it. "internal" = connections call it.
    // Precondition:  receives connection; ports; segment; now; sender.
    // Postcondition: returns null when it went out (or waits for ARP), otherwise why it could not leave the device.
    internal string? Transmit(TcpConnection connection, IEnumerable<NetworkInterface> ports, TcpSegment segment,
        TimeSpan now, IFrameSender sender)
    {
        try
        {
            _ip.Send(ports, connection.RemoteAddress, segment, now, sender, source: connection.LocalAddress);
            return null;
        }
        catch (DomainException ex)
        {
            return ex.Message;   // e.g. no default gateway - the connection tries again, then fails with this reason
        }
    }

    // Purpose:       Answers "nobody here" (RST) to a segment that belongs to no connection and no listening program.
    // Precondition:  receives inPort; packet; segment; context.
    // Postcondition: returns nothing - the RST went back to the sender (or there was no way back - then nothing).
    private void SendReset(NetworkInterface inPort, Ipv4Packet packet, TcpSegment segment, IFrameContext context)
    {
        // Like real TCP: the numbers tell the sender which of its segments this answers
        var reset = segment.IsAck
            ? new TcpSegment(segment.DestinationPort, segment.SourcePort, segment.AcknowledgmentNumber, 0, TcpFlags.Rst)
            : new TcpSegment(segment.DestinationPort, segment.SourcePort, 0, segment.SequenceNumber + segment.Length,
                TcpFlags.Rst | TcpFlags.Ack);

        try
        {
            _ip.Send(inPort.Device.Interfaces, packet.Source, reset, context.Now, context, source: packet.Destination);
        }
        catch (DomainException)
        {
            // No way back - the caller will see "did not answer"
        }
    }

    // Purpose:       Forgets the connections that are Closed or Failed (TimeWait ones stay until their time ends).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing.
    private void RemoveFinished() => _connections.RemoveAll(c => c.State is TcpState.Closed or TcpState.Failed);

    // Purpose:       Picks the temporary port of a new call: the next one that no connection uses.
    // Precondition:  receives nothing. Fewer than MaxConnections connections exist.
    // Postcondition: returns the port (50000, 50001, ... and back to 50000 after 65535).
    private ushort NextTemporaryPort()
    {
        while (true)
        {
            var port = _nextTemporaryPort;
            _nextTemporaryPort = port == TcpPorts.LastTemporary ? TcpPorts.FirstTemporary : (ushort)(port + 1);

            if (!_listeners.ContainsKey(port) && _connections.All(c => c.LocalPort != port))
                return port;
        }
    }

    // Purpose:       The random number a connection starts counting from (like real TCP - kept small to be readable).
    // Precondition:  receives nothing.
    // Postcondition: returns a number from 1,000 to 99,999.
    private static uint RandomInitialSequence() => (uint)Random.Shared.Next(1_000, 100_000);
}
