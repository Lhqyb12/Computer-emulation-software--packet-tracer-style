using System;                      // EventHandler, EventArgs, ArgumentNullException, IDisposable
using System.Collections.Generic;  // IReadOnlyList (step 18)
using System.Linq;                 // Where - keep only the ports that can send
using NetSim.Application.Common;   // OperationResult, OperationErrorType
using NetSim.Application.State;    // IApplicationState - the open network
using NetSim.Core.Common.Exceptions; // DomainException - the ARP code's "can't do it, and why" (step 19)
using NetSim.Core.Devices;         // NetworkDevice
using NetSim.Core.Networking;      // MacAddress
using NetSim.Core.Simulation;      // SimulationEngine, EthernetFrame, TestPayload, SimulationEventArgs, MacTableEntry, PingSession
using NetSim.Core.Dhcp;            // DhcpBinding (step 23)
using NetSim.Core.Dns;             // DnsLookup, DnsName, DnsCacheEntry (step 24)
using NetSim.Core.Tcp;             // TcpConnection (step 25)

namespace NetSim.Application.Services;   // the "address" of this file: the Services part of the Application layer

// Step 17: joins the simulation engine (NetSim.Core) to the open network and to the screens.
//   - It builds the test frames and hands them to the engine.
//   - It turns the engine's events into short lines of text for the status line.
//   - When another project is opened, it clears the frames that are still on the cables (they belong to the old network).
// One per sign-in (Scoped), like the engine it uses. "IDisposable" = it stops listening to the engine and the state
public sealed class SimulationService : ISimulationService, IDisposable
{
    private readonly IApplicationState _applicationState;   // the open network
    private readonly SimulationEngine _engine;              // the engine (built in NetSim.App, with the UI thread's Dispatcher)

    // Step 20: the last ping of each device - kept after it ends, so its lines stay on the screen. Not saved
    private readonly Dictionary<NetworkDevice, PingSession> _pings = [];

    // Step 20: the identifier of the next ping - every ping gets its own, so answers of an old ping are never mixed up
    private ushort _nextPingIdentifier;

    // Purpose:       Builds the service and starts listening to the engine and to "another network was opened".
    // Precondition:  receives applicationState, engine - given by the DI container (not null).
    // Postcondition: returns nothing (a constructor).
    public SimulationService(IApplicationState applicationState, SimulationEngine engine)
    {
        ArgumentNullException.ThrowIfNull(applicationState);   // null is not allowed
        ArgumentNullException.ThrowIfNull(engine);

        _applicationState = applicationState;   // keep the open-network state
        _engine = engine;                       // keep the engine

        // "+=" = when the event is raised, run the named method. Named, so Dispose can remove them with "-="
        _engine.FrameSent += OnFrameSent;                                  // step 26: a frame went out onto a cable
        _engine.FrameAccepted += OnFrameAccepted;                          // a device took a frame
        _engine.FrameDropped += OnFrameDropped;                            // a frame was dropped
        _engine.Ticked += OnTicked;                                        // step 20: every tick - the pings check their timeouts
        _applicationState.CurrentNetworkChanged += OnCurrentNetworkChanged; // another project was opened / closed
    }

    // true while the clock is ticking - read from the engine
    public bool IsRunning => _engine.IsRunning;

    // Raised after Start / Pause
    public event EventHandler? RunningChanged;

    // Raised with one line of text per arrival / drop (on the UI thread - the engine raises its events there)
    public event EventHandler<string>? ActivityReported;

    // Purpose:       Starts the clock (see ISimulationService).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the clock ticks; RunningChanged was raised.
    public void Start()
    {
        // Step 26: in the simulation mode the clock moves only by Step - Play does nothing
        if (IsSimulationMode)
            return;

        _engine.Start();
        RunningChanged?.Invoke(this, EventArgs.Empty);
    }

