namespace NetSim.Core.Persistence;   // the "address" of the saved-network classes; other files reach them with "using"

// A whole network as it is written in a save (step 13) - this is the object that is turned into JSON text and back.
// Later the server stores exactly this text in the database (step 14).
public sealed class NetworkSnapshot
{
    // The current version of the save format. "const" = a fixed number written into the code.
    // If the format ever changes, the number goes up, and the loader can tell an old save from a new one
    public const int CurrentFormatVersion = 1;

    // The format version this save was written in
    public int FormatVersion { get; init; } = CurrentFormatVersion;

    // The network's id
    public Guid Id { get; init; }

    // The network name
    public string Name { get; init; } = string.Empty;

    // All the devices
    public List<DeviceSnapshot> Devices { get; init; } = [];

    // All the cables
    public List<CableSnapshot> Cables { get; init; } = [];
}