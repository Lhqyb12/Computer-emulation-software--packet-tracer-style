namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 23: well-known UDP port numbers - the "flat numbers" every device agrees on (official numbers).
// "static class" = only fixed values - nobody builds a UdpPorts object
public static class UdpPorts
{
    public const ushort DhcpServer = 67;   // a DHCP server listens here
    public const ushort DhcpClient = 68;   // a DHCP client listens here
    public const ushort Dns = 53;          // step 24: a DNS server listens here
    public const ushort Rip = 520;         // step 25.2: routers that talk RIP send from it and listen on it
    public const ushort DnsClient = 49152; // step 24: the answers of a DNS server come back to this port of the asker
                                           // (a real PC picks a random high port per question; one fixed port keeps it simple)
}
