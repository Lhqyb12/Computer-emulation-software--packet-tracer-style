using System.Threading.Tasks;           // Task
using NetSim.App.Services;              // AuthApiClient, NetworkResult
using NetSim.Application.Persistence;   // INetworkRepository, NetworkStorageResult
using NetSim.Application.State;         // ICurrentUser - holds the signed-in user's token
using NetSim.Core.Common;               // EntityId

namespace NetSim.App.Persistence;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// The network store that works against our server (step 15): every save and load becomes a "save-network" /
// "get-network" message over our own encrypted socket (AuthApiClient -> SocketClient).
// Built like ServerProjectRepository. "sealed" = no other class can be built on this one
public sealed class ServerNetworkRepository : INetworkRepository
{
    // The class that builds the messages and sends them to the server
    private readonly AuthApiClient _api = new();

    // The signed-in user - its token goes into every message, so the server knows who is asking
    private readonly ICurrentUser _currentUser;

    // Purpose:       Builds the repository.
    // Precondition:  receives currentUser - the signed-in user (given by the DI container).
    // Postcondition: returns nothing (a constructor) - the repository keeps the user, to read its token later.
    public ServerNetworkRepository(ICurrentUser currentUser)
    {
        _currentUser = currentUser;   // keep the signed-in user
    }

    // Purpose:       Reads the saved network of one project from the server (see INetworkRepository).
    // Precondition:  receives projectId - the project.
    // Postcondition: returns the result, translated from the server's answer. Never throws.
    public async Task<NetworkStorageResult> LoadAsync(EntityId projectId)
    {
        // Ask the server. ".Value" = the Guid inside the EntityId
        var result = await _api.GetNetworkAsync(projectId.Value, _currentUser.Token);

        // Translate the App-layer answer into the Application-layer one
        return ToStorageResult(result);
    }

    // Purpose:       Stores the network of one project on the server (see INetworkRepository).
    // Precondition:  receives projectId - the project; networkJson - the network as JSON text.
    // Postcondition: returns the result, translated from the server's answer. Never throws.
    public async Task<NetworkStorageResult> SaveAsync(EntityId projectId, string networkJson)
    {
        // Send it to the server
        var result = await _api.SaveNetworkAsync(projectId.Value, networkJson, _currentUser.Token);

        // Translate the answer
        return ToStorageResult(result);
    }

    // Purpose:       Translates the server's answer (App layer) into the store's answer (Application layer).
    // Precondition:  receives result - the answer from AuthApiClient.
    // Postcondition: returns a NetworkStorageResult with the same values.
    // Why a translation: the Application layer must not know AuthApiClient's classes - it only knows its own
    private static NetworkStorageResult ToStorageResult(NetworkResult result) => new(
        result.Success,               // did it work
        result.Message,               // why not
        result.IsConnectionProblem,   // no answer at all?
        result.NetworkJson,           // the network (a load)
        result.SavedAtUtc,            // when it was stored
        result.RoundTrip);            // how long it took
}