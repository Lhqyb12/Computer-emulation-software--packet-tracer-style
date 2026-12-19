using System.Globalization;     // CultureInfo
using NetSim.Core.Networking;   // NetworkInterface, IPv4Address, MacAddress, Ipv4InterfaceConfiguration
using NetSim.Core.Simulation;   // IpHandler, IFrameSender, UdpDatagram, UdpPorts

namespace NetSim.Core.Dhcp;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 23: the DHCP CLIENT of ONE port of a PC, laptop or server - it gets the port's address, mask and gateway from a
// DHCP server instead of the user typing them ("obtain an IP address automatically" on Windows).
// THE CONVERSATION ("DORA"): Discover (to everyone) -> Offer -> Request (to everyone) -> Ack: the address is set on the
// port. At HALF the lease it asks to extend it (Request); if the lease ends with no answer, the address is taken off
// the port and it starts again. No answer at all -> it asks again every RetryInterval (no 169.254 address, unlike
// Windows - the port simply has none, and the status says why).
// The clock drives it (OnTick, every tick - simulation time); the device's IP code hands it the server's answers.
// THREADS: used only on the thread that owns the network (the UI thread).
// "sealed" = no other class can be built on this one
public sealed class DhcpClient
{
    // How long it waits for an answer before asking again
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(10);

    // 0.0.0.0 ("I have no address yet") and 255.255.255.255 ("everyone in this network")
    private static readonly IPv4Address NoAddress = new(0);
    private static readonly IPv4Address Everyone = new(uint.MaxValue);

    private readonly IpHandler _ip;   // the device's IP code - sends the messages

    private uint _transactionId;            // the number of the current conversation - the answers carry it
    private TimeSpan _retryAt;              // when to ask again if no answer came
    private IPv4Address? _offeredAddress;   // what the server offered (Requesting)
    private TimeSpan _leaseStart;           // when the current lease began (Bound / Renewing)
    private TimeSpan _leaseTime;            // how long it is

    // Purpose:       Builds the DHCP client of one port (it does nothing until Start).
    // Precondition:  receives port - the port (it has a MAC address); ip - the device's IP code.
    // Postcondition: returns nothing (a constructor).
    public DhcpClient(NetworkInterface port, IpHandler ip)
    {
        ArgumentNullException.ThrowIfNull(port);   // null is not allowed
        ArgumentNullException.ThrowIfNull(ip);
        Port = port;
        _ip = ip;
        Status = "Not started yet.";
    }

    // The port it gets an address for
    public NetworkInterface Port { get; }

    // Where it is in the conversation
    public DhcpClientState State { get; private set; } = DhcpClientState.Selecting;

    // The server that gave the current address (or offered one), or null
    public IPv4Address? ServerAddress { get; private set; }

    // Step 24: the DNS server the DHCP server gave with the address (the pool's DNS), or null
    public IPv4Address? DnsServer { get; private set; }

    // The last thing that happened, in a few words - for the screen
    public string Status { get; private set; }

    // When the current lease ends, or null when the port has no DHCP address
    public TimeSpan? LeaseEndsAt => State is DhcpClientState.Bound or DhcpClientState.Renewing ? _leaseStart + _leaseTime : null;

    // Purpose:       Starts (or restarts) getting an address: takes any address off the port and sends a Discover.
    // Precondition:  receives now - the simulation time; sender - what puts frames on the cables.
    // Postcondition: returns nothing - the port has no address; a Discover went out (State = Selecting).
    public void Start(TimeSpan now, IFrameSender sender)
    {
        ArgumentNullException.ThrowIfNull(sender);   // null is not allowed

        Port.ClearIPv4Configuration();   // the old address (and gateway) is not the port's any more
        DnsServer = null;                // nor the DNS server that came with it (step 24)
        ServerAddress = null;
        _offeredAddress = null;
        SendDiscover(now, sender, "Looking for a DHCP server (Discover sent)...");
    }

    // Purpose:       Stops using DHCP on the port (the user chose Static): the DHCP address is taken off.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the port has no address (the user types one).
    public void Stop()
    {
        Port.ClearIPv4Configuration();
        ServerAddress = null;
        _offeredAddress = null;
        State = DhcpClientState.Selecting;
        DnsServer = null;   // step 24
        Status = "DHCP is off - the address is typed by hand.";
    }

    // Purpose:       One tick of the clock: asks again when no answer came, extends the lease at half its time, and
    //                takes the address off when the lease ended.
    // Precondition:  receives now - the simulation time of the tick; sender - what puts frames on the cables.
    // Postcondition: returns nothing.
    public void OnTick(TimeSpan now, IFrameSender sender)
    {
        ArgumentNullException.ThrowIfNull(sender);

        switch (State)
        {
            // No address yet, and the answer is late - ask from the start again
            case DhcpClientState.Selecting or DhcpClientState.Requesting when now >= _retryAt:
                SendDiscover(now, sender, $"No DHCP server answered yet - asking again every {(int)RetryInterval.TotalSeconds} seconds.");
                break;

            // Half the lease is over - ask the same server to extend it
            case DhcpClientState.Bound when now >= _leaseStart + _leaseTime / 2:
                State = DhcpClientState.Renewing;
                SendRequest(Port.IPv4Configuration!.Address, now, sender);
                Status = $"Asking {ServerAddress} to extend the lease...";
                break;

            // The lease ended with no extension - the address is not ours any more
            case DhcpClientState.Renewing when now >= _leaseStart + _leaseTime:
                Start(now, sender);
                Status = "The lease ended and was not extended - the address was given back. Looking for a server...";
                break;

            // Still waiting to extend - ask again from time to time
            case DhcpClientState.Renewing when now >= _retryAt:
                SendRequest(Port.IPv4Configuration!.Address, now, sender);
                break;
        }
    }

