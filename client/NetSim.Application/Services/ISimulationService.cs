using System;                      // EventHandler
using NetSim.Application.Common;   // OperationResult - a "success / failure + why" answer
using System.Collections.Generic;  // IReadOnlyList (step 18)
using NetSim.Core.Devices;         // NetworkDevice, Switch, IArpDevice (step 19), IIpDevice (step 20)
using NetSim.Core.Networking;      // IPv4Address (step 19)
using NetSim.Core.Simulation;      // MacTableEntry (step 18), ArpCacheEntry (step 19)

namespace NetSim.Application.Services;   // the "address" of this file: the Services part of the Application layer

// Step 17: the simulation, as the screens see it - start / pause the clock, send a test message, and hear what happened.
// The engine itself (frames, clock thread, queue) lives in NetSim.Core; this service joins it to the OPEN network.
// "interface" = a list of WHAT can be done, without HOW (SimulationService does the work)
public interface ISimulationService
{
    // true while the simulation clock is ticking
    bool IsRunning { get; }

    // Purpose:       Starts the simulation clock (or lets a paused one go on).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - frames move again; RunningChanged was raised.
    void Start();

    // Purpose:       Pauses the simulation clock. Frames on the cables wait where they are.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - nothing moves until Start; RunningChanged was raised.
    void Pause();

    // Raised after Start or Pause, so a Play / Pause button can show the right state
    event EventHandler? RunningChanged;

    // Purpose:       Sends a test message from a device to everyone (broadcast), out of every port that is on and has a cable.
    // Precondition:  receives device - a device of the open network.
    // Postcondition: returns Success when at least one frame went out (ActivityReported will tell who received it);
    //                Failure with the reason when the device is not in the open network or has no connected port.
    OperationResult SendTestFrame(NetworkDevice device);

    // Raised (always on the UI thread) with one short line for every frame that reached a device or was dropped,
    // e.g. "PC2 received: Test message from PC1" or "PC3 dropped a frame: not addressed to this device"
    event EventHandler<string>? ActivityReported;

    // ----- A switch's MAC address table (step 18) -----

    // The simulation time - how long the simulation clock has been running. It stands still while paused
    TimeSpan SimulationTime { get; }

    // Purpose:       Gives the lines of a switch's MAC address table that are still true.
    // Precondition:  receives networkSwitch - a switch (not null).
    // Postcondition: returns the lines, sorted by port (lines that are too old, or whose port is off / has no cable, are
    //                removed first - so the screen never shows a line that is not true).
    IReadOnlyList<MacTableEntry> GetMacTable(Switch networkSwitch);

    // Purpose:       Empties a switch's MAC address table ("Clear table").
    // Precondition:  receives networkSwitch - a switch (not null).
    // Postcondition: returns nothing - the table is empty; the switch learns again from the next frames.
    void ClearMacTable(Switch networkSwitch);

    // ----- ARP (step 19) -----

    // Purpose:       A device looks for the MAC address of an IP address (the "Find MAC (ARP)" button).
    // Precondition:  receives device - a device of the open network that speaks IP (PC, laptop, server, router);
    //                targetIp - the IP address whose MAC address is wanted.
    // Postcondition: returns Success when the answer was already in the device's ARP table (ActivityReported says it),
    //                or the ARP question was sent to everyone (the answer arrives with the next ticks). When the target is
    //                in another network, the question is about the device's default gateway. Failure with the reason
    //                when it can't be done (not in the open network, not an IP device, its own address, no connected
    //                port with an IP address, another network and no gateway).
    OperationResult FindMacAddress(NetworkDevice device, IPv4Address targetIp);

    // Purpose:       Gives the lines of a device's ARP table that are still true.
    // Precondition:  receives device - a device that speaks IP (not null).
    // Postcondition: returns the lines, sorted by IP address (old lines, and lines of ports that are off / have no cable,
    //                are removed first).
    IReadOnlyList<ArpCacheEntry> GetArpTable(IArpDevice device);

    // Purpose:       Empties a device's ARP table ("Clear table").
    // Precondition:  receives device - a device that speaks IP (not null).
    // Postcondition: returns nothing - the table is empty; the device asks again next time.
    void ClearArpTable(IArpDevice device);

    // ----- Ping (step 20) -----

    // Purpose:       A device pings an IP address - 4 attempts, like Windows (the "Ping" button).
    // Precondition:  receives device - a device of the open network that speaks IP (PC, laptop, server, router);
    //                target - the address to ping.
    // Postcondition: returns Success when the ping started (its lines appear with the next ticks - see GetPingLines).
    //                Failure with the reason when it can't start: not in the open network, not an IP device, a ping of
    //                this device is still running, no connected port with an IP address, another network and no gateway.
    OperationResult StartPing(NetworkDevice device, IPv4Address target);

    // Purpose:       Gives what the last ping of a device has written so far ("Pinging...", "Reply from...", the summary).
    // Precondition:  receives device (not null).
    // Postcondition: returns the lines - empty when the device has not pinged yet (since the project was opened).
    IReadOnlyList<string> GetPingLines(NetworkDevice device);

    // Purpose:       Is a ping of this device still running?
    // Precondition:  receives device (not null).
    // Postcondition: returns true while its last ping has not written its summary yet.
    bool IsPinging(NetworkDevice device);
}
