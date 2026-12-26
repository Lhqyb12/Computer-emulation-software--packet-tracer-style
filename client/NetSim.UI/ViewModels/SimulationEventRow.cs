using System.Globalization;                    // CultureInfo - the same number format on every computer
using Avalonia.Media;                         // IBrush - the color of the kind
using CommunityToolkit.Mvvm.ComponentModel;   // ObservableObject, [ObservableProperty]
using NetSim.Application.Services;            // SimulationEventRecord, SimulationEventType
using NetSim.Core.Simulation;                 // PacketKind, PacketKinds
using NetSim.UI.Controls;                     // NetworkCanvasControl.EnvelopeBrush - the same color as the envelope

namespace NetSim.UI.ViewModels;   // the "address" of this file: the ViewModels part of the UI layer

// Step 26: ONE line of the event table of the simulation mode, ready to show.
// "sealed class" = no other class can be built on this one
public sealed class SimulationEventRow
{
    // Purpose:       Builds a line from an event.
    // Precondition:  receives record - the event (not null).
    // Postcondition: returns nothing (a constructor) - every text is ready.
    public SimulationEventRow(SimulationEventRecord record)
    {
        Record = record;
        TimeText = record.Time.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);   // e.g. "12.4"
        DeviceName = record.Device.Name;

        // "switch" = the word for each type of event
        TypeText = record.Type switch
        {
            SimulationEventType.Sent => "Sent",
            SimulationEventType.Received => "Received",
            _ => "Dropped",
        };

        KindText = record.Kind.Label();
        KindBrush = NetworkCanvasControl.EnvelopeBrush(record.Kind);

        // The details: the message itself, the port, and (dropped) why
        Details = record.Type == SimulationEventType.Dropped
            ? $"{record.Summary} - {record.Reason} ({record.Port.ShortName})"
            : $"{record.Summary} ({record.Port.ShortName})";
    }

    public SimulationEventRecord Record { get; }   // the event itself (which device - to select it on the canvas)
    public string TimeText { get; }                // when, in simulation seconds
    public string DeviceName { get; }              // where
    public string TypeText { get; }                // Sent / Received / Dropped
    public string KindText { get; }                // ARP, ICMP, TCP...
    public IBrush KindBrush { get; }               // the kind's color - the same as its envelope
    public string Details { get; }                 // what the message is, and why it was dropped

    // true for a dropped frame - the line is shown in red
    public bool IsDropped => Record.Type == SimulationEventType.Dropped;
}

// Step 26: one filter box of the event table - "show this kind of message?".
// ": ObservableObject" = it can tell the screen that IsShown changed. "partial" = CommunityToolkit writes the rest
public sealed partial class PacketKindFilter : ObservableObject
{
    // Purpose:       Builds a box.
    // Precondition:  receives kind; isShown - ticked at the start?
    // Postcondition: returns nothing (a constructor).
    public PacketKindFilter(PacketKind kind, bool isShown)
    {
        Kind = kind;
        _isShown = isShown;
    }

    public PacketKind Kind { get; }                                        // which kind
    public string Label => Kind.Label();                                   // its name next to the box
    public IBrush Brush => NetworkCanvasControl.EnvelopeBrush(Kind);       // its color

    // Is the box ticked? [ObservableProperty] = CommunityToolkit writes "IsShown", which tells the screen when it changes
    [ObservableProperty]
    private bool _isShown;
}
