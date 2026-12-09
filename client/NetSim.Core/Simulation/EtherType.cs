namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 17: the "EtherType" - a number inside every Ethernet frame that says what kind of content it carries, so the
// receiver knows how to read it. The numbers are the real, official ones (the same values a real network card uses).
// "enum ... : ushort" = a closed list of names, each stored as a 16-bit number (exactly the size of the real field)
public enum EtherType : ushort
{
    IPv4 = 0x0800,   // an IP packet (ping, step 20; TCP/UDP, step 25)
    Arp = 0x0806,    // an ARP message - "who has this IP address?" (step 19)
    Test = 0x88B5,   // our test message (step 17). 0x88B5 is reserved for local experiments, so it can't clash with a real one
}
