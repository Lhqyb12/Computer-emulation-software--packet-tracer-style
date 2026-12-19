using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Networking;          // NetworkInterface
using NetSim.Core.Simulation;          // IUdpService, IpHandler, Ipv4Packet, UdpDatagram, UdpPorts, IFrameContext

namespace NetSim.Core.Dns;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 24: the DNS SERVER of a Server device - the "contacts list" of the network: it answers "what is the address of
// this name?" from its A records. It listens on UDP port 53. The answer goes back like any letter (routing table and
// ARP), so the asker may be in another network.
// THREADS: used only on the thread that owns the network (the UI thread).
// ": IUdpService" = it is a program that listens on a UDP port. "sealed" = no other class can be built on this one
public sealed class DnsServer : IUdpService
{
    // The most records one server holds
    public const int MaxRecords = 64;

    private readonly IpHandler _ip;                                       // the server's IP code - sends the answers
    private readonly Dictionary<string, DnsRecord> _records = new(StringComparer.Ordinal);   // by name (lower case)

    // Purpose:       Builds the DNS server of one Server device (no records yet).
    // Precondition:  receives ip - the device's IP code (not null).
    // Postcondition: returns nothing (a constructor).
    public DnsServer(IpHandler ip)
    {
        ArgumentNullException.ThrowIfNull(ip);   // null is not allowed
        _ip = ip;
    }

    // The records, sorted by name (a new list - changing the server later does not change it)
    public IReadOnlyList<DnsRecord> Records => _records.Values.OrderBy(r => r.Name, StringComparer.Ordinal).ToList();

    // Purpose:       Adds a record.
    // Precondition:  receives record - a checked record (DnsRecord.Create).
    // Postcondition: returns nothing - the name is answered from now on. Throws DomainException when the name already
    //                has a record, or the server already holds MaxRecords.
    public void AddRecord(DnsRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        if (_records.ContainsKey(record.Name))
            throw new DomainException($"{record.Name} already has a record - remove it first to change its address.");

        if (_records.Count >= MaxRecords)
            throw new DomainException($"A DNS server holds at most {MaxRecords} records.");

        _records[record.Name] = record;
    }

    // Purpose:       Removes the record of a name.
    // Precondition:  receives name - as typed (any case).
    // Postcondition: returns true when it was there (and is gone now).
    public bool RemoveRecord(string name) =>
        DnsName.TryNormalize(name, out var normalized) && _records.Remove(normalized);

    // Purpose:       Replaces all the records (loading a saved project).
    // Precondition:  receives records.
    // Postcondition: returns nothing - a second record of a name, or one beyond MaxRecords, is skipped.
    public void ReplaceRecords(IEnumerable<DnsRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);

        _records.Clear();
        foreach (var record in records)
        {
            if (_records.Count < MaxRecords)
                _records.TryAdd(record.Name, record);
        }
    }

    // Purpose:       Answers a DNS query that reached the server (see IUdpService).
    // Precondition:  receives inPort; packet - its source is the asker; datagram - should hold a DnsMessage query;
    //                context.
    // Postcondition: returns nothing - an answer (the address, or "does not exist") went back to the asker's address
    //                and port; nothing when it was not a query, or there is no way back to the asker.
    public void Receive(NetworkInterface inPort, Ipv4Packet packet, UdpDatagram datagram, IFrameContext context)
    {
        ArgumentNullException.ThrowIfNull(inPort);   // null is not allowed
        ArgumentNullException.ThrowIfNull(packet);
        ArgumentNullException.ThrowIfNull(datagram);
        ArgumentNullException.ThrowIfNull(context);

        // Only queries are answered. "is not { IsAnswer: false } query" = not a DnsMessage that is a query
        if (datagram.Payload is not DnsMessage { IsAnswer: false } query)
            return;

        // Look the name up in the records
        var answer = _records.TryGetValue(query.Name, out var record)
            ? DnsMessage.Answer(query, record.Address, record.RememberFor)
            : DnsMessage.NotFound(query);

        // Back to the asker: its address and the port it asked from, from the address it asked
        try
        {
            _ip.Send(inPort.Device.Interfaces, packet.Source, new UdpDatagram(UdpPorts.Dns, datagram.SourcePort, answer),
                context.Now, context, source: packet.Destination);
        }
        catch (DomainException)
        {
            // No way back to the asker - it will see "the DNS server did not answer"
        }
    }
}
