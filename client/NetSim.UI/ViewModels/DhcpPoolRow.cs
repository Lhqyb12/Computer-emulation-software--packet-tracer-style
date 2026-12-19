namespace NetSim.UI.ViewModels;   // the "address" of this file: the ViewModels part of the UI layer

// Step 23: ONE pool of a router's DHCP server, as the panel shows it - text ready to show, and the name (for Remove).
// "sealed record" = a small class that only holds values, and two rows with the same values are EQUAL
public sealed record DhcpPoolRow(
    string Name,          // e.g. "Room10"
    string NetworkText,   // e.g. "192.168.10.0/24"
    string DetailsText);  // e.g. "gateway 192.168.10.1 · not handed out: .1-.9 · lease 1440 min"
