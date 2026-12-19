using NetSim.Core.Simulation;   // IFrameSender

namespace NetSim.Core.Tcp;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25: a PROGRAM that talks over TCP connections (a web server, a browser). The connection tells it what happened;
// "now" and "sender" let it answer at once (e.g. send the page when the request is complete).
// 🧩 Like IUdpService (step 23): the TCP code calls these methods without knowing which program it is.
// "interface" = a list of WHAT can be done, without HOW
public interface ITcpApplication
{
    // Purpose:       The connection is open (the three-way handshake ended).
    // Precondition:  receives connection; now - the simulation time; sender - what puts frames on the cables.
    // Postcondition: returns nothing - the program may send now.
    void OnConnected(TcpConnection connection, TimeSpan now, IFrameSender sender);

    // Purpose:       New characters arrived, in order (a duplicate is never passed on twice).
    // Precondition:  receives connection; data - the new characters; now; sender.
    // Postcondition: returns nothing.
    void OnDataReceived(TcpConnection connection, string data, TimeSpan now, IFrameSender sender);

    // Purpose:       The other side finished sending (its FIN arrived) - nothing more will come from it.
    // Precondition:  receives connection; now; sender.
    // Postcondition: returns nothing - the program usually closes its side too (Close).
    void OnPeerFinished(TcpConnection connection, TimeSpan now, IFrameSender sender);

    // Purpose:       The connection ended - properly (Closed / TimeWait) or not (Failed, with connection.Problem).
    // Precondition:  receives connection.
    // Postcondition: returns nothing - the program forgets it.
    void OnEnded(TcpConnection connection);
}
