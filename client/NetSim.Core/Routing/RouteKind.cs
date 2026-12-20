namespace NetSim.Core.Routing;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 21: where a line of the routing table comes from - shown as its first letter, like on a Cisco router.
// "enum" = a fixed list of named choices
public enum RouteKind
{
    Connected,   // "C" - the network of one of the router's own ports: it appears by itself
    Static,      // "S" - a line the user added: "this network -> through that next hop"
    Rip,         // "R" - step 25.2: a line the router learned from its neighbors with RIP
}

// Step 25.2: what every kind of line knows about itself - its letter, and how much it is trusted.
// "static class" = only methods - nobody builds a RouteKindInfo object
public static class RouteKindInfo
{
    // Purpose:       The letter a kind of line is shown with, like on a Cisco router.
    // Precondition:  receives kind. "this RouteKind" = an extension method: it is called as kind.Letter().
    // Postcondition: returns "C", "S" or "R". Throws ArgumentOutOfRangeException for an unknown kind.
    public static string Letter(this RouteKind kind) => kind switch
    {
        RouteKind.Connected => "C",
        RouteKind.Static => "S",
        RouteKind.Rip => "R",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),   // "_" = anything else
    };

    // Purpose:       How much a kind of line is trusted - the "administrative distance" (the official Cisco numbers).
    //                When two kinds know the SAME network, the LOWER number wins.
    // Precondition:  receives kind.
    // Postcondition: returns 0 (connected), 1 (static) or 120 (RIP). Throws ArgumentOutOfRangeException for an unknown kind.
    public static int AdministrativeDistance(this RouteKind kind) => kind switch
    {
        RouteKind.Connected => 0,   // the router is there itself
        RouteKind.Static => 1,      // a person decided
        RouteKind.Rip => 120,       // a rumor from the neighbors
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