    // Purpose:       Pauses the clock (see ISimulationService).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - no ticks until Start; RunningChanged was raised.
    public void Pause()
    {
        _engine.Pause();
        RunningChanged?.Invoke(this, EventArgs.Empty);
    }

    // ----- The simulation mode (step 26) -----

    // true = the simulation mode is on (see ISimulationService). "private set" = only SetSimulationMode changes it
    public bool IsSimulationMode { get; private set; }

    // Step 26: true after Dispose (sign-out) - from then on the simulation mode never starts the clock again
    private bool _disposed;

    // Raised in the simulation mode for every frame that was sent, received or dropped (on the UI thread)
    public event EventHandler<SimulationEventRecord>? EventRecorded;

    // Purpose:       Step 26 - turns the simulation mode on or off (see ISimulationService).
    // Precondition:  receives enabled.
    // Postcondition: returns nothing - on: the clock is paused; off: it ticks by itself again. RunningChanged was raised
    //                when the mode changed.
    public void SetSimulationMode(bool enabled)
    {
        if (IsSimulationMode == enabled || _disposed)
            return;   // nothing changed (or signed out - the clock stays stopped)

        IsSimulationMode = enabled;

        if (enabled)
            _engine.Pause();   // from now the clock moves only by Step
        else
            _engine.Start();   // the real-time mode: the clock ticks by itself

        RunningChanged?.Invoke(this, EventArgs.Empty);
    }

    // Purpose:       Step 26 - one step: the clock moves exactly one tick (see ISimulationService).
    // Precondition:  receives nothing. On the UI thread.
    // Postcondition: returns nothing - in the simulation mode one tick passed (its frames are handled on the UI thread
    //                right after this call, and EventRecorded reports them); in the real-time mode nothing happened.
    public void Step()
    {
        if (!IsSimulationMode)
            return;   // the clock ticks by itself - a step makes no sense

        _engine.Tick();
    }

    // Purpose:       Sends a broadcast test message from a device (see ISimulationService).
    // Precondition:  receives device - a device of the open network (not null).
    // Postcondition: returns Success (at least one frame went out) or Failure with the reason.
    public OperationResult SendTestFrame(NetworkDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);   // null is not allowed

        // The device must be in the open network (a device from a closed project can't send anything)
        if (_applicationState.CurrentNetwork is not { } network || !network.ContainsDevice(device))
        {
            return OperationResult.Failure(OperationErrorType.InvalidState, "This device is not in the open network.");
        }

        // The ports that can send: they have a MAC address (an Ethernet port), are turned on, and have a cable
        var ports = device.Interfaces.Where(p => p.MacAddress is not null && p.IsEnabled && p.IsConnected).ToList();
        if (ports.Count == 0)
        {
            return OperationResult.Failure(OperationErrorType.InvalidState, $"{device.Name} has no connected port to send from.");
        }

        // One frame out of each such port: from that port's MAC address, to everyone, with a test message from this device.
        // ".Value" = the MacAddress inside the "MacAddress?" - not null here (checked in the Where above)
        foreach (var port in ports)
        {
            var frame = new EthernetFrame(port.MacAddress!.Value, MacAddress.Broadcast, new TestPayload(device.Name));
            _engine.Send(port, frame);
        }

