using System;                                 // TimeSpan, EventArgs
using System.Collections.Generic;             // List - every line, also the hidden ones
using System.Collections.ObjectModel;         // ObservableCollection - a list that tells the screen when it changes
using System.ComponentModel;                  // PropertyChangedEventArgs - "a filter box was ticked"
using System.Linq;                            // Select, FirstOrDefault
using Avalonia.Threading;                     // DispatcherTimer - the Auto button's timer, on the UI thread
using CommunityToolkit.Mvvm.ComponentModel;   // [ObservableProperty]
using CommunityToolkit.Mvvm.Input;            // [RelayCommand]
using NetSim.Application.Services;            // SimulationEventRecord, SimulationEventType
using NetSim.Core.Simulation;                 // PacketKind, PacketKinds

namespace NetSim.UI.ViewModels;   // the "address" of this file: the ViewModels part of the UI layer

// Step 26: the second part of the workspace view model ("partial" = the same class, written in two files) - the
// simulation mode. In it the clock stands still; every press of Step moves it ONE tick, and the canvas shows every
// frame as an envelope moving along its cable. The event table on the right lists every frame that was sent, received
// or dropped, and the filter boxes choose which kinds of messages are shown.
public partial class NetworkWorkspaceViewModel
{
    // The most lines the event table keeps - after that the oldest line goes
    public const int MaxEventRows = 500;

    // How often the Auto button presses Step by itself
    public static readonly TimeSpan AutoStepInterval = TimeSpan.FromMilliseconds(1200);

    // Every line since the table was cleared, also the hidden ones (so ticking a filter box back shows them again)
    private readonly List<SimulationEventRow> _allEventRows = [];

    // Presses Step by itself while Auto is on (built on first use)
    private DispatcherTimer? _autoStepTimer;

    // The lines the table shows now - only the kinds whose box is ticked, the newest on top
    public ObservableCollection<SimulationEventRow> EventRows { get; } = [];

    // One filter box per kind of message ("Select" = one box for every kind). All are ticked at the start
    public IReadOnlyList<PacketKindFilter> EventFilters { get; } =
        PacketKinds.All.Select(kind => new PacketKindFilter(kind, isShown: true)).ToList();

    // Is the simulation mode on? (asked from the service - it is the one that keeps the clock)
    public bool IsSimulationMode => _simulation.IsSimulationMode;

    // Is the Auto button pressed?
    [ObservableProperty]
    private bool _isAutoStepping;

