namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 20: the kinds of ICMP message. The numbers are the official ones - a real ICMP message carries them in its "type"
// field.
// "enum" = a fixed list of named choices; ": byte" = stored as one byte, like in a real message
public enum IcmpType : byte
{
    EchoReply = 0,                // the ANSWER of ping: "yes, I am here - here is what you sent"
    DestinationUnreachable = 3,   // step 21: a router reports "I have no way to that destination"
    EchoRequest = 8,              // the QUESTION of ping: "are you there? send this back to me"
    TimeExceeded = 11,            // step 21: a router reports "the TTL of your packet ran out on the way"
}