    // Purpose:       Handles a DHCP message from a server (the device's DhcpClients hands it the ones for this port).
    // Precondition:  receives message; now - the simulation time; sender - what puts frames on the cables.
    // Postcondition: returns nothing. An Offer while Selecting -> a Request went out. An Ack while Requesting / Renewing
    //                -> the address, mask and gateway are on the port (Bound). A Nak -> it starts again. Anything else
    //                (another client's, another conversation's, a late one) is ignored.
    public void Receive(DhcpMessage message, TimeSpan now, IFrameSender sender)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(sender);

        // Ours? This port's MAC address and the current conversation's number
        if (message.ClientMac != Port.MacAddress || message.TransactionId != _transactionId)
            return;

        switch (message.Type)
        {
            // The FIRST offer wins (any later one is ignored) - take it: "Request" to everyone, naming that server
            case DhcpMessageType.Offer when State == DhcpClientState.Selecting && message.YourAddress is { } offered && message.ServerAddress is { } server:
                _offeredAddress = offered;
                ServerAddress = server;
                State = DhcpClientState.Requesting;
                SendRequest(offered, now, sender);
                Status = $"{server} offered {offered} - requesting it...";
                break;

            // Confirmed - the settings go onto the port
            case DhcpMessageType.Ack when State is DhcpClientState.Requesting or DhcpClientState.Renewing && message.YourAddress is { } address && message.SubnetMask is { } mask:
                Port.SetIPv4Configuration(Ipv4InterfaceConfiguration.Create(address, mask));
                Port.SetIPv4DefaultGateway(message.Gateway);   // after the address - the gateway is checked against it
                DnsServer = message.Dns;                       // step 24: the DNS server comes with them
                ServerAddress = message.ServerAddress;
                _leaseStart = now;
                _leaseTime = message.LeaseTime ?? TimeSpan.FromDays(1);
                State = DhcpClientState.Bound;
                Status = $"Got {address} from DHCP server {ServerAddress}.";
                break;

            // Refused - the address is not ours: start from the beginning
            case DhcpMessageType.Nak:
                Start(now, sender);
                Status = $"{message.ServerAddress} refused (Nak) - looking for a server again...";
                break;
        }
    }

    // Purpose:       Says where the client is, for the screen - with the time the lease has left.
    // Precondition:  receives now - the simulation time.
    // Postcondition: returns e.g. "Got 192.168.10.10 from DHCP server 192.168.10.1. Lease ends in 86370 s."
    public string Describe(TimeSpan now) => LeaseEndsAt is { } end
        ? $"{Status} Lease ends in {Math.Max(0, (long)(end - now).TotalSeconds).ToString(CultureInfo.InvariantCulture)} s."
        : Status;

    // Purpose:       Sends a Discover to everyone, with a new conversation number.
    // Precondition:  receives now; sender; status - what to show meanwhile.
    // Postcondition: returns nothing - State = Selecting; it asks again after RetryInterval if no Offer came.
    private void SendDiscover(TimeSpan now, IFrameSender sender, string status)
    {
        _transactionId = (uint)Random.Shared.Next();   // a new random number for this conversation
        State = DhcpClientState.Selecting;
        _retryAt = now + RetryInterval;
        Status = status;

        _ip.SendDirect(Port, MacAddress.Broadcast, NoAddress, Everyone,
            new UdpDatagram(UdpPorts.DhcpClient, UdpPorts.DhcpServer, DhcpMessage.Discover(_transactionId, Port.MacAddress!.Value)), sender);
    }

    // Purpose:       Sends a Request to everyone: "I take / keep this address from ServerAddress".
    // Precondition:  receives address - the address asked for; now; sender. ServerAddress is known.
    // Postcondition: returns nothing - it asks again after RetryInterval if no Ack came.
    private void SendRequest(IPv4Address address, TimeSpan now, IFrameSender sender)
    {
        _retryAt = now + RetryInterval;

        // From the address it already has when extending, from 0.0.0.0 before it has one
        var source = State == DhcpClientState.Renewing ? address : NoAddress;
        _ip.SendDirect(Port, MacAddress.Broadcast, source, Everyone,
            new UdpDatagram(UdpPorts.DhcpClient, UdpPorts.DhcpServer,
                DhcpMessage.Request(_transactionId, Port.MacAddress!.Value, address, ServerAddress!.Value)), sender);
    }
}