    // The line selected in the table - its device is selected on the canvas, and (step 27) the packet inspector opens it.
    // [NotifyPropertyChangedFor] = when it changes, the screen is also told that HasInspectedEvent changed
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInspectedEvent))]
    private SimulationEventRow? _selectedEventRow;

    // Step 27: is a line open in the packet inspector? (the inspector is seen only then)
    public bool HasInspectedEvent => SelectedEventRow is not null;

    // How many ticks were stepped since the mode was turned on - shown next to the Step button
    [ObservableProperty]
    private int _stepCount;

    // Purpose:       Connects the simulation part (called once, from the constructor).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the events and the filter boxes are listened to.
    private void AttachSimulationMode()
    {
        _simulation.EventRecorded += OnSimulationEventRecorded;
        foreach (var filter in EventFilters)
            filter.PropertyChanged += OnEventFilterChanged;
    }

    // Purpose:       Disconnects the simulation part (the screen is left).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - nothing is listened to; the Auto timer stopped; the simulation mode is off, so
    //                the clock runs on in real time (the other screens expect it to).
    private void DetachSimulationMode()
    {
        _simulation.EventRecorded -= OnSimulationEventRecorded;
        foreach (var filter in EventFilters)
            filter.PropertyChanged -= OnEventFilterChanged;

        StopAutoStepping();
        if (_simulation.IsSimulationMode)
            _simulation.SetSimulationMode(false);
    }

    // Purpose:       Step 26 - the toolbar's Simulation button: turns the simulation mode on or off.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - on: the clock stands still and the table is empty; off: the clock runs in real
    //                time again, Auto stopped and no envelope is left on the canvas.
    [RelayCommand]
    private void ToggleSimulationMode()
    {
        var turnOn = !_simulation.IsSimulationMode;

        if (turnOn)
        {
            ClearEventLog();   // a fresh table for a fresh start
        }
        else
        {
            StopAutoStepping();
            Canvas.ClearEnvelopes();
        }

        _simulation.SetSimulationMode(turnOn);   // RunningChanged then refreshes the buttons
        OnPropertyChanged(nameof(IsSimulationMode));
    }

    // Purpose:       Step 26 - the Step button: the clock moves ONE tick.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the envelopes of the last step are gone; every frame that was on a cable has
    //                arrived (its events come right after, and new envelopes start for the answers).
    [RelayCommand]
    private void Step()
    {
        if (!_simulation.IsSimulationMode)
            return;   // only in the simulation mode

        Canvas.ClearEnvelopes();   // FIRST - the frames of the last step arrive now
        _simulation.Step();
        StepCount++;
    }

    // Purpose:       Step 26 - the Auto button: presses Step by itself every AutoStepInterval, or stops.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the timer runs (IsAutoStepping true) or stopped (false).
    [RelayCommand]
    private void ToggleAutoStep()
    {
        if (IsAutoStepping)
        {
            StopAutoStepping();
            return;
        }

        if (_autoStepTimer is null)
        {
            _autoStepTimer = new DispatcherTimer { Interval = AutoStepInterval };
            _autoStepTimer.Tick += OnAutoStepTick;   // "+=" = on every tick, run OnAutoStepTick
        }

        _autoStepTimer.Start();
        IsAutoStepping = true;
        Step();   // the first step at once - no waiting for the timer
    }

    // Purpose:       Step 26 - the Clear button: empties the event table.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - no line is left (the frames on the cables are not touched).
    [RelayCommand]
    private void ClearEventLog()
    {
        _allEventRows.Clear();
        EventRows.Clear();
        SelectedEventRow = null;
        StepCount = 0;
    }

    // Purpose:       The clock was started, paused, or the mode changed: the toolbar reads its buttons again.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - Play / Pause and the simulation-mode buttons show the service's state.
    private void RefreshSimulationButtons()
    {
        OnPropertyChanged(nameof(IsSimulationRunning));
        OnPropertyChanged(nameof(IsSimulationMode));
    }

    // Purpose:       One tick of the Auto timer.
    // Precondition:  receives sender, e - not used.
    // Postcondition: returns nothing - one Step was done.
    private void OnAutoStepTick(object? sender, EventArgs e) => Step();

    // Purpose:       Stops the Auto button.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the timer stopped; IsAutoStepping is false.
    private void StopAutoStepping()
    {
        _autoStepTimer?.Stop();   // "?." = only when it was ever built
        IsAutoStepping = false;
    }

    // Purpose:       Step 26 - a frame was sent, received or dropped in the simulation mode.
    // Precondition:  receives sender (not used); record - what happened. On the UI thread (the engine hands its work
    //                there; Step is pressed there).
    // Postcondition: returns nothing - a line was added (shown when its kind's box is ticked); a sent frame of a shown
    //                kind got an envelope, a dropped one a red mark.
    private void OnSimulationEventRecorded(object? sender, SimulationEventRecord record)
    {
        var row = new SimulationEventRow(record);
        _allEventRows.Add(row);

        // Too many lines? The oldest goes (from both lists)
        if (_allEventRows.Count > MaxEventRows)
        {
            var oldest = _allEventRows[0];
            _allEventRows.RemoveAt(0);
            EventRows.Remove(oldest);
        }

        if (!IsShown(record.Kind))
            return;   // its box is not ticked - kept in the list, but not shown or drawn

        EventRows.Insert(0, row);   // the newest line on top - seen without scrolling

        // The canvas: an envelope on the cable, or a red mark on the device
        if (record.Type == SimulationEventType.Sent && record.ConnectionId is { } cableId)
            Canvas.AddEnvelope(cableId, record.Device.Id, record.Kind);
        else if (record.Type == SimulationEventType.Dropped)
            Canvas.AddDropMark(record.Device.Id);
    }

    // Purpose:       A filter box was ticked or cleared: shows the table again with only the ticked kinds.
    // Precondition:  receives sender (the box), e - which property changed.
    // Postcondition: returns nothing - EventRows holds exactly the lines whose kind is ticked, the newest on top.
    private void OnEventFilterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PacketKindFilter.IsShown))
            return;

        EventRows.Clear();
        foreach (var row in _allEventRows)
        {
            if (IsShown(row.Record.Kind))   // each goes on top - so the newest ends up first
                EventRows.Insert(0, row);
        }
    }

    // Purpose:       Is this kind's filter box ticked?
    // Precondition:  receives kind.
    // Postcondition: returns true when it is ticked (true also for a kind with no box).
    private bool IsShown(PacketKind kind) =>
        EventFilters.FirstOrDefault(filter => filter.Kind == kind)?.IsShown ?? true;

    // Purpose:       A line of the table was clicked: selects its device on the canvas.
    // Precondition:  receives value - the selected line (null = none).
    // Postcondition: returns nothing - the device of that line is the selected one on the canvas.
    // CommunityToolkit calls this method by itself whenever SelectedEventRow changes
    partial void OnSelectedEventRowChanged(SimulationEventRow? value)
    {
        if (value is not null)
            Canvas.SelectDevice(value.Record.Device.Id);
    }

    // Purpose:       Step 27 - the X button of the packet inspector: closes it.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - no line is selected, so the inspector is hidden (the device stays selected).
    [RelayCommand]
    private void CloseInspector() => SelectedEventRow = null;
}
