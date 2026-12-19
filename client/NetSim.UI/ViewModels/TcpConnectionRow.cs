namespace NetSim.UI.ViewModels;   // the "address" of this file: the ViewModels part of the UI layer

// Step 25: ONE TCP connection of a device, as the panel shows it (like a line of "netstat") - text only.
// "sealed record" = two rows with the same values are EQUAL - so the panel skips rebuilding an unchanged list
public sealed record TcpConnectionRow(
    string EndpointsText,   // e.g. "192.168.10.11:50000 -> 192.168.10.50:80"
    string StateText);      // e.g. "Established"
