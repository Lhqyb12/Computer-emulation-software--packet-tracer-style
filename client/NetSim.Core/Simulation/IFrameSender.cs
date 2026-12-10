using NetSim.Core.Networking;   // NetworkInterface

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 20: "something that can put a frame on a cable". Two things can:
//   - the engine itself (SimulationEngine.Send) - when a device STARTS a message (a ping the user asked for);
//   - the context a device gets with a frame it received (IFrameContext.Send) - when it sends something because of that
//     frame (an answer, or a waiting packet whose MAC address just arrived).
// 🧩 The IP code (IpHandler) sends through this interface, so the SAME code works in both cases - it never needs to know
// which one it was given.
// "interface" = a list of WHAT can be done, without HOW
public interface IFrameSender
{
    // Purpose:       Sends a frame out of one of the device's own ports.
    // Precondition:  receives outPort - the port to send from; frame - the frame. On the thread that owns the network.
    // Postcondition: returns nothing - the frame is on its way (it arrives at the next clock tick), or it was dropped
    //                with the reason (port off, no cable, link down...).
    void Send(NetworkInterface outPort, EthernetFrame frame);
}
