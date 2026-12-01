using System;                          // brings in ArgumentNullException and ArgumentException
using System.Linq;                     // brings in ToDictionary - turn a list into an "id -> value" dictionary
using NetSim.Application.Canvas;       // brings in ICanvasItemsState, CanvasItem, CanvasPoint - the canvas positions
using NetSim.Application.Common;       // brings in OperationResult and OperationErrorType - success / failure answers
using NetSim.Application.State;        // brings in IApplicationState - the open network and project
using NetSim.Core.Common;              // brings in EntityId - a device's unique id
using NetSim.Core.Common.Exceptions;   // brings in DomainException - the error Core throws when a rule is broken
using NetSim.Core.Persistence;         // brings in NetworkSnapshotWriter, NetworkSnapshotReader, NetworkJson (steps 13.3-13.5)

namespace NetSim.Application.Services;   // the "address" of this file: the Services part of the Application layer

// Joins the three pieces of a save (step 13): the open network (IApplicationState), where each device is drawn
// (ICanvasItemsState), and Core's snapshot classes that turn a network into JSON text and back.
// "sealed" = no other class can inherit from this one
public sealed class NetworkSnapshotService : INetworkSnapshotService
{
    private readonly IApplicationState _applicationState;   // the open network and project
    private readonly ICanvasItemsState _canvasItems;        // where every device is drawn on the canvas

    // Purpose:       Builds the service.
    // Precondition:  receives applicationState and canvasItems (not null) - given by the DI container.
    // Postcondition: returns nothing (a constructor) - the service keeps both, to use in its methods.
    public NetworkSnapshotService(IApplicationState applicationState, ICanvasItemsState canvasItems)
    {
        // null is not allowed - stop right away with a clear error
        ArgumentNullException.ThrowIfNull(applicationState);
        ArgumentNullException.ThrowIfNull(canvasItems);

        _applicationState = applicationState;   // keep the open-network state
        _canvasItems = canvasItems;             // keep the canvas positions
    }

    // Purpose:       Saves the open network as JSON text (see INetworkSnapshotService).
    // Precondition:  receives nothing.
    // Postcondition: returns success + the JSON text, or failure (InvalidState) when no project is open.
    public OperationResult<string> SaveCurrentNetworkToJson()
    {
        // No open network - nothing to save. "is not { } network" = it is null; otherwise keep it in "network"
        if (_applicationState.CurrentNetwork is not { } network)
        {
            return OperationResult<string>.Failure(OperationErrorType.InvalidState, "No project is open, so there is nothing to save.");
        }

        // Every device's place on the canvas: device id -> (X, Y) of its top-left corner.
        // "ToDictionary(key, value)" = build a dictionary from the list, one entry per canvas item
        var positions = _canvasItems.Items.ToDictionary(
            item => item.Id,                                 // the key: the device's id (the same id as in the network)
            item => (item.Position.X, item.Position.Y));     // the value: its place

        // network -> snapshot (step 13.3; every device writes its own settings) -> JSON text (step 13.5)
        var snapshot = NetworkSnapshotWriter.ToSnapshot(network, positions);
        var json = NetworkJson.ToJson(snapshot);

        // Hand the text back
        return OperationResult<string>.Success(json);
    }

    // Purpose:       Replaces the open network with the one in the JSON text (see INetworkSnapshotService).
    // Precondition:  receives json - the text (may be anything).
    // Postcondition: returns success (the new network is open and drawn), or failure + why (then nothing changed).
    public OperationResult LoadNetworkFromJson(string json)
    {
        // Loading needs an open project - the network belongs to it
        if (_applicationState.CurrentProject is null)
        {
            return OperationResult.Failure(OperationErrorType.InvalidState, "Open a project before loading a network into it.");
        }

        // The snapshot and the network are built here, ASIDE - the open network is not touched yet
        NetworkSnapshot snapshot;
        Core.Topology.Network network;

        // "try" = run this; if it throws one of the errors below, the matching "catch" runs instead of crashing
        try
        {
            snapshot = NetworkJson.FromJson(json);                  // text -> snapshot (step 13.5)
            network = NetworkSnapshotReader.FromSnapshot(snapshot); // snapshot -> real network, every rule checked (step 13.4)
        }
        catch (DomainException ex)
        {
            // The text is damaged, or it breaks a rule (bad address, unknown port, two cables on one port...)
            return OperationResult.Failure(OperationErrorType.ValidationError, ex.Message);
        }
        catch (ArgumentException ex)
        {
            // An unknown device kind (a number that is not in DeviceType) - the factory throws ArgumentOutOfRangeException,
            // which is a kind of ArgumentException
            return OperationResult.Failure(OperationErrorType.ValidationError, $"The saved network is not valid: {ex.Message}");
        }

        // From here on nothing can fail - the whole network was built. Make it the open one.
        // The canvas, the selection and the properties panel clear themselves when the open network changes
        _applicationState.SetCurrentNetwork(network);

        // Draw every device in its saved place
        // "?? []" = when the JSON had "devices": null, use an empty list (the reader did the same) instead of crashing
        foreach (var deviceSnapshot in snapshot.Devices ?? [])
        {
            // The real device (its name was cleaned by the reader, so take the name from the device, not from the text)
            var device = network.GetDevice(EntityId.FromValue(deviceSnapshot.Id))!;

            // The canvas item: same id as the device, its name under the icon, its saved top-left corner, the usual size
            _canvasItems.AddItem(new CanvasItem(
                device.Id,
                device.Name,
                new CanvasPoint(deviceSnapshot.X, deviceSnapshot.Y),
                CanvasItem.DefaultDeviceSize,
                device.DeviceType));
        }

        // What is on the screen now is exactly what was saved - nothing is "unsaved"
        _applicationState.MarkCurrentProjectClean();

        // Done
        return OperationResult.Success();
    }
}