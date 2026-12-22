using NetSim.Core.Networking;   // IPv4Address

namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25.6: one link of a router on the OSPF map - "I am a neighbor of that router, and going there costs this much".
// "readonly record struct" = can't change after it is made, compared by value
public readonly record struct OspfLink(IPv4Address NeighborId, int Cost);

// Step 25.6: one network a router is connected to on the OSPF map - "this network is on my port, at this cost".
public readonly record struct OspfStub(NetworkPrefix Prefix, int Cost);

// Step 25.6: a link-state advertisement ("LSA") - the letter ONE router writes about itself: who its neighbors are and
// which networks it is on, each with its cost. Every router keeps the newest letter of every router - together they are
// the MAP of the whole network (the link-state database). The number says which letter is newer.
// It can't change after it is made. "sealed" = no other class can be built on this one
public sealed class OspfLsa
{
    // Purpose:       Builds a letter.
    // Precondition:  receives routerId - who wrote it; sequence - its number (a newer letter has a bigger one); links;
    //                networks.
    // Postcondition: returns nothing (a constructor) - our own copies of the two lists.
    public OspfLsa(IPv4Address routerId, int sequence, IEnumerable<OspfLink> links, IEnumerable<OspfStub> networks)
    {
        ArgumentNullException.ThrowIfNull(links);   // null is not allowed
        ArgumentNullException.ThrowIfNull(networks);
        RouterId = routerId;
        Sequence = sequence;
        Links = links.ToList();
        Networks = networks.ToList();
    }

    public IPv4Address RouterId { get; }              // who wrote it
    public int Sequence { get; }                      // its number - a bigger one is newer
    public IReadOnlyList<OspfLink> Links { get; }     // its neighbors, with the cost of reaching each one
    public IReadOnlyList<OspfStub> Networks { get; }  // its networks, with their cost

    // Purpose:       Does this letter say exactly the same as another one (the number does not count)?
    // Precondition:  receives other.
    // Postcondition: returns true when the writer, the links and the networks are the same (in the same order).
    public bool SaysTheSameAs(OspfLsa other) =>
        other.RouterId == RouterId && other.Links.SequenceEqual(Links) && other.Networks.SequenceEqual(Networks);

    // Purpose:       The same letter with another number.
    // Precondition:  receives sequence.
    // Postcondition: returns the copy.
    public OspfLsa WithSequence(int sequence) => new(RouterId, sequence, Links, Networks);

    // Purpose:       Says in one line what this letter is (for the screen).
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "10.0.13.3 (#4): neighbors 10.0.12.2 cost 1; networks 10.0.13.0/24 cost 1".
    public string Describe()
    {
        var links = Links.Count == 0 ? "none" : string.Join(", ", Links.Select(l => $"{l.NeighborId} cost {l.Cost}"));
        var networks = Networks.Count == 0 ? "none" : string.Join(", ", Networks.Select(n => $"{n.Prefix} cost {n.Cost}"));
        return $"{RouterId} (#{Sequence}): neighbors {links}; networks {networks}";
    }
}
