using System;                      // EventHandler
using NetSim.Application.Common;   // OperationResult - a "success / failure + why" answer
using System.Collections.Generic;  // IReadOnlyList (step 18)
using NetSim.Core.Devices;         // NetworkDevice, Switch, IArpDevice (step 19), IIpDevice (step 20)
using NetSim.Core.Networking;      // IPv4Address (step 19)
using NetSim.Core.Simulation;      // MacTableEntry (step 18), ArpCacheEntry (step 19)
using NetSim.Core.Dhcp;            // DhcpBinding (step 23)
using NetSim.Core.Dns;             // DnsCacheEntry (step 24)
using NetSim.Core.Tcp;             // TcpConnection (step 25)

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
    // (step 26: also when the simulation mode is turned on or off)
    event EventHandler? RunningChanged;

    // ----- The simulation mode (step 26) - slow motion, one step at a time -----

    // true = the simulation mode: the clock stands still, and the user moves it one tick at a time (Step).
    // false = the normal (real-time) mode: the clock ticks by itself
    bool IsSimulationMode { get; }

    // Purpose:       Step 26 - turns the simulation mode on or off.
    // Precondition:  receives enabled - true = on.
    // Postcondition: returns nothing. On: the clock is paused, and from now every frame that is sent, received or dropped
    //                is reported by EventRecorded. Off: the clock ticks by itself again, and nothing is reported.
    //                RunningChanged was raised (when the mode really changed).
    void SetSimulationMode(bool enabled);

    // Purpose:       Step 26 - one step of the simulation mode: the clock moves exactly one tick.
    // Precondition:  receives nothing. On the UI thread.
    // Postcondition: returns nothing. In the simulation mode, every frame on a cable reached its other end and was
    //                handled (EventRecorded tells what happened); in the real-time mode nothing happens.
    void Step();

    // Raised (always on the UI thread) in the simulation mode, once for every frame that was sent, received or dropped
    event EventHandler<SimulationEventRecord>? EventRecorded;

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

    // ----- DHCP (step 23) -----

    // Purpose:       Sets a port of a PC, laptop or server to DHCP (get the address automatically) or back to Static.
    // Precondition:  receives device - a device of the open network; port - one of its ports with a MAC address;
    //                useDhcp - true for DHCP, false for Static.
    // Postcondition: returns an OperationResult: success (DHCP -> the port's address is taken off and a Discover went
    //                out; Static -> the DHCP address is taken off, the user types one; the project is marked "unsaved"),
    //                or failure + why (not in the open network, not a PC / laptop / server, not an Ethernet port of it).
    OperationResult SetPortDhcp(NetworkDevice device, NetworkInterface port, bool useDhcp);

    // Purpose:       Makes a DHCP port ask for an address again now (like "ipconfig /renew").
    // Precondition:  receives device; port - a port set to DHCP.
    // Postcondition: returns success (a Discover went out) or failure + why (the port is not set to DHCP...).
    OperationResult RenewDhcp(NetworkDevice device, NetworkInterface port);

    // Purpose:       Does a port get its address from DHCP?
    // Precondition:  receives device; port.
    // Postcondition: returns true when it is set to DHCP (false for Static, or a device that has no DHCP client).
    bool UsesDhcp(NetworkDevice device, NetworkInterface port);

    // Purpose:       Says where a DHCP port is in getting its address - for the screen.
    // Precondition:  receives device; port.
    // Postcondition: returns e.g. "Got 192.168.10.10 from DHCP server 192.168.10.1. Lease ends in 86370 s.", or null
    //                when the port is not set to DHCP.
    string? GetDhcpStatus(NetworkDevice device, NetworkInterface port);

    // Purpose:       Gives the leases a router's DHCP server handed out that are still running.
    // Precondition:  receives router (not null).
    // Postcondition: returns them, sorted by address.
    IReadOnlyList<DhcpBinding> GetDhcpBindings(Router router);

    // ----- DNS (step 24) -----

    // Purpose:       A PC, laptop or server pings a NAME (e.g. grades.school): first its DNS client finds the address
    //                (its DNS cache, or a question to its DNS server), then the ping goes to that address.
    // Precondition:  receives device - a device of the open network; name - as typed.
    // Postcondition: returns success (the ping started - its lines appear as it goes on, the first one is "Looking up
    //                ... (DNS)" when the server is asked), or failure + why (not in the open network, not a PC / laptop /
    //                server, not a valid name, a ping of this device still runs).
    OperationResult StartPingByName(NetworkDevice device, string name);

    // Purpose:       Looks a name up only (no ping) - the "Find address (DNS)" box, like "nslookup".
    // Precondition:  receives device; name.
    // Postcondition: returns success (the lookup started - GetLookupStatus shows how it goes) or failure + why.
    OperationResult LookUpName(NetworkDevice device, string name);

    // Purpose:       Says how the device's last "Find address (DNS)" went.
    // Precondition:  receives device.
    // Postcondition: returns e.g. "grades.school is 192.168.10.50 (answered by DNS server 192.168.10.50).", or null
    //                when it did not look anything up yet.
    string? GetLookupStatus(NetworkDevice device);

    // Purpose:       Gives the answers a device's DNS client remembers (its DNS cache) that are still valid.
    // Precondition:  receives device.
    // Postcondition: returns them sorted by name - empty for a device without a DNS client.
    IReadOnlyList<DnsCacheEntry> GetDnsCache(NetworkDevice device);

    // Purpose:       Empties a device's DNS cache (the "Clear" button - like "ipconfig /flushdns").
    // Precondition:  receives device.
    // Postcondition: returns nothing - the next lookup asks the DNS server.
    void ClearDnsCache(NetworkDevice device);

    // ----- Web (step 25) -----

    // Purpose:       A PC, laptop or server opens a web page (e.g. http://grades.school/grades): DNS for a name, a TCP
    //                connection to port 80, the HTTP request, the page in parts, and the close.
    // Precondition:  receives device - a device of the open network; address - as typed.
    // Postcondition: returns success (it started - GetBrowserLines shows how it goes, GetBrowserPage the page when it
    //                arrives), or failure + why (not in the open network, not a PC / laptop / server, the address is not
    //                valid, a page of this device is still opening).
    OperationResult OpenWebPage(NetworkDevice device, string address);

    // Purpose:       What the device's browser wrote so far about the last page.
    // Precondition:  receives device.
    // Postcondition: returns a copy of the lines - empty when it opened nothing yet (or is not a PC / laptop / server).
    IReadOnlyList<string> GetBrowserLines(NetworkDevice device);

    // Purpose:       The text of the last page the device's browser received (or the explanation of a 404).
    // Precondition:  receives device.
    // Postcondition: returns the text, or null when no page arrived.
    string? GetBrowserPage(NetworkDevice device);

    // Purpose:       Is a page of this device still opening?
    // Precondition:  receives device.
    // Postcondition: returns true while it is.
    bool IsBrowsing(NetworkDevice device);

    // Purpose:       The device's TCP connections right now - like "netstat".
    // Precondition:  receives device.
    // Postcondition: returns them (a copy) - empty for a device without any.
    IReadOnlyList<TcpConnection> GetTcpConnections(NetworkDevice device);
}
