using System;   // DateTime, TimeSpan

// The "folder" this class belongs to. Other files reach it with "using NetSim.App.Services"
namespace NetSim.App.Services;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// The server's answer to "save-network" and "get-network" (step 15), as the client reads it.
// It matches the server's NetworkResponse (step 14) field by field - the JSON names must be the same on both sides,
// because the client and the server are two separate programs that share no code, only the shape of the JSON.
// The last three fields are NOT sent by the server: the client fills them itself (the JSON reader simply leaves a
// field empty when the answer does not have it)
public class NetworkResult
{
    // true = the server did what was asked
    public bool Success { get; set; }

    // The text to show when it failed, e.g. "Project not found." Empty on success
    public string Message { get; set; } = string.Empty;

    // get-network: the saved network as JSON text, or null when the project has no saved network yet
    public string? NetworkJson { get; set; }

    // When the server saved the network (UTC), or null when there is none
    public DateTime? SavedAtUtc { get; set; }

    // ----- Filled by the client, not sent by the server -----

    // true = the server could not be reached at all (down, no network, no answer in time) - as opposed to the server
    // answering "no". The autosave uses it to show "offline - will try again" instead of an error
    public bool IsConnectionProblem { get; set; }

    // How long the request took, from connecting until the answer arrived - the "response time" (SocketClient, step 15.1)
    public TimeSpan RoundTrip { get; set; }

    // How many tries it needed (1 = the first try worked; up to 3)
    public int Attempts { get; set; }
}