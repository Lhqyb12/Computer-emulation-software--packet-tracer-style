using System;                          // TimeSpan, EventArgs
using System.Collections.Generic;      // List, IReadOnlyList
using System.Diagnostics;              // Stopwatch - a precise clock for the animation
using System.Linq;                     // FirstOrDefault
using Avalonia.Threading;              // DispatcherTimer - a timer whose Tick runs on the UI thread
using NetSim.Application.Canvas;       // CanvasEnvelopeView, CanvasEnvelopeGeometry, CanvasPoint
using NetSim.Core.Common;              // EntityId
using NetSim.Core.Simulation;          // PacketKind

namespace NetSim.UI.ViewModels;   // the "address" of this file: the ViewModels part of the UI layer

// Step 26: the second part of the canvas view model ("partial" = the same class, written in two files) - the envelopes
// of the simulation mode. Every frame that is put on a cable becomes an envelope that moves from the sending device to
// the device at the other end (it takes EnvelopeTravelTime), and then waits there until the next step. A device that
// dropped a frame gets a red mark for one step.
public sealed partial class NetworkCanvasViewModel
{
    // How long an envelope takes to cross its cable on the screen
    public static readonly TimeSpan EnvelopeTravelTime = TimeSpan.FromMilliseconds(700);

    // The most envelopes on the canvas at once - a flood of frames must not make the drawing slow
    public const int MaxEnvelopes = 300;

    // One envelope: on which cable, from which device, what kind, and when it left (on the animation clock).
    // "sealed record" = a small class that only holds values
    private sealed record Envelope(EntityId CableId, EntityId FromDeviceId, PacketKind Kind, TimeSpan StartedAt);

    // The envelopes on the canvas now
    private readonly List<Envelope> _envelopes = [];

    // The devices that dropped a frame in this step (a red mark is drawn on each)
    private readonly List<EntityId> _dropMarks = [];

    // The animation clock - "StartNew" = it starts counting at once
    private readonly Stopwatch _animationClock = Stopwatch.StartNew();

    // Draws the canvas again about 30 times a second while an envelope is still moving (built on first use)
    private DispatcherTimer? _animationTimer;

    // Purpose:       Step 26 - a frame was put on a cable: an envelope starts moving along it.
    // Precondition:  receives cableId - the cable; fromDeviceId - the device that sent it; kind - what kind of message.
    // Postcondition: returns nothing - the envelope moves from that device to the other end (nothing is added when the
    //                canvas already has MaxEnvelopes); the animation runs.
    public void AddEnvelope(EntityId cableId, EntityId fromDeviceId, PacketKind kind)
    {
        if (_envelopes.Count >= MaxEnvelopes)
            return;   // full - this one is not drawn (it is still in the event table)

        _envelopes.Add(new Envelope(cableId, fromDeviceId, kind, _animationClock.Elapsed));
        StartAnimation();
    }

    // Purpose:       Step 26 - a device dropped a frame: a red mark on it until the next step.
    // Precondition:  receives deviceId.
    // Postcondition: returns nothing - the mark is drawn (once per device).
    public void AddDropMark(EntityId deviceId)
    {
        if (!_dropMarks.Contains(deviceId))
            _dropMarks.Add(deviceId);
        Redraw();
    }

    // Purpose:       Step 26 - takes every envelope and mark off the canvas (a new step begins, or the mode ended).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - nothing of the simulation mode is drawn; the animation stopped.
    public void ClearEnvelopes()
    {
        _envelopes.Clear();
        _dropMarks.Clear();
        _animationTimer?.Stop();   // "?." = only when it was ever built
        Redraw();
    }

    // Purpose:       Step 26 - selects one device on the canvas (a click on a line of the event table).
    // Precondition:  receives deviceId.
    // Postcondition: returns nothing - exactly that device is selected (nothing changes when it is not on the canvas).
    public void SelectDevice(EntityId deviceId)
    {
        if (_itemsState.GetItem(deviceId) is null)
            return;   // deleted meanwhile

        _selectionState.Replace([deviceId]);
    }

    // Step 26: the envelopes as the control draws them - each one at its place NOW. Worked out on every read, so they
    // follow the devices when they are moved. An envelope whose cable or devices are gone is skipped
    public IReadOnlyList<CanvasEnvelopeView> Envelopes
    {
        get
        {
            var network = _applicationState.CurrentNetwork;
            if (network is null || _envelopes.Count == 0)
                return [];

            var now = _animationClock.Elapsed;
            var views = new List<CanvasEnvelopeView>();

            foreach (var envelope in _envelopes)
            {
                // The cable, and the device at its OTHER end
                var cable = network.Connections.FirstOrDefault(c => c.Id == envelope.CableId);
                if (cable is null)
                    continue;   // unplugged meanwhile

                var toId = cable.EndpointA.Device.Id == envelope.FromDeviceId ? cable.EndpointB.Device.Id : cable.EndpointA.Device.Id;
                var from = _itemsState.GetItem(envelope.FromDeviceId);
                var to = _itemsState.GetItem(toId);
                if (from is null || to is null)
                    continue;   // a device is not on the canvas

                // How much of the way it went: the time since it left, out of the travel time
                var progress = (now - envelope.StartedAt) / EnvelopeTravelTime;
                views.Add(new CanvasEnvelopeView(CanvasEnvelopeGeometry.PointAlong(from.Center, to.Center, progress), envelope.Kind));
            }

            return views;
        }
    }

    // Step 26: where the red "dropped" marks are drawn - the top-right corner of each device's box
    public IReadOnlyList<CanvasPoint> DropMarks
    {
        get
        {
            var points = new List<CanvasPoint>();
            foreach (var deviceId in _dropMarks)
            {
                if (_itemsState.GetItem(deviceId) is { } item)
                    points.Add(new CanvasPoint(item.Position.X + item.Size.Width - 6, item.Position.Y + 6));
            }
            return points;
        }
    }

    // Purpose:       Starts the animation timer (when it is not running already).
    // Precondition:  receives nothing. On the UI thread.
    // Postcondition: returns nothing - the canvas is drawn again every ~33 ms until every envelope has arrived.
    private void StartAnimation()
    {
        // Build it only the first time; "+=" = on every tick, run OnAnimationTick
        if (_animationTimer is null)
        {
            _animationTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _animationTimer.Tick += OnAnimationTick;
        }

        _animationTimer.Start();
        Redraw();
    }

    // Purpose:       One tick of the animation timer.
    // Precondition:  receives sender, e - not used.
    // Postcondition: returns nothing - the canvas was drawn again; the timer stopped when no envelope is still moving.
    private void OnAnimationTick(object? sender, EventArgs e)
    {
        Redraw();

        // Has every envelope arrived? Then there is nothing more to move (they wait at their end until the next step)
        var now = _animationClock.Elapsed;
        if (_envelopes.TrueForAll(envelope => now - envelope.StartedAt >= EnvelopeTravelTime))
            _animationTimer?.Stop();
    }

    // Purpose:       Stops the animation for good (Detach - the screen is left).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the timer is stopped and no longer calls this view model.
    private void StopAnimation()
    {
        if (_animationTimer is null)
            return;

        _animationTimer.Stop();
        _animationTimer.Tick -= OnAnimationTick;
        _animationTimer = null;
    }
}
