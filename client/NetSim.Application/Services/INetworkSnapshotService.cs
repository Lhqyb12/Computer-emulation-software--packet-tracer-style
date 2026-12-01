using NetSim.Application.Common;   // brings in OperationResult - a "success / failure + why" answer

namespace NetSim.Application.Services;   // the "address" of this file: the Services part of the Application layer

// Saving and loading the open network as JSON text (step 13) - the network itself AND where each device sits on the canvas.
// In step 13 the text stays in memory; in step 15 the same text is sent to the server and stored in the database.
// "interface" = a list of WHAT the class can do, without HOW (NetworkSnapshotService does the work)
public interface INetworkSnapshotService
{
    // Purpose:       Saves the open network as JSON text.
    // Precondition:  receives nothing. A project should be open.
    // Postcondition: returns an OperationResult<string>: success + the JSON text of the whole network (devices, ports,
    //                addresses, each device's own settings, cables, canvas positions), or failure (InvalidState) when
    //                no project is open. Nothing in the network or on the canvas changes.
    OperationResult<string> SaveCurrentNetworkToJson();

    // Purpose:       Replaces the open network with the one written in the JSON text.
    // Precondition:  receives json - the text (may be anything - it is checked). A project should be open.
    // Postcondition: returns an OperationResult: success - the loaded network is the open one and every device is drawn
    //                in its saved place; or failure + why (InvalidState: no project is open; ValidationError: the text is
    //                damaged or breaks a rule) - then the open network and the canvas did NOT change at all.
    OperationResult LoadNetworkFromJson(string json);
}