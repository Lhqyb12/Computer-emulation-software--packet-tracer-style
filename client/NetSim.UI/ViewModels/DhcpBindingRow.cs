namespace NetSim.UI.ViewModels;   // the "address" of this file: the ViewModels part of the UI layer

// Step 23: ONE lease a router's DHCP server handed out, as the panel shows it - text only.
// "sealed record" = a small class that only holds values, and two rows with the same values are EQUAL - so the panel
// can skip rebuilding the list when nothing changed (like MacTableRow, step 18)
public sealed record DhcpBindingRow(
    string AddressText,   // e.g. "192.168.10.10"
    string MacText,       // e.g. "00:AA:BB:CC:DD:EE"
    string DetailsText);  // e.g. "pool Room10 · ends in 86370 s"
