using NetSim.Core.Networking;   // IPv4Address
using NetSim.Core.Simulation;   // IpPayload, IpProtocol

namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25.5: an OSPF message - it rides straight inside an IP packet (protocol 89, no UDP, no port), and always says
// which router sent it (its Router ID).
// 🧩 ": IpPayload" = it IS content of an IP packet, like ping. "abstract" = only its kinds are built (Hello, Update)
public abstract class OspfMessage : IpPayload
{
    // Purpose:       Builds the common part.
    // Precondition:  receives routerId - the sender's Router ID.
    // Postcondition: returns nothing (a constructor). "protected" = only its kinds call it
    protected OspfMessage(IPv4Address routerId) => RouterId = routerId;

    // The sender's Router ID - its fixed name on the map
    public IPv4Address RouterId { get; }

    // The official protocol number, and the name
    public override IpProtocol Protocol => IpProtocol.Ospf;
    public override string ProtocolName => "OSPF";
}

// Step 25.5: "Hello" - sent every 10 seconds out of every OSPF port: "I am here, and these are the routers I hear on
// this cable". A router that sees ITS OWN Router ID in a neighbor's Hello knows they hear each other (two-way).
public sealed class OspfHello : OspfMessage
{
    // Purpose:       Builds a Hello.
    // Precondition:  receives routerId; seen - the Router IDs the sender hears on this cable.
    // Postcondition: returns nothing (a constructor).
    public OspfHello(IPv4Address routerId, IEnumerable<IPv4Address> seen)
        : base(routerId)
    {
        ArgumentNullException.ThrowIfNull(seen);   // null is not allowed
        Seen = seen.ToList();
    }

    // The routers the sender hears on this cable
    public IReadOnlyList<IPv4Address> Seen { get; }

    // Purpose:       Says in one line what this message is.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "OSPF Hello from 10.0.12.1, hears 10.0.23.2".
    public override string Describe() => Seen.Count == 0
        ? $"OSPF Hello from {RouterId}, hears nobody yet"
        : $"OSPF Hello from {RouterId}, hears {string.Join(", ", Seen)}";

    // Purpose:       Step 27 - the OSPF Hello layer for the packet inspector.
    // Precondition:  receives nothing.
    // Postcondition: returns one layer: who says hello, and which neighbors it already hears.
    public override IReadOnlyList<PacketLayer> InspectLayers() =>
    [
        new PacketLayer(3, "OSPF Hello", [
            new("Router ID", RouterId.ToString()),
            new("Neighbors it hears", Seen.Count == 0 ? "nobody yet" : string.Join(", ", Seen)),
        ]),
    ];
}

// Step 25.6: "Update" - carries map letters (LSAs) from router to router, until every router has the newest letter of
// every router.
public sealed class OspfUpdate : OspfMessage
{
    // The most letters in one message - more go out in several messages
    public const int MaxLsas = 25;

    // Purpose:       Builds an Update.
    // Precondition:  receives routerId - the sender; lsas - 1 to MaxLsas letters.
    // Postcondition: returns nothing (a constructor). Throws ArgumentOutOfRangeException for another number of letters.
    public OspfUpdate(IPv4Address routerId, IEnumerable<OspfLsa> lsas)
        : base(routerId)
    {
        ArgumentNullException.ThrowIfNull(lsas);   // null is not allowed
        Lsas = lsas.ToList();

        if (Lsas.Count is 0 or > MaxLsas)
            throw new ArgumentOutOfRangeException(nameof(lsas));
    }

    // The letters
    public IReadOnlyList<OspfLsa> Lsas { get; }

    // Purpose:       Says in one line what this message is.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "OSPF Update from 10.0.12.1: the map letters of 10.0.12.1 (#3), 10.0.23.3 (#2)".
    public override string Describe() =>
        $"OSPF Update from {RouterId}: the map letters of {string.Join(", ", Lsas.Select(l => $"{l.RouterId} (#{l.Sequence})"))}";

    // Purpose:       Step 27 - the OSPF Update layer for the packet inspector: one line per map letter (LSA) inside.
    // Precondition:  receives nothing.
    // Postcondition: returns one layer: who sends it, then each LSA in one line (writer, number, neighbors, networks).
    public override IReadOnlyList<PacketLayer> InspectLayers()
    {
        var fields = new List<PacketField> { new("Router ID", RouterId.ToString()) };
        foreach (var lsa in Lsas)
            fields.Add(new("LSA (map letter)", lsa.Describe()));

        return [new PacketLayer(3, "OSPF Link State Update", fields)];
    }
}
