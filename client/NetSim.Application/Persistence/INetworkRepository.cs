using System.Threading.Tasks;   // Task - every method may have to wait for the server
using NetSim.Core.Common;       // EntityId

namespace NetSim.Application.Persistence;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Where the network of each project is stored (step 15). Only an interface here: NetSim.App decides the real place
// (today - the server, in the database). Built like IProjectRepository, with one difference: these methods never
// throw - they return a NetworkStorageResult, because the autosave must tell "the server said no" from "no
// connection", and wants the response time
public interface INetworkRepository
{
    // Purpose:       Reads the saved network of one project.
    // Precondition:  receives projectId - the project.
    // Postcondition: returns a Task with the result: Success + NetworkJson (null when nothing was saved yet), or a failure
    //                with the reason (and IsConnectionProblem when the store could not be reached). Never throws.
    Task<NetworkStorageResult> LoadAsync(EntityId projectId);

    // Purpose:       Stores the network of one project, replacing the one stored before.
    // Precondition:  receives projectId - the project; networkJson - the whole network as JSON text (step 13).
    // Postcondition: returns a Task with the result: Success + SavedAtUtc, or a failure with the reason
    //                (and IsConnectionProblem when the store could not be reached). Never throws.
    Task<NetworkStorageResult> SaveAsync(EntityId projectId, string networkJson);
}