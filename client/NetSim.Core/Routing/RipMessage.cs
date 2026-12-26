using NetSim.Core.Simulation;   // UdpPayload

namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25.2: one row of a RIP message: "through me this network is so many routers away".
// Version 2 - the row carries the mask too (inside NetworkPrefix).
// "readonly record struct" = can't change after it is made, compared by value
public readonly record struct RipRow(NetworkPrefix Prefix, int Metric);

// Step 25.2: a RIP update - the rows one router tells its neighbors, inside a UDP datagram (port 520).
// 🧩 ": UdpPayload" = it IS content of a UDP datagram, like a DHCP or a DNS message. "sealed" = no other class can be
// built on this one. It can't change after it is made
public sealed class RipMessage : UdpPayload
{
    // The most rows in one message (like the real RIP) - a longer table goes out in several messages
    public const int MaxRows = 25;

    // The distance that means "I can't reach it"
    public const int Unreachable = 16;

    // Purpose:       Builds a message.
    // Precondition:  receives rows - 1 to MaxRows rows, each with a distance of 1 to 16.
    // Postcondition: returns nothing (a constructor). Throws ArgumentOutOfRangeException when the rows are not like that.
    public RipMessage(IEnumerable<RipRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);   // null is not allowed
        Rows = rows.ToList();                      // our own copy - nobody can change it later

        if (Rows.Count is 0 or > MaxRows || Rows.Any(r => r.Metric is < 1 or > Unreachable))
            throw new ArgumentOutOfRangeException(nameof(rows));
    }

    // What the sender tells
    public IReadOnlyList<RipRow> Rows { get; }

    // The protocol's name
    public override string ProtocolName => "RIP";

    // Purpose:       Says in one line what this message is (for the status line).
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "RIP update: 10.0.0.0/24 = 1, 172.16.0.0/24 = 2" (the first 3 rows, and how many more).
    public override string Describe()
    {
        var shown = string.Join(", ", Rows.Take(3).Select(r => $"{r.Prefix} = {r.Metric}"));
        return Rows.Count > 3
            ? $"RIP update: {shown} and {Rows.Count - 3} more"
            : $"RIP update: {shown}";
    }

    // Purpose:       Step 27 - the RIP layer for the packet inspector: one line per network the router tells about.
    // Precondition:  receives nothing.
    // Postcondition: returns one layer: the version, then "network = metric" lines (16 = unreachable).
    public override PacketLayer InspectLayer()
    {
        var fields = new List<PacketField> { new("Version", "2") };
        foreach (var row in Rows)
        {
            // 16 = "infinity" in RIP: the network cannot be reached (step 25.3)
            fields.Add(new(row.Prefix.ToString(), row.Metric >= 16
                ? "metric 16 (unreachable)"
                : $"metric {PacketInspector.Number(row.Metric)} (routers on the way)"));
        }

        return new PacketLayer(7, "RIP", fields);
    }
}
