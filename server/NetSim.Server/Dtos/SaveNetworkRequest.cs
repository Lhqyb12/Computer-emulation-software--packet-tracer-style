namespace NetSim.Server.Dtos;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// The data of a "save-network" message (step 14): the whole network of one project, to store on the server.
// Who is saving is NOT in here - the server takes the user from the verified token and checks that the
// project belongs to them (see NetworkStoreService)
public class SaveNetworkRequest
{
    // The project whose network this is (ProjectRecord.Id). The network is stored under this id
    public Guid ProjectId { get; set; }

    // The whole network as JSON text, exactly as the client's NetworkJson.ToJson wrote it (client step 13).
    // The server does not need to understand it - it only checks its size and that it is valid JSON, then stores it.
    // "string?" = may be missing in the message; the service refuses a missing or empty one
    public string? NetworkJson { get; set; }
}