        // Tell the user it went out (the receivers are reported as the frames arrive)
        ActivityReported?.Invoke(this, $"{device.Name} sent a test message to everyone");
        return OperationResult.Success();
    }

    // ----- A switch's MAC address table (step 18) -----

    // The simulation time - read from the engine
    public TimeSpan SimulationTime => _engine.SimulationTime;

    // Purpose:       Gives the lines of a switch's table that are still true (see ISimulationService).
    // Precondition:  receives networkSwitch - a switch (not null). On the UI thread (the table belongs to it).
    // Postcondition: returns the lines, sorted by port.
    public IReadOnlyList<MacTableEntry> GetMacTable(Switch networkSwitch)
    {
        ArgumentNullException.ThrowIfNull(networkSwitch);           // null is not allowed
        return networkSwitch.MacTable.GetEntries(_engine.SimulationTime);   // "now" = the simulation time
    }

    // Purpose:       Empties a switch's table (see ISimulationService).
    // Precondition:  receives networkSwitch - a switch (not null). On the UI thread.
    // Postcondition: returns nothing - the table is empty.
    public void ClearMacTable(Switch networkSwitch)
    {
        ArgumentNullException.ThrowIfNull(networkSwitch);
        networkSwitch.MacTable.Clear();
    }

    // ----- ARP (step 19) -----

    // Purpose:       A device looks for the MAC address of an IP address (see ISimulationService).
    // Precondition:  receives device - a device of the open network (not null); targetIp. On the UI thread.
    // Postcondition: returns Success (already known, or the question was sent) or Failure with the reason.
    public OperationResult FindMacAddress(NetworkDevice device, IPv4Address targetIp)
    {
        ArgumentNullException.ThrowIfNull(device);   // null is not allowed

        // The device must be in the open network (a device from a closed project can't send anything)
        if (_applicationState.CurrentNetwork is not { } network || !network.ContainsDevice(device))
        {
            return OperationResult.Failure(OperationErrorType.InvalidState, "This device is not in the open network.");
        }

        // Only a device that speaks IP has ARP. "is not IArpDevice arpDevice" = it is not - otherwise keep it as one
        if (device is not IArpDevice arpDevice)
        {
            return OperationResult.Failure(OperationErrorType.InvalidState, $"{device.Name} does not use IP addresses, so it has no ARP.");
        }

        // The ARP code decides: which port, about which address, already known or not.
        // It throws DomainException with a clear reason when it can't be done - turn that into a failure answer
        ArpRequestPlan plan;
        try
        {
            plan = arpDevice.Arp.Start(device.Interfaces, targetIp, _engine.SimulationTime);
        }
        catch (DomainException ex)
        {
            return OperationResult.Failure(OperationErrorType.ValidationError, ex.Message);
        }

        // Another network - the line starts by saying that the question is about the default gateway instead (the router
        // is the next step there). One line, because the status line shows only the last one. "? :" = if ... then ... else
        var gatewayNote = plan.ViaGateway ? $"{targetIp} is in another network, so the question is about the gateway. " : "";

        // Already in the ARP table - nothing is sent
        if (plan.Known is { } known)
        {
            ActivityReported?.Invoke(this, $"{gatewayNote}{device.Name} already knows from its ARP table: {known.IpAddress} is at {known.MacAddress}");
            return OperationResult.Success();
        }

        // Not known - send the question to everyone. The answer (if anybody has that address) arrives with the next ticks
        _engine.Send(plan.Port, plan.Request!);
        ActivityReported?.Invoke(this, $"{gatewayNote}{device.Name} asks everyone: who has {plan.AskedIp}?");
        return OperationResult.Success();
    }

    // Purpose:       Gives the lines of a device's ARP table that are still true (see ISimulationService).
    // Precondition:  receives device (not null). On the UI thread.
    // Postcondition: returns the lines, sorted by IP address.
    public IReadOnlyList<ArpCacheEntry> GetArpTable(IArpDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return device.Arp.Cache.GetEntries(_engine.SimulationTime);   // "now" = the simulation time
    }

    // Purpose:       Empties a device's ARP table (see ISimulationService).
    // Precondition:  receives device (not null). On the UI thread.
    // Postcondition: returns nothing - the table is empty.
    public void ClearArpTable(IArpDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.Arp.Cache.Clear();

        // Step 20: letters that waited for an ARP answer are forgotten too - nothing goes out later by surprise
        if (device is IIpDevice ipDevice)
            ipDevice.Ip.ClearWaiting();
    }

    // ----- Ping (step 20) -----

    // Purpose:       A device pings an IP address (see ISimulationService).
    // Precondition:  receives device - a device of the open network (not null); target. On the UI thread.
    // Postcondition: returns Success (the ping started) or Failure with the reason.
    public OperationResult StartPing(NetworkDevice device, IPv4Address target)
    {
        ArgumentNullException.ThrowIfNull(device);   // null is not allowed

        // The device must be in the open network (a device from a closed project can't send anything)
        if (_applicationState.CurrentNetwork is not { } network || !network.ContainsDevice(device))
        {
            return OperationResult.Failure(OperationErrorType.InvalidState, "This device is not in the open network.");
        }

        // Only a device that speaks IP can ping. "is not IIpDevice ipDevice" = it is not - otherwise keep it as one
        if (device is not IIpDevice ipDevice)
        {
            return OperationResult.Failure(OperationErrorType.InvalidState, $"{device.Name} does not use IP addresses, so it can't ping.");
        }

        // One ping at a time per device. "is { IsFinished: false }" = there is a ping, and it has not ended
        if (_pings.TryGetValue(device, out var running) && running is { IsFinished: false })
        {
            return OperationResult.Failure(OperationErrorType.InvalidState, $"{device.Name} is still pinging {running.TargetText} - wait for it to end.");
        }

        // A new ping, with its own identifier ("unchecked" = after 65,535 it starts again from 0 instead of failing)
        var session = new PingSession(device, ipDevice.Ip, target, unchecked(++_nextPingIdentifier));

        // It starts through the engine. It throws DomainException with a clear reason when it can't - turn that into a
        // failure answer (the old ping's lines stay on the screen then)
        try
        {
            session.Start(_engine, _engine.SimulationTime);
        }
        catch (DomainException ex)
        {
            return OperationResult.Failure(OperationErrorType.ValidationError, ex.Message);
        }

        _pings[device] = session;   // it replaces the device's previous ping
        ActivityReported?.Invoke(this, $"{device.Name} pings {target}");
        return OperationResult.Success();
    }

    // Purpose:       Gives the lines of a device's last ping (see ISimulationService).
    // Precondition:  receives device (not null). On the UI thread.
    // Postcondition: returns the lines, or an empty list.
    public IReadOnlyList<string> GetPingLines(NetworkDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);

        // "? :" = the device's ping's lines, or an empty list ("[]") when it has none
        return _pings.TryGetValue(device, out var session) ? session.Lines.ToList() : [];
    }

    // Purpose:       Is a ping of this device still running (see ISimulationService)?
    // Precondition:  receives device (not null).
    // Postcondition: returns true while its last ping has not ended.
    public bool IsPinging(NetworkDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return _pings.TryGetValue(device, out var session) && !session.IsFinished;
    }

    // ----- DHCP (step 23) -----

    // Purpose:       Sets a port to DHCP or back to Static (see ISimulationService).
    // Precondition:  receives device - a device of the open network (not null); port; useDhcp. On the UI thread.
    // Postcondition: returns success (the project is marked "unsaved") or failure + why.
    public OperationResult SetPortDhcp(NetworkDevice device, NetworkInterface port, bool useDhcp)
    {
        ArgumentNullException.ThrowIfNull(device);   // null is not allowed
        ArgumentNullException.ThrowIfNull(port);

        if (CheckDhcpPort(device, port) is { } failure)
            return failure;

        var endDevice = (EndDevice)device;   // CheckDhcpPort made sure it is one

        // Nothing changes - nothing to do (and nothing to save)
        if (endDevice.Dhcp.Uses(port) == useDhcp)
            return OperationResult.Success();

        if (useDhcp)
        {
            endDevice.Dhcp.Enable(port).Start(_engine.SimulationTime, _engine);   // ask right away
            ActivityReported?.Invoke(this, $"{device.Name} {port.ShortName} asks for an address (DHCP Discover)");
        }
        else
        {
            endDevice.Dhcp.Disable(port);   // the DHCP address is taken off - the user types one
        }

        _applicationState.MarkCurrentProjectDirty();   // which ports use DHCP is saved with the project
        return OperationResult.Success();
    }

    // Purpose:       Makes a DHCP port ask again now (see ISimulationService).
    // Precondition:  receives device; port. On the UI thread.
    // Postcondition: returns success or failure + why.
    public OperationResult RenewDhcp(NetworkDevice device, NetworkInterface port)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(port);

        if (CheckDhcpPort(device, port) is { } failure)
            return failure;

        if (((EndDevice)device).Dhcp.For(port) is not { } client)
            return OperationResult.Failure(OperationErrorType.InvalidState, $"{port.ShortName} is set to Static - choose DHCP first.");

        client.Start(_engine.SimulationTime, _engine);
        ActivityReported?.Invoke(this, $"{device.Name} {port.ShortName} asks for an address again (DHCP Discover)");
        return OperationResult.Success();
    }

    // Purpose:       Does a port get its address from DHCP (see ISimulationService)?
    // Precondition:  receives device; port.
    // Postcondition: returns true when it is set to DHCP.
    public bool UsesDhcp(NetworkDevice device, NetworkInterface port) =>
        device is EndDevice endDevice && endDevice.Dhcp.Uses(port);

    // Purpose:       Where a DHCP port is (see ISimulationService).
    // Precondition:  receives device; port.
    // Postcondition: returns the text, or null when the port is not set to DHCP.
    public string? GetDhcpStatus(NetworkDevice device, NetworkInterface port) =>
        device is EndDevice endDevice ? endDevice.Dhcp.For(port)?.Describe(_engine.SimulationTime) : null;

    // Purpose:       The running leases of a router's DHCP server (see ISimulationService).
    // Precondition:  receives router (not null). On the UI thread.
    // Postcondition: returns them, sorted by address.
    public IReadOnlyList<DhcpBinding> GetDhcpBindings(Router router)
    {
        ArgumentNullException.ThrowIfNull(router);
        return router.DhcpServer.GetBindings(_engine.SimulationTime);
    }

    // Purpose:       Checks that a port can use DHCP: the device is in the open network, it is a PC / laptop / server,
    //                and the port is one of its Ethernet ports.
    // Precondition:  receives device; port.
    // Postcondition: returns null when all is fine, otherwise the failure answer.
    private OperationResult? CheckDhcpPort(NetworkDevice device, NetworkInterface port)
    {
        if (_applicationState.CurrentNetwork is not { } network || !network.ContainsDevice(device))
            return OperationResult.Failure(OperationErrorType.InvalidState, "This device is not in the open network.");

        if (device is not EndDevice)
            return OperationResult.Failure(OperationErrorType.InvalidState, $"{device.Name} does not get addresses from DHCP - only PCs, laptops and servers do.");

        if (!ReferenceEquals(port.Device, device) || port.MacAddress is null)
            return OperationResult.Failure(OperationErrorType.ValidationError, $"{port.Name} is not an Ethernet port of {device.Name}.");

        return null;
    }

    // ----- DNS (step 24) -----

    // The last "Find address (DNS)" of each device - kept so the panel can show how it went. Not saved
    private readonly Dictionary<NetworkDevice, DnsLookup> _lookups = [];

    // Purpose:       A device pings a name (see ISimulationService).
    // Precondition:  receives device - a device of the open network (not null); name. On the UI thread.
    // Postcondition: returns success (the ping started) or failure + why.
    public OperationResult StartPingByName(NetworkDevice device, string name)
    {
        ArgumentNullException.ThrowIfNull(device);   // null is not allowed

        if (CheckDnsDevice(device, name, out var normalized) is { } failure)
            return failure;

        if (_pings.TryGetValue(device, out var running) && running is { IsFinished: false })
            return OperationResult.Failure(OperationErrorType.InvalidState, $"{device.Name} is still pinging {running.TargetText} - wait for it to end.");

        var endDevice = (EndDevice)device;   // CheckDnsDevice made sure it is one

        // 1. The DNS question (or the cache) - 2. a ping that waits for it
        var lookup = endDevice.Dns.BeginLookup(normalized, device.Interfaces, _engine.SimulationTime, _engine);
        var session = new PingSession(device, endDevice.Ip, lookup, unchecked(++_nextPingIdentifier));
        session.Start(_engine, _engine.SimulationTime);   // by name - never throws: a problem becomes a line

        _pings[device] = session;
        ActivityReported?.Invoke(this, lookup.FromCache
            ? $"{device.Name} pings {normalized} - {lookup.Address} is in its DNS cache"
            : $"{device.Name} asks its DNS server for {normalized}");
        return OperationResult.Success();
    }

    // Purpose:       Looks a name up only (see ISimulationService).
    // Precondition:  receives device; name. On the UI thread.
    // Postcondition: returns success (the lookup started) or failure + why.
    public OperationResult LookUpName(NetworkDevice device, string name)
    {
        ArgumentNullException.ThrowIfNull(device);

        if (CheckDnsDevice(device, name, out var normalized) is { } failure)
            return failure;

        var lookup = ((EndDevice)device).Dns.BeginLookup(normalized, device.Interfaces, _engine.SimulationTime, _engine);
        _lookups[device] = lookup;
        ActivityReported?.Invoke(this, lookup.FromCache
            ? $"{device.Name}: {normalized} is {lookup.Address} (from its DNS cache)"
            : $"{device.Name} asks its DNS server for {normalized}");
        return OperationResult.Success();
    }

    // Purpose:       How the device's last lookup went (see ISimulationService).
    // Precondition:  receives device.
    // Postcondition: returns the text, or null.
    public string? GetLookupStatus(NetworkDevice device) =>
        _lookups.TryGetValue(device, out var lookup) ? lookup.Describe() : null;

    // Purpose:       A device's DNS cache (see ISimulationService).
    // Precondition:  receives device.
    // Postcondition: returns the remembered answers, or an empty list.
    public IReadOnlyList<DnsCacheEntry> GetDnsCache(NetworkDevice device) =>
        device is EndDevice endDevice ? endDevice.Dns.GetCache(_engine.SimulationTime) : [];

    // Purpose:       Empties a device's DNS cache (see ISimulationService).
    // Precondition:  receives device.
    // Postcondition: returns nothing.
    public void ClearDnsCache(NetworkDevice device)
    {
        if (device is EndDevice endDevice)
            endDevice.Dns.ClearCache();
    }

    // Purpose:       Checks that a device may look a name up: in the open network, a PC / laptop / server, a valid name.
    // Precondition:  receives device; name; normalized - an "out" box for the checked name (lower case).
    // Postcondition: returns null when all is fine (normalized holds the name), otherwise the failure answer.
    private OperationResult? CheckDnsDevice(NetworkDevice device, string? name, out string normalized)
    {
        normalized = string.Empty;

        if (_applicationState.CurrentNetwork is not { } network || !network.ContainsDevice(device))
            return OperationResult.Failure(OperationErrorType.InvalidState, "This device is not in the open network.");

        if (device is not EndDevice)
            return OperationResult.Failure(OperationErrorType.InvalidState, $"{device.Name} does not look names up - only PCs, laptops and servers do.");

        if (!DnsName.TryNormalize(name, out normalized))
            return OperationResult.Failure(OperationErrorType.ValidationError, $"\"{name?.Trim()}\" is not a valid name - use letters, digits, \"-\" and dots, e.g. grades.school.");

        return null;
    }

    // ----- Web (step 25) -----

    // Purpose:       A device opens a web page (see ISimulationService).
    // Precondition:  receives device - a device of the open network (not null); address. On the UI thread.
    // Postcondition: returns success (it started) or failure + why.
    public OperationResult OpenWebPage(NetworkDevice device, string address)
    {
        ArgumentNullException.ThrowIfNull(device);   // null is not allowed

        if (_applicationState.CurrentNetwork is not { } network || !network.ContainsDevice(device))
            return OperationResult.Failure(OperationErrorType.InvalidState, "This device is not in the open network.");

        if (device is not EndDevice endDevice)
            return OperationResult.Failure(OperationErrorType.InvalidState, $"{device.Name} has no web browser - only PCs, laptops and servers do.");

        // "try" = the browser refuses a bad address, or a second page while one is opening, with a DomainException
        try
        {
            endDevice.Browser.Browse(address, device.Interfaces, _engine.SimulationTime, _engine);
        }
        catch (DomainException ex)
        {
            return OperationResult.Failure(OperationErrorType.ValidationError, ex.Message);
        }

        ActivityReported?.Invoke(this, $"{device.Name} opens {endDevice.Browser.Address}");
        return OperationResult.Success();
    }

    // Purpose:       The browser's lines (see ISimulationService).
    // Precondition:  receives device.
    // Postcondition: returns a copy of them, or an empty list.
    public IReadOnlyList<string> GetBrowserLines(NetworkDevice device) =>
        device is EndDevice endDevice ? endDevice.Browser.Lines.ToList() : [];

    // Purpose:       The last page's text (see ISimulationService).
    // Precondition:  receives device.
    // Postcondition: returns it, or null.
    public string? GetBrowserPage(NetworkDevice device) =>
        device is EndDevice endDevice ? endDevice.Browser.PageText : null;

    // Purpose:       Is a page still opening (see ISimulationService)?
    // Precondition:  receives device.
    // Postcondition: returns true while it is.
    public bool IsBrowsing(NetworkDevice device) => device is EndDevice { Browser.IsBusy: true };

    // Purpose:       The device's TCP connections (see ISimulationService).
    // Precondition:  receives device.
    // Postcondition: returns them, or an empty list.
    public IReadOnlyList<TcpConnection> GetTcpConnections(NetworkDevice device) =>
        device is IIpDevice ipDevice ? ipDevice.Ip.Tcp.Connections : [];

    // Purpose:       Stops listening (called by the DI scope on sign-out).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - no more events from the engine or the state reach this service.
    public void Dispose()
    {
        _disposed = true;                   // step 26
        _engine.FrameSent -= OnFrameSent;   // step 26
        _engine.FrameAccepted -= OnFrameAccepted;
        _engine.FrameDropped -= OnFrameDropped;
        _engine.Ticked -= OnTicked;   // step 20
        CancelAllPings();             // step 20: no ping goes on listening after sign-out
        _applicationState.CurrentNetworkChanged -= OnCurrentNetworkChanged;
    }

    // Purpose:       A device took a frame - report it in one line.
    // Precondition:  receives sender (the engine, not used); e - where and what. On the UI thread.
    // Postcondition: returns nothing - ActivityReported was raised, e.g. "PC2 received: Test message from PC1".
    private void OnFrameAccepted(object? sender, SimulationEventArgs e)
    {
        ActivityReported?.Invoke(this, $"{e.Device.Name} received: {e.Frame.Payload.Describe()}");
        Record(SimulationEventType.Received, e);   // step 26
    }

    // Purpose:       A frame was dropped - report it, with the reason.
    // Precondition:  receives sender (not used); e - where, what, and why. On the UI thread.
    // Postcondition: returns nothing - ActivityReported was raised, e.g. "PC3 dropped a frame: not addressed to this device".
    private void OnFrameDropped(object? sender, SimulationEventArgs e)
    {
        ActivityReported?.Invoke(this, $"{e.Device.Name} dropped a frame: {e.Reason}");
        Record(SimulationEventType.Dropped, e);   // step 26
    }

    // Purpose:       Step 26 - a frame went out onto a cable.
    // Precondition:  receives sender (not used); e - where and what. On the UI thread.
    // Postcondition: returns nothing - in the simulation mode EventRecorded was raised (with the cable it is on).
    private void OnFrameSent(object? sender, SimulationEventArgs e) => Record(SimulationEventType.Sent, e);

    // Purpose:       Step 26 - turns one event of the engine into a line of the event table - in the simulation mode only.
    // Precondition:  receives type - what happened; e - the engine's details. On the UI thread.
    // Postcondition: returns nothing - EventRecorded was raised in the simulation mode (nothing in the real-time mode,
    //                where thousands of frames pass every minute and nobody reads them).
    private void Record(SimulationEventType type, SimulationEventArgs e)
    {
        if (!IsSimulationMode || EventRecorded is null)
            return;

        // Sent: the cable the frame is on now - the screen moves an envelope along it
        var cable = type == SimulationEventType.Sent ? e.Port.Connection?.Id : null;

        EventRecorded.Invoke(this, new SimulationEventRecord(
            _engine.SimulationTime, type, e.Device, e.Port, cable, PacketKinds.Of(e.Frame), e.Frame, e.Frame.Payload.Describe(), e.Reason));
    }

    // Purpose:       Another project was opened (or the open one closed) - the frames on the cables, and the pings, belong
    //                to the old network.
    // Precondition:  receives sender, e - the event's values (not used).
    // Postcondition: returns nothing - the cables are empty; every ping was stopped and forgotten (step 20); the DHCP
    //                ports of the new network asked for addresses (step 23).
    private void OnCurrentNetworkChanged(object? sender, EventArgs e)
    {
        _engine.Clear();
        CancelAllPings();
        _lookups.Clear();   // step 24: the lookups of the old network mean nothing now

        // Step 23: the PCs of the newly opened network whose ports use DHCP ask for their addresses - like computers
        // that were just turned on (the addresses they had are not kept as settings)
        if (_applicationState.CurrentNetwork is { } network)
        {
            foreach (var endDevice in network.Devices.OfType<EndDevice>())
                endDevice.Dhcp.StartAll(_engine.SimulationTime, _engine);
        }
    }

    // Purpose:       Step 20 - one tick of the clock: every running ping checks its timeout or sends its next attempt.
    //                Step 23: and every DHCP client of the open network gets the tick too.
    // Precondition:  receives sender (the engine, not used); now - the simulation time of the tick. On the UI thread.
    // Postcondition: returns nothing. A ping of a device that was deleted from the network meanwhile was stopped and
    //                forgotten.
    private void OnTicked(object? sender, TimeSpan now)
    {
        var network = _applicationState.CurrentNetwork;

        // A copy of the list ("ToList") - the dictionary may change inside the loop
        foreach (var (device, session) in _pings.ToList())
        {
            // The device is gone - its ping can't go on
            if (network is null || !network.ContainsDevice(device))
            {
                session.Cancel();
                _pings.Remove(device);
                continue;
            }

            session.OnTick(now);
        }

        // Step 23: every DHCP client asks again / extends its lease / gives back an ended one when it is time
        if (network is not null)
        {
            foreach (var endDevice in network.Devices.OfType<EndDevice>())
                endDevice.Dhcp.OnTick(now, _engine);

            // Step 24: and every DNS question that waited too long fails
            foreach (var endDevice in network.Devices.OfType<EndDevice>())
                endDevice.Dns.OnTick(now);

            // Step 25: every TCP connection sends again what was not acknowledged (or gives up), and every browser goes
            // on once its DNS answer came
            foreach (var endDevice in network.Devices.OfType<EndDevice>())
            {
                endDevice.Ip.Tcp.OnTick(now, _engine);
                endDevice.Browser.OnTick(now, _engine);
            }

            // Step 25.2: every router's routing protocols send their tables when it is time
            foreach (var router in network.Devices.OfType<Router>())
                router.OnTick(now, _engine);
        }
    }

    // Purpose:       Step 20 - stops every ping and forgets them all.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - no ping listens to any device any more; the list is empty.
    private void CancelAllPings()
    {
        foreach (var session in _pings.Values)
            session.Cancel();

        _pings.Clear();
    }
}
