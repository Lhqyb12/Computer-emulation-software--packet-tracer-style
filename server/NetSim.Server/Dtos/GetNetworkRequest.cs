namespace NetSim.Server.Dtos;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// The data of a "get-network" message (step 14): which project's saved network to send back.
// Only the id - the server checks that this project belongs to the user in the token before sending anything
public class GetNetworkRequest
{
    // The project whose network is asked for (ProjectRecord.Id)
    public Guid ProjectId { get; set; }
}