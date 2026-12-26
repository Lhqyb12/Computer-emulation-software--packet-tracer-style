namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 20: an ICMP echo message - the content of the "letter" when a device pings another one.
// The question (Echo Request) and the answer (Echo Reply) carry the same two numbers, so the asker knows which of its
// questions an answer belongs to:
//   - Identifier: which ping this is (two pings at the same time get different identifiers);
//   - SequenceNumber: which attempt of that ping - 1, 2, 3, 4.
// ": IpPayload" = it IS content of an IP packet. "sealed" = no other class can be built on this one.
// It can't change after it is made (only "get")
public sealed class IcmpEchoMessage : IpPayload
{
    // Purpose:       Builds an echo message. Private - use CreateRequest or CreateReplyTo, which fill it the right way.
    // Precondition:  receives type - question or answer; identifier; sequenceNumber.
    // Postcondition: returns nothing (a constructor).
    private IcmpEchoMessage(IcmpType type, ushort identifier, ushort sequenceNumber)
    {
        Type = type;
        Identifier = identifier;
        SequenceNumber = sequenceNumber;
    }

    // A question (EchoRequest) or an answer (EchoReply)
    public IcmpType Type { get; }

    // Which ping this message belongs to. "ushort" = a whole number from 0 to 65,535 (2 bytes, like in a real message)
    public ushort Identifier { get; }

    // Which attempt of that ping: 1, 2, 3, 4
    public ushort SequenceNumber { get; }

    // true for a question
    public bool IsRequest => Type == IcmpType.EchoRequest;

    // Purpose:       Builds a QUESTION: "are you there?".
    // Precondition:  receives identifier - which ping; sequenceNumber - which attempt.
    // Postcondition: returns the message.
    public static IcmpEchoMessage CreateRequest(ushort identifier, ushort sequenceNumber) =>
        new(IcmpType.EchoRequest, identifier, sequenceNumber);

    // Purpose:       Builds the ANSWER to a question - with the question's own two numbers ("the echo").
    // Precondition:  receives request - the question being answered (not null).
    // Postcondition: returns the answer.
    public static IcmpEchoMessage CreateReplyTo(IcmpEchoMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);   // null is not allowed
        return new(IcmpType.EchoReply, request.Identifier, request.SequenceNumber);
    }

    // The official protocol number of ICMP (1) and its name
    public override IpProtocol Protocol => IpProtocol.Icmp;
    public override string ProtocolName => "ICMP";

    // Purpose:       Says in one line what this message is.
    // Precondition:  receives nothing.
    // Postcondition: returns "ICMP echo request (ping) seq=1" or "ICMP echo reply seq=1".
    public override string Describe() => IsRequest
        ? $"ICMP echo request (ping) seq={SequenceNumber}"
        : $"ICMP echo reply seq={SequenceNumber}";

    // Purpose:       Step 27 - the ICMP layer of a ping for the packet inspector.
    // Precondition:  receives nothing.
    // Postcondition: returns one layer: the type (question / answer) and its two numbers.
    public override IReadOnlyList<PacketLayer> InspectLayers() =>
    [
        new PacketLayer(3, "ICMP", [
            new("Type", IsRequest ? "8 (Echo Request - are you there?)" : "0 (Echo Reply - yes, I am here)"),
            new("Identifier", $"{PacketInspector.Number(Identifier)} (which ping it belongs to)"),
            new("Sequence number", $"{PacketInspector.Number(SequenceNumber)} (which attempt)"),
        ]),
    ];
}
