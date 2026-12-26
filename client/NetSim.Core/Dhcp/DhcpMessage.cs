using NetSim.Core.Networking;   // MacAddress, IPv4Address, SubnetMask
using NetSim.Core.Simulation;   // UdpPayload

namespace NetSim.Core.Dhcp;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 23: one DHCP message - what a DHCP client and a DHCP server say to each other, inside a UDP datagram (client port
// 68, server port 67). Like a real one it carries:
//   - TransactionId: a random number the client picks for one conversation - the server's answers carry it back, so
//     the client knows they belong to ITS question;
//   - ClientMac: who the client is (it has no IP address yet - its MAC address is its "ID card");
//   - YourAddress / SubnetMask / Gateway / Dns / LeaseTime: the settings a server offers and confirms;
//   - RequestedAddress / ServerAddress: in a Request - which address, from which server.
// ": UdpPayload" = it IS content of a UDP datagram. "sealed" = no other class can be built on this one.
// Private constructor - use the factory methods, which fill it the right way. It can't change after it is made
public sealed class DhcpMessage : UdpPayload
{
    // Purpose:       Builds a message from all its values. Private - use Discover / Offer / Request / Ack / Nak.
    // Precondition:  receives the values (null for those this kind does not use).
    // Postcondition: returns nothing (a constructor).
    private DhcpMessage(DhcpMessageType type, uint transactionId, MacAddress clientMac, IPv4Address? yourAddress,
        IPv4Address? serverAddress, IPv4Address? requestedAddress, SubnetMask? subnetMask, IPv4Address? gateway,
        IPv4Address? dns, TimeSpan? leaseTime)
    {
        Type = type;
        TransactionId = transactionId;
        ClientMac = clientMac;
        YourAddress = yourAddress;
        ServerAddress = serverAddress;
        RequestedAddress = requestedAddress;
        SubnetMask = subnetMask;
        Gateway = gateway;
        Dns = dns;
        LeaseTime = leaseTime;
    }

    public DhcpMessageType Type { get; }            // Discover / Offer / Request / Ack / Nak
    public uint TransactionId { get; }              // the conversation's number - answers carry the question's one
    public MacAddress ClientMac { get; }            // the client - its "ID card" before it has an address
    public IPv4Address? YourAddress { get; }        // Offer / Ack: the address for the client
    public IPv4Address? ServerAddress { get; }      // the server's address (who offers / confirms / is asked)
    public IPv4Address? RequestedAddress { get; }   // Request: the address the client asks for
    public SubnetMask? SubnetMask { get; }          // Offer / Ack: the mask
    public IPv4Address? Gateway { get; }            // Offer / Ack: the default gateway (null = none in the pool)
    public IPv4Address? Dns { get; }                // Offer / Ack: the DNS server (null = none) - used from step 24
    public TimeSpan? LeaseTime { get; }             // Offer / Ack: how long the address is the client's

    // Purpose:       Builds a DISCOVER: "is there a DHCP server here? I need an address".
    // Precondition:  receives transactionId - the conversation's number; clientMac - the client's MAC address.
    // Postcondition: returns the message.
    public static DhcpMessage Discover(uint transactionId, MacAddress clientMac) =>
        new(DhcpMessageType.Discover, transactionId, clientMac, null, null, null, null, null, null, null);

    // Purpose:       Builds an OFFER: "I offer you this address, with these settings".
    // Precondition:  receives discover - the question being answered; yourAddress; serverAddress; the settings.
    // Postcondition: returns the message (with the question's transaction number and MAC address).
    public static DhcpMessage Offer(DhcpMessage discover, IPv4Address yourAddress, IPv4Address serverAddress,
        SubnetMask subnetMask, IPv4Address? gateway, IPv4Address? dns, TimeSpan leaseTime)
    {
        ArgumentNullException.ThrowIfNull(discover);   // null is not allowed
        return new(DhcpMessageType.Offer, discover.TransactionId, discover.ClientMac, yourAddress, serverAddress, null,
            subnetMask, gateway, dns, leaseTime);
    }

    // Purpose:       Builds a REQUEST: "I take this address from that server" (also used to extend a lease).
    // Precondition:  receives transactionId; clientMac; requestedAddress; serverAddress - the server asked.
    // Postcondition: returns the message.
    public static DhcpMessage Request(uint transactionId, MacAddress clientMac, IPv4Address requestedAddress, IPv4Address serverAddress) =>
        new(DhcpMessageType.Request, transactionId, clientMac, null, serverAddress, requestedAddress, null, null, null, null);

    // Purpose:       Builds an ACK: "confirmed - the address is yours for this long".
    // Precondition:  receives request - the request being confirmed; the address, the server and the settings.
    // Postcondition: returns the message (with the request's transaction number and MAC address).
    public static DhcpMessage Ack(DhcpMessage request, IPv4Address yourAddress, IPv4Address serverAddress,
        SubnetMask subnetMask, IPv4Address? gateway, IPv4Address? dns, TimeSpan leaseTime)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(DhcpMessageType.Ack, request.TransactionId, request.ClientMac, yourAddress, serverAddress, null,
            subnetMask, gateway, dns, leaseTime);
    }

    // Purpose:       Builds a NAK: "no - that address is not yours; start again".
    // Precondition:  receives request - the request being refused; serverAddress.
    // Postcondition: returns the message.
    public static DhcpMessage Nak(DhcpMessage request, IPv4Address serverAddress)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(DhcpMessageType.Nak, request.TransactionId, request.ClientMac, null, serverAddress, null, null, null, null, null);
    }

    // The protocol's name
    public override string ProtocolName => "DHCP";

    // Purpose:       Says in one line what this message is (for the status line).
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "DHCP Discover from 00:AA:...", "DHCP Offer 192.168.10.10", "DHCP Ack 192.168.10.10".
    public override string Describe() => Type switch
    {
        DhcpMessageType.Discover => $"DHCP Discover from {ClientMac}",
        DhcpMessageType.Offer => $"DHCP Offer {YourAddress} to {ClientMac}",
        DhcpMessageType.Request => $"DHCP Request {RequestedAddress} from {ClientMac}",
        DhcpMessageType.Ack => $"DHCP Ack {YourAddress} to {ClientMac}",
        _ => $"DHCP Nak to {ClientMac}",
    };

    // Purpose:       Step 27 - the DHCP layer for the packet inspector.
    // Precondition:  receives nothing.
    // Postcondition: returns one layer: the type, the conversation number, the client, and only the addresses this
    //                message carries (a Discover carries none; an Offer / Ack carries the address, mask, gateway...).
    public override PacketLayer InspectLayer()
    {
        var fields = new List<PacketField>
        {
            new("Message type", Type.ToString()),
            new("Transaction ID", $"{PacketInspector.Number(TransactionId)} (the answer carries the same number)"),
            new("Client MAC", ClientMac.ToString()),
        };

        // "is { } x" = only when the message carries it - keep it in x
        if (YourAddress is { } yourAddress)
            fields.Add(new("Your address", yourAddress.ToString()));
        if (RequestedAddress is { } requested)
            fields.Add(new("Requested address", requested.ToString()));
        if (ServerAddress is { } server)
            fields.Add(new("Server address", server.ToString()));
        if (SubnetMask is { } mask)
            fields.Add(new("Subnet mask", mask.ToString()));
        if (Gateway is { } gateway)
            fields.Add(new("Default gateway", gateway.ToString()));
        if (Dns is { } dns)
            fields.Add(new("DNS server", dns.ToString()));
        if (LeaseTime is { } lease)
            fields.Add(new("Lease time", PacketInspector.Duration(lease)));

        return new PacketLayer(7, "DHCP", fields);
    }
}
