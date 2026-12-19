namespace NetSim.Core.Tcp;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25: the TCP port numbers ("flat numbers") the simulator uses. TCP ports and UDP ports are two separate lists:
// TCP port 80 and UDP port 80 are different flats.
// "static" = only constants, nobody builds a TcpPorts
public static class TcpPorts
{
    public const ushort Http = 80;                 // a web server listens here - the real, worldwide number
    public const ushort FirstTemporary = 50000;    // the first port a PC opens a connection FROM (each new one +1)
    public const ushort LastTemporary = 65535;     // the last one - after it, back to FirstTemporary
}
