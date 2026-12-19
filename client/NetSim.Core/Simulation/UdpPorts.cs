namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 23: well-known UDP port numbers - the "flat numbers" every device agrees on (official numbers).
// "static class" = only fixed values - nobody builds a UdpPorts object
public static class UdpPorts
{
    public const ushort DhcpServer = 67;   // a DHCP server listens here
    public const ushort DhcpClient = 68;   // a DHCP client listens here
}
