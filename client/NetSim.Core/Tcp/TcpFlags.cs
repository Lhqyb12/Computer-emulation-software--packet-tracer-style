namespace NetSim.Core.Tcp;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25: the small "switches" on a TCP segment that say what it does. A segment may have several at once
// (e.g. SYN + ACK in the second message of the three-way handshake). The numbers are the real bits of a TCP header.
// "[Flags]" = the choices can be combined with "|" (Syn | Ack); "enum" = a fixed list of named choices;
// ": byte" = stored as one byte, like in a real header
[Flags]
public enum TcpFlags : byte
{
    None = 0,    // no switch on - a plain data segment would still carry ACK, so this is rare
    Fin = 1,     // "I finished sending" - closing (lesson 4)
    Syn = 2,     // "I want to open a connection" - the first two messages of the handshake (lesson 2)
    Rst = 4,     // "nobody here / stop" - the answer to a segment for a port nobody listens on (decision 5)
    Ack = 16,    // "I received everything up to AcknowledgmentNumber" (lesson 3)
}
