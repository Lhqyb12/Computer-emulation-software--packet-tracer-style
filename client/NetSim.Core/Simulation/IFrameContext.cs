using NetSim.Core.Networking;   // NetworkInterface

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 17: what a device may DO with a frame it received - the engine hands it to NetworkDevice.ReceiveFrame.
// A device never touches the engine, the clock or the queue directly; it only says what it decided:
// send the frame on, take it, or drop it. The engine does the rest (and reports it to the screen).
// "interface" = a list of WHAT can be done, without HOW (the engine has the class that does it)
public interface IFrameContext
{
    // Step 18: the SIMULATION time when the frame arrived - how long the simulation clock has been running (ticks x tick
    // length). It stands still while the simulation is paused. A switch uses it to know how old a learned address is
    TimeSpan Now { get; }

    // Purpose:       Sends a frame out of one of the device's own ports (e.g. a switch passing a frame on).
    // Precondition:  receives outPort - a port of the device that is handling the frame; frame - the frame to send.
    // Postcondition: returns nothing - the frame is on its way (it arrives at the next clock tick), or it was dropped
    //                with the reason (port off, no cable, link down...).
    void Send(NetworkInterface outPort, EthernetFrame frame);

    // Purpose:       Says that the device took the frame - it was meant for it and has reached its goal.
    // Precondition:  receives inPort - the port it arrived on; frame - the frame.
    // Postcondition: returns nothing - the engine reports "received".
    void Accept(NetworkInterface inPort, EthernetFrame frame);

    // Purpose:       Says that the device threw the frame away.
    // Precondition:  receives inPort - the port it arrived on; frame - the frame; reason - why, in a few words.
    // Postcondition: returns nothing - the engine reports "dropped" with the reason.
    void Drop(NetworkInterface inPort, EthernetFrame frame, string reason);
}
