using System.Text;              // StringBuilder
using NetSim.Core.Simulation;   // IpPayload, IpProtocol

namespace NetSim.Core.Tcp;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25: a TCP SEGMENT - the content of an IP packet when two programs talk over a CONNECTION ("a phone call",
// lesson 1). Like a UDP datagram it has two port numbers (which program sent it, which program it is for); on top of
// them it has:
//   - SequenceNumber: the number of the FIRST character of Data (characters are counted from a random start - decision 1).
//     A SYN and a FIN count as one character too, so each of them gets its own number.
//   - AcknowledgmentNumber: (with the ACK flag) "I received everything before this number - send me this one next".
//   - Flags: SYN / ACK / FIN / RST.
//   - Data: the characters it carries - empty for SYN, a plain ACK, FIN and RST; at most MaxData (decision 3).
// ": IpPayload" = it IS content of an IP packet (like ICMP and UDP). "sealed" = no other class can be built on this one.
// It can't change after it is made (only "get")
public sealed class TcpSegment : IpPayload
{
    // The most characters one segment carries (decision 3) - a longer page is cut into several segments
    public const int MaxData = 200;

    // Purpose:       Builds a segment.
    // Precondition:  receives sourcePort, destinationPort; sequenceNumber; acknowledgmentNumber (0 without ACK); flags;
    //                data - the characters (null = none, at most MaxData).
    // Postcondition: returns nothing (a constructor). Throws ArgumentException when data is longer than MaxData.
    public TcpSegment(ushort sourcePort, ushort destinationPort, uint sequenceNumber, uint acknowledgmentNumber,
        TcpFlags flags, string? data = null)
    {
        data ??= string.Empty;   // "??=" = when it is null, use an empty text
        if (data.Length > MaxData)
            throw new ArgumentException($"A segment carries at most {MaxData} characters.", nameof(data));

        SourcePort = sourcePort;
        DestinationPort = destinationPort;
        SequenceNumber = sequenceNumber;
        AcknowledgmentNumber = acknowledgmentNumber;
        Flags = flags;
        Data = data;
    }

    // Which program sent it, and which program it is for. "ushort" = 0 to 65,535 (2 bytes, like in a real header)
    public ushort SourcePort { get; }
    public ushort DestinationPort { get; }

    // The number of the first character it carries (or of its SYN / FIN). "uint" = 0 to about 4 billion (4 bytes)
    public uint SequenceNumber { get; }

    // "Everything before this number arrived" - meaningful only with the ACK flag
    public uint AcknowledgmentNumber { get; }

    // Its switches
    public TcpFlags Flags { get; }

    // The characters it carries (may be empty)
    public string Data { get; }

    // Shortcuts: is this switch on? ("HasFlag" = is this bit in the combination)
    public bool IsSyn => Flags.HasFlag(TcpFlags.Syn);
    public bool IsAck => Flags.HasFlag(TcpFlags.Ack);
    public bool IsFin => Flags.HasFlag(TcpFlags.Fin);
    public bool IsRst => Flags.HasFlag(TcpFlags.Rst);

    // How many sequence numbers it uses: its characters, +1 for a SYN, +1 for a FIN (a plain ACK uses none)
    public uint Length => (uint)Data.Length + (IsSyn ? 1u : 0u) + (IsFin ? 1u : 0u);

    // The official protocol number of TCP (6)
    public override IpProtocol Protocol => IpProtocol.Tcp;

    // "HTTP" when it carries a web request or answer (the only kind of data so far), otherwise "TCP"
    public override string ProtocolName => Data.Length > 0 ? "HTTP" : "TCP";

    // Purpose:       Says in one line what this segment is.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "TCP SYN seq=4100 (50000 -> 80)", "TCP SYN, ACK seq=7300 ack=4101 (80 -> 50000)",
    //                "TCP data seq=4101 ack=7301, 38 characters: GET /grades HTTP/1.1 (50000 -> 80)".
    public override string Describe()
    {
        var text = new StringBuilder("TCP ");   // StringBuilder = builds a text piece by piece

        // The switches by name, e.g. "SYN, ACK" - or "data" for a data segment with only ACK
        var names = new List<string>();
        if (IsSyn) names.Add("SYN");
        if (IsFin) names.Add("FIN");
        if (IsRst) names.Add("RST");
        if (IsAck && (names.Count > 0 || Data.Length == 0)) names.Add("ACK");
        text.Append(Data.Length > 0 && names.Count == 0 ? "data" : string.Join(", ", names));

        // The numbers
        text.Append($" seq={SequenceNumber}");
        if (IsAck)
            text.Append($" ack={AcknowledgmentNumber}");

        // The data: how much, and its first line (e.g. "GET /grades HTTP/1.1" or "HTTP/1.1 200 OK")
        if (Data.Length > 0)
        {
            var firstLine = Data.Split('\n')[0].TrimEnd('\r');
            text.Append($", {Data.Length} characters: {(firstLine.Length > 40 ? firstLine[..40] + "..." : firstLine)}");
        }

        text.Append($" ({SourcePort} -> {DestinationPort})");
        return text.ToString();
    }

    // Purpose:       Step 27 - the TCP layer for the packet inspector, and the HTTP layer when it carries data.
    // Precondition:  receives nothing.
    // Postcondition: returns the TCP layer (ports, numbers, flags); plus an HTTP layer with the text when there is data.
    public override IReadOnlyList<PacketLayer> InspectLayers()
    {
        var tcp = new PacketLayer(4, "TCP", [
            new("Source port", PacketInspector.PortName(SourcePort)),
            new("Destination port", PacketInspector.PortName(DestinationPort)),
            new("Sequence number", $"{PacketInspector.Number(SequenceNumber)} (the number of my first character here)"),
            new("Acknowledgment number", IsAck
                ? $"{PacketInspector.Number(AcknowledgmentNumber)} (the next number I expect from you)"
                : "0 (no ACK yet)"),
            new("Flags", PacketInspector.FlagNames(Flags)),
            new("Data length", $"{PacketInspector.Number(Data.Length)} characters"),
        ]);

        // No data = only opening, acknowledging or closing - no HTTP layer
        if (Data.Length == 0)
            return [tcp];

        return [tcp, new PacketLayer(7, "HTTP", [new("Data", Data)])];
    }
}
