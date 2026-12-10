using System;                      // EventHandler, EventArgs, ArgumentNullException, IDisposable
using System.Collections.Generic;  // IReadOnlyList (step 18)
using System.Linq;                 // Where - keep only the ports that can send
using NetSim.Application.Common;   // OperationResult, OperationErrorType
using NetSim.Application.State;    // IApplicationState - the open network
using NetSim.Core.Devices;         // NetworkDevice
using NetSim.Core.Networking;      // MacAddress
using NetSim.Core.Simulation;      // SimulationEngine, EthernetFrame, TestPayload, SimulationEventArgs, MacTableEntry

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
        _engine.FrameAccepted += OnFrameAccepted;                          // a device took a frame
        _engine.FrameDropped += OnFrameDropped;                            // a frame was dropped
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

    // Purpose:       Stops listening (called by the DI scope on sign-out).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - no more events from the engine or the state reach this service.
    public void Dispose()
    {
        _engine.FrameAccepted -= OnFrameAccepted;
        _engine.FrameDropped -= OnFrameDropped;
        _applicationState.CurrentNetworkChanged -= OnCurrentNetworkChanged;
    }

    // Purpose:       A device took a frame - report it in one line.
    // Precondition:  receives sender (the engine, not used); e - where and what. On the UI thread.
    // Postcondition: returns nothing - ActivityReported was raised, e.g. "PC2 received: Test message from PC1".
    private void OnFrameAccepted(object? sender, SimulationEventArgs e) =>
        ActivityReported?.Invoke(this, $"{e.Device.Name} received: {e.Frame.Payload.Describe()}");

    // Purpose:       A frame was dropped - report it, with the reason.
    // Precondition:  receives sender (not used); e - where, what, and why. On the UI thread.
    // Postcondition: returns nothing - ActivityReported was raised, e.g. "PC3 dropped a frame: not addressed to this device".
    private void OnFrameDropped(object? sender, SimulationEventArgs e) =>
        ActivityReported?.Invoke(this, $"{e.Device.Name} dropped a frame: {e.Reason}");

    // Purpose:       Another project was opened (or the open one closed) - the frames on the cables belong to the old network.
    // Precondition:  receives sender, e - the event's values (not used).
    // Postcondition: returns nothing - the cables are empty.
    private void OnCurrentNetworkChanged(object? sender, EventArgs e) => _engine.Clear();
}
