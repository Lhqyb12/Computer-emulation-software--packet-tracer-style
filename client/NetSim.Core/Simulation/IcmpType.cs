namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 20: the two kinds of ICMP message that ping uses. The numbers are the official ones - a real ICMP message
// carries 8 or 0 in its "type" field.
// "enum" = a fixed list of named choices; ": byte" = stored as one byte, like in a real message
public enum IcmpType : byte
{
    EchoReply = 0,     // the ANSWER: "yes, I am here - here is what you sent"
    EchoRequest = 8,   // the QUESTION: "are you there? send this back to me"
}
