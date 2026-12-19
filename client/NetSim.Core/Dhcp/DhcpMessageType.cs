namespace NetSim.Core.Dhcp;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 23: the kinds of DHCP message - the four of the conversation ("DORA"), and the server's "no". The numbers are the
// official ones (a real DHCP message carries them in its "message type" option).
// "enum" = a fixed list of named choices
public enum DhcpMessageType
{
    Discover = 1,   // client -> everyone: "is there a DHCP server here? I need an address"
    Offer = 2,      // server -> client:   "I offer you this address"
    Request = 3,    // client -> everyone: "I take the address that server offered" (or: "please extend my lease")
    Ack = 5,        // server -> client:   "confirmed - the address is yours for this long"
    Nak = 6,        // server -> client:   "no - that address is not yours; start again"
}
