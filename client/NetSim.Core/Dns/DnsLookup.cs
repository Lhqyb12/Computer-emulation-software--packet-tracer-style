using NetSim.Core.Networking;   // IPv4Address

namespace NetSim.Core.Dns;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 24: ONE question "what is the address of this name?" of a PC - started by DnsResolver.BeginLookup, finished when
// the answer comes (or the time runs out). A ping by name, and the "Find address (DNS)" box, wait for it.
// "sealed" = no other class can be built on this one
public sealed class DnsLookup
{
    // Purpose:       Builds a lookup. "internal" = only the resolver makes them.
    // Precondition:  receives name - the name asked about; startedAt - the simulation time; server - the DNS server asked
    //                (null when it was answered from the cache or could not be asked).
    // Postcondition: returns nothing (a constructor) - it starts Waiting.
    internal DnsLookup(string name, TimeSpan startedAt, IPv4Address? server)
    {
        Name = name;
        StartedAt = startedAt;
        Server = server;
    }

    public string Name { get; }                                    // the name asked about
    public TimeSpan StartedAt { get; }                             // when it was asked
    public IPv4Address? Server { get; }                            // the DNS server asked, or null
    public DnsLookupState State { get; private set; } = DnsLookupState.Waiting;
    public IPv4Address? Address { get; private set; }              // the answer, when Found
    public bool FromCache { get; private set; }                    // true = found in the DNS cache, nothing was sent
    public string? Problem { get; private set; }                   // why it Failed, in a few words

    // true once it is Found, NotFound or Failed
    public bool IsDone => State != DnsLookupState.Waiting;

    // Purpose:       Finishes the lookup with an address. "internal" = only the resolver finishes lookups.
    // Precondition:  receives address; fromCache - true when it came from the DNS cache.
    // Postcondition: returns nothing - State = Found.
    internal void SetFound(IPv4Address address, bool fromCache)
    {
        Address = address;
        FromCache = fromCache;
        State = DnsLookupState.Found;
    }

    // Purpose:       Finishes the lookup with "the name does not exist".
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - State = NotFound.
    internal void SetNotFound() => State = DnsLookupState.NotFound;

    // Purpose:       Finishes the lookup as failed.
    // Precondition:  receives problem - why, in a few words.
    // Postcondition: returns nothing - State = Failed.
    internal void SetFailed(string problem)
    {
        Problem = problem;
        State = DnsLookupState.Failed;
    }

    // Purpose:       Says where the lookup stands, for the screen.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "grades.school is 192.168.10.50 (answered by 192.168.10.50)",
    //                "grades.school is 192.168.10.50 (from the DNS cache - nothing was sent)",
    //                "nosuch.school does not exist (answered by ...)", "Asking 192.168.10.50 about grades.school...".
    public string Describe() => State switch
    {
        DnsLookupState.Waiting => $"Asking {Server} about {Name}...",
        DnsLookupState.Found when FromCache => $"{Name} is {Address} (from the DNS cache - nothing was sent).",
        DnsLookupState.Found => $"{Name} is {Address} (answered by DNS server {Server}).",
        DnsLookupState.NotFound => $"{Name} does not exist (answered by DNS server {Server}).",
        _ => Problem ?? "The name could not be looked up.",
    };
}
