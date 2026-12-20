using NetSim.Core.Routing;   // StaticRoute

namespace NetSim.UI.ViewModels;   // the "address" of this file: the ViewModels part of the UI layer

// Step 21: ONE line of a router's routing table, as the Device Properties panel shows it - text ready to show, plus the
// static route itself (so its Remove button knows what to remove).
// "sealed record" = a small class that only holds values, and two rows with the same values are EQUAL - so the panel can
// skip rebuilding the list when nothing changed (like MacTableRow, step 18)
public sealed record RouteRow(
    string CodeText,          // "C" (connected), "S" (static) or "R" (RIP, step 25.2) - like a Cisco router
    string DestinationText,   // e.g. "192.168.1.0/24"
    string DetailsText,       // e.g. "directly connected, G0/0", "via 10.0.0.2 (G0/1)" or "via 10.0.0.2 - not reachable now"
    bool IsActive,            // false = a line that is not used now (shown greyed out)
    StaticRoute? Route)       // the static route - null for the other kinds (they can't be removed)
{
    // Does the line get a Remove button? Only a static route can be removed
    public bool CanRemove => Route is not null;

    // How strongly the row is drawn: 1 for a line in use, 0.5 (greyed out) for a line that waits
    public double RowOpacity => IsActive ? 1.0 : 0.5;
}
