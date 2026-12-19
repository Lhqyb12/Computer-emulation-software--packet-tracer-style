namespace NetSim.UI.ViewModels;   // the "address" of this file: the ViewModels part of the UI layer

// Step 24: ONE remembered answer of a PC's DNS cache, as the panel shows it - text only.
// "sealed record" = two rows with the same values are EQUAL - so the panel skips rebuilding an unchanged list
public sealed record DnsCacheRow(
    string Name,          // e.g. "grades.school"
    string AddressText,   // e.g. "192.168.10.50"
    string DetailsText);  // e.g. "forgotten in 287 s"
