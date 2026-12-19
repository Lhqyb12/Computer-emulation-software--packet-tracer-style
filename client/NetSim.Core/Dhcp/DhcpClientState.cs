namespace NetSim.Core.Dhcp;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 23: where a DHCP client is in its conversation with the server.
// "enum" = a fixed list of named choices
public enum DhcpClientState
{
    Selecting,    // a Discover went out - waiting for an Offer (no address yet)
    Requesting,   // an Offer came, a Request went out - waiting for the Ack (no address yet)
    Bound,        // the Ack came - the port has its address; at half the lease it asks to extend it
    Renewing,     // it asked to extend the lease - still using the address, waiting for the Ack
}
