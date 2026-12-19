namespace NetSim.Core.Tcp;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25: where one TCP connection stands - the real names (they appear in "netstat" on a real computer).
// "enum" = a fixed list of named choices
public enum TcpState
{
    SynSent,       // opening: our SYN went out, waiting for SYN-ACK (the side that called)
    SynReceived,   // opening: a SYN came, our SYN-ACK went out, waiting for the last ACK (the side that answered)
    Established,   // open - data goes both ways
    FinWait,       // closing: we sent FIN first - waiting for its ACK and for the other side's FIN
    CloseWait,     // closing: the other side sent FIN first - we may still send, then send our own FIN
    LastAck,       // closing: both sent FIN - waiting for the ACK of ours
    TimeWait,      // closed: we answered the other side's FIN - kept a few seconds in case our ACK got lost
    Closed,        // closed - nothing more happens
    Failed,        // ended without a proper close: refused (RST), no answer, or no way to the other side
}
