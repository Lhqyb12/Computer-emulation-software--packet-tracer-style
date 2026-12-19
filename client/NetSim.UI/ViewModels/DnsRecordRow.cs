namespace NetSim.UI.ViewModels;   // the "address" of this file: the ViewModels part of the UI layer

// Step 24: ONE A record of a Server's DNS server, as the panel shows it - text, and the name (for Remove).
// "sealed record" = two rows with the same values are EQUAL - so the panel skips rebuilding an unchanged list
public sealed record DnsRecordRow(
    string Name,          // e.g. "grades.school"
    string AddressText,   // e.g. "192.168.10.50"
    string DetailsText);  // e.g. "remembered for 300 s"
