namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 21: where a line of the routing table comes from - shown as its first letter, like on a Cisco router.
// "enum" = a fixed list of named choices
public enum RouteKind
{
    Connected,   // "C" - the network of one of the router's own ports: it appears by itself
    Static,      // "S" - a line the user added: "this network -> through that next hop"
}
