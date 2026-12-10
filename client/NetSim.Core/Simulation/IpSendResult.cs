namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 20: what happened to a packet IpHandler.Send was asked to send.
// "enum" = a fixed list of named choices
public enum IpSendResult
{
    Sent,            // the next device's MAC address was known - the frame is on its way
    WaitingForArp,   // not known yet - the packet waits, and goes out as soon as the ARP answer arrives
}
