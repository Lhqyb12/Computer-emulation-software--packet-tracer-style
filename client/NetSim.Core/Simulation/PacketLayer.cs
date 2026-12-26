using System.Globalization;   // CultureInfo - the same number format on every computer
using NetSim.Core.Tcp;        // TcpPorts, TcpFlags

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 27: one line inside a layer of the packet inspector, e.g. "TTL" = "127".
// "sealed record" = a small class that only holds values
public sealed record PacketField(string Name, string Value);

// Step 27: one layer of a message, as the packet inspector shows it - like one envelope inside another.
// Level = its layer in the OSI model (2 = Ethernet / ARP, 3 = IP / ICMP / OSPF, 4 = UDP / TCP, 7 = DHCP, DNS, RIP, HTTP).
public sealed record PacketLayer(int Level, string Name, IReadOnlyList<PacketField> Fields)
{
    // The heading the inspector shows, e.g. "Layer 3: IPv4"
    public string Title => $"Layer {Level.ToString(CultureInfo.InvariantCulture)}: {Name}";
}

// Step 27: opens a frame layer by layer. The Ethernet layer is read here; every layer INSIDE it describes itself
// (InspectLayers - one override per kind of message, polymorphism).
// "static class" = only shared methods, nobody builds one
public static class PacketInspector
{
    // Purpose:       Every layer of a frame, from the outside in.
    // Precondition:  receives frame (not null).
    // Postcondition: returns the Ethernet layer first, then the layers of its content (at least two layers).
    public static IReadOnlyList<PacketLayer> Inspect(EthernetFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);   // null is not allowed

        // The outer envelope: who it is for, who sent it, the VLAN tag (step 22), and what is inside (EtherType)
        var ethernet = new PacketLayer(2, "Ethernet II", [
            new("Destination MAC", frame.IsBroadcast ? $"{frame.Destination} (broadcast - everyone)" : frame.Destination.ToString()),
            new("Source MAC", frame.Source.ToString()),
            new("VLAN tag (802.1Q)", frame.VlanTag is { } tag ? Number(tag) : "none"),
            new("EtherType", $"0x{(ushort)frame.EtherType:X4} ({EtherTypeName(frame.EtherType)})"),
        ]);

        // "[a, ..b]" = a new list: a, and then every item of b
        return [ethernet, .. frame.Payload.InspectLayers()];
    }

    // Purpose:       The name of an EtherType, the way books write it.
    // Precondition:  receives type.
    // Postcondition: returns "IPv4", "ARP", or "test message".
    private static string EtherTypeName(EtherType type) => type switch
    {
        EtherType.IPv4 => "IPv4",
        EtherType.Arp => "ARP",
        _ => "test message",
    };

    // Purpose:       A port number with the name of the program that uses it, when it is a known one.
    // Precondition:  receives port.
    // Postcondition: returns e.g. "53 (DNS)", "50001 (temporary - the client's side)", or just "5000".
    public static string PortName(ushort port) => port switch
    {
        UdpPorts.Dns => "53 (DNS)",
        UdpPorts.DhcpServer => "67 (DHCP server)",
        UdpPorts.DhcpClient => "68 (DHCP client)",
        TcpPorts.Http => "80 (HTTP - web server)",
        UdpPorts.Rip => "520 (RIP)",
        UdpPorts.DnsClient => $"{Number(port)} (DNS client)",
        >= TcpPorts.FirstTemporary => $"{Number(port)} (temporary - the client's side)",
        _ => Number(port),
    };

    // Purpose:       The TCP flags in capitals, the way books write them.
    // Precondition:  receives flags.
    // Postcondition: returns e.g. "SYN, ACK", or "none".
    public static string FlagNames(TcpFlags flags)
    {
        var names = new List<string>();
        if (flags.HasFlag(TcpFlags.Syn)) names.Add("SYN");
        if (flags.HasFlag(TcpFlags.Ack)) names.Add("ACK");
        if (flags.HasFlag(TcpFlags.Fin)) names.Add("FIN");
        if (flags.HasFlag(TcpFlags.Rst)) names.Add("RST");
        return names.Count == 0 ? "none" : string.Join(", ", names);
    }

    // Purpose:       A length of time in the biggest whole unit, e.g. for a DHCP lease or a DNS answer.
    // Precondition:  receives time (0 or more).
    // Postcondition: returns e.g. "1 day(s)", "5 minute(s)", "90 second(s)".
    public static string Duration(TimeSpan time)
    {
        var seconds = (long)time.TotalSeconds;   // the whole seconds

        // The biggest unit that divides it with nothing left over
        if (seconds > 0 && seconds % 86400 == 0)
            return $"{Number(seconds / 86400)} day(s)";
        if (seconds > 0 && seconds % 3600 == 0)
            return $"{Number(seconds / 3600)} hour(s)";
        if (seconds > 0 && seconds % 60 == 0)
            return $"{Number(seconds / 60)} minute(s)";
        return $"{Number(seconds)} second(s)";
    }

    // Purpose:       A whole number as text, the same on every computer.
    // Precondition:  receives value.
    // Postcondition: returns e.g. "128".
    public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
