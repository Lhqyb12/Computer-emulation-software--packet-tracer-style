using NetSim.Core.Networking;   // IPv4Address

namespace NetSim.Core.Dns;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 24: one line of a PC's DNS cache - "this name is at this address, until then" (the answer of a DNS server,
// remembered so the PC does not ask again before every message - like the ARP table of step 19).
// "sealed record" = a small class that only holds values
public sealed record DnsCacheEntry(
    string Name,            // e.g. "grades.school"
    IPv4Address Address,    // e.g. 192.168.10.50
    TimeSpan ExpiresAt);    // the simulation time it is forgotten (the answer's "remember for" after it came)
