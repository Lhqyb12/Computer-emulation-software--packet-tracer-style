namespace NetSim.Core.Dns;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 24: where one "what is the address of this name?" stands.
// "enum" = a fixed list of named choices
public enum DnsLookupState
{
    Waiting,     // the query is on its way - waiting for the answer
    Found,       // the name has an address (from the answer, or from the DNS cache)
    NotFound,    // the server answered: the name does not exist
    Failed,      // it could not be asked or was not answered (no DNS server set, no way to it, no answer in time)
}
