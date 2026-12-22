namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 20: what kind of content an IP packet (the "letter") carries. The numbers are the official ones - a real IP packet
// carries this number in its "protocol" field, so the receiver knows how to read the content.
// "enum" = a fixed list of named choices; ": byte" = each choice is stored as one byte (0-255), like in a real packet
public enum IpProtocol : byte
{
    Icmp = 1,   // checking and reporting messages - ping (step 20)
    Tcp = 6,    // step 25: a connection ("a phone call") - every piece acknowledged, lost ones sent again (web pages)
    Udp = 17,   // step 23: short messages without a connection - DHCP and DNS ride on it
    Ospf = 89,  // step 25.5: OSPF - the "map" routing protocol rides straight on IP (no UDP, no port)
}
