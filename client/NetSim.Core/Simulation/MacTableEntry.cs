using NetSim.Core.Networking;   // MacAddress, NetworkInterface

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 18: ONE line of a switch's MAC address table: "this address sits behind this port, and was last seen at this time".
// "sealed record" = a small class that only holds values; "(...)" = the three values, given once and never changed.
// When the switch hears from the address again, it does not change this line - it puts a NEW line in its place
// (so a line that the screen is showing can never change under it)
public sealed record MacTableEntry(
    MacAddress MacAddress,      // the address the switch learned (the SOURCE address of a frame it received)
    NetworkInterface Port,      // the switch's own port that frame came in on - frames FOR this address go out of it
    TimeSpan LastSeen);         // the simulation time when the switch last heard from this address
