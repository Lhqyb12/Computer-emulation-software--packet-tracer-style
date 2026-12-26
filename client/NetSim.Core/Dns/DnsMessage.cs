using NetSim.Core.Networking;   // IPv4Address
using NetSim.Core.Simulation;   // UdpPayload

namespace NetSim.Core.Dns;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 24: one DNS message, inside a UDP datagram (to / from the server's port 53):
//   - a QUERY:  "what is the address of this name?";
//   - an ANSWER: "this name is at this address - remember it for this long", or "this name does not exist".
// TransactionId: a number the asker picks for one question - the answer carries it back, so the asker knows which of
// its questions it answers (like DHCP's, step 23).
// ": UdpPayload" = it IS content of a UDP datagram. "sealed" = no other class can be built on this one.
// Private constructor - use Query / Answer / NotFound. It can't change after it is made
public sealed class DnsMessage : UdpPayload
{
    // Purpose:       Builds a message from all its values. Private - use the factory methods.
    // Precondition:  receives the values (null for those this kind does not use).
    // Postcondition: returns nothing (a constructor).
    private DnsMessage(ushort transactionId, bool isAnswer, string name, IPv4Address? address, TimeSpan? rememberFor)
    {
        TransactionId = transactionId;
        IsAnswer = isAnswer;
        Name = name;
        Address = address;
        RememberFor = rememberFor;
    }

    public ushort TransactionId { get; }    // the question's number - the answer carries the same one
    public bool IsAnswer { get; }            // false = a query, true = an answer
    public string Name { get; }              // the name asked about
    public IPv4Address? Address { get; }     // an answer's address - null in a query, and when the name does not exist
    public TimeSpan? RememberFor { get; }    // how long the asker may remember the answer

    // true for an answer that found the name
    public bool Found => IsAnswer && Address is not null;

    // Purpose:       Builds a QUERY: "what is the address of this name?".
    // Precondition:  receives transactionId; name (already checked, lower case).
    // Postcondition: returns the message.
    public static DnsMessage Query(ushort transactionId, string name) => new(transactionId, false, name, null, null);

    // Purpose:       Builds the ANSWER to a query: "the name is at this address, remember it for this long".
    // Precondition:  receives query - the question answered; address; rememberFor.
    // Postcondition: returns the message (with the query's number and name).
    public static DnsMessage Answer(DnsMessage query, IPv4Address address, TimeSpan rememberFor)
    {
        ArgumentNullException.ThrowIfNull(query);   // null is not allowed
        return new(query.TransactionId, true, query.Name, address, rememberFor);
    }

    // Purpose:       Builds the answer "this name does not exist".
    // Precondition:  receives query - the question answered.
    // Postcondition: returns the message (no address).
    public static DnsMessage NotFound(DnsMessage query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new(query.TransactionId, true, query.Name, null, null);
    }

    // The protocol's name
    public override string ProtocolName => "DNS";

    // Purpose:       Says in one line what this message is (for the status line).
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "DNS query: grades.school?", "DNS answer: grades.school is 192.168.10.50",
    //                "DNS answer: grades.school does not exist".
    public override string Describe() =>
        !IsAnswer ? $"DNS query: {Name}?"
        : Address is { } address ? $"DNS answer: {Name} is {address}"
        : $"DNS answer: {Name} does not exist";

    // Purpose:       Step 27 - the DNS layer for the packet inspector.
    // Precondition:  receives nothing.
    // Postcondition: returns one layer: question or answer, its number, the name, and (an answer) the address.
    public override PacketLayer InspectLayer()
    {
        var fields = new List<PacketField>
        {
            new("Kind", IsAnswer ? "Answer" : "Query (a question)"),
            new("Transaction ID", $"{PacketInspector.Number(TransactionId)} (the answer carries the same number)"),
            new("Name", Name),
        };

        if (IsAnswer)
            fields.Add(new("Address", Address is { } address ? address.ToString() : "none - the name does not exist"));
        if (RememberFor is { } rememberFor)
            fields.Add(new("Remember for", PacketInspector.Duration(rememberFor)));

        return new PacketLayer(7, "DNS", fields);
    }
}
