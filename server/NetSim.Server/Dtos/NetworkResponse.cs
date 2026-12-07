namespace NetSim.Server.Dtos;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// The server's answer to "save-network" and "get-network" (step 14).
// Built like ProjectResponse - Success + Message first - so every answer reports success / failure the same way
public class NetworkResponse
{
    // true = the operation succeeded, false = it was refused
    public bool Success { get; set; }

    // A human-readable message, e.g. "The network is too big to save." Empty on success
    public string Message { get; set; } = string.Empty;

    // get-network: the saved network as JSON text, or null when this project has no saved network yet
    // (a new project - the client then starts with an empty canvas). save-network: always null - the client already has it
    public string? NetworkJson { get; set; }

    // When the network was saved on the server (UTC), or null when there is no saved network.
    // The client can show it, e.g. "Saved at 14:05"
    public DateTime? SavedAtUtc { get; set; }
